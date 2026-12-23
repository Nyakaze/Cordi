using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Configuration;
using Cordi.Packets.Handler.Chat;
using Dalamud.Game.Text;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Cordi.Services.Chatbox;

public sealed record FailedTell(string Text, ChatboxReplyRef? Reply);

public sealed partial class ChatboxService
{
    public const string ConversationIdPrefix = "dm:";
    public const uint MinConversationSound = 1;
    public const uint MaxConversationSound = 16;

    private readonly Dictionary<string, ChatboxChannelConfig> _conversationConfigs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConversationConfig> _conversationIndex = new(StringComparer.Ordinal);
    private readonly List<ConversationConfig> _conversationOrder = new();
    private readonly List<ChatboxChannelState> _openConversations = new();

    private readonly object _conversationIndexGate = new();

    private List<ConversationConfig>? _indexedItems;
    private int _indexedCount = -1;

    private static readonly Comparison<ConversationConfig> ConversationOrder = (a, b) =>
    {
        if (a.Pinned != b.Pinned) return a.Pinned ? -1 : 1;

        var activity = b.LastActivityTicks.CompareTo(a.LastActivityTicks);
        return activity != 0 ? activity : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
    };

    private static readonly TimeSpan TellFailureWindow = TimeSpan.FromSeconds(10);

    private DateTime _lastConversationSound = DateTime.MinValue;
    private bool _taskbarFlashing;

    private string _recentTellChannelId = string.Empty;
    private string _recentTellName = string.Empty;
    private DateTime _recentTellStamp = DateTime.MinValue;

    private SentTell? _sentTell;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FailedTell> _failedTells = new(StringComparer.Ordinal);

    private sealed record SentTell(string ChannelId, string Name, FailedTell Content, DateTime Stamp);

    private ConversationSettings ConversationSettings => Config.Conversations;

    public static bool IsConversationId(string? id) =>
        !string.IsNullOrEmpty(id) && id.StartsWith(ConversationIdPrefix, StringComparison.Ordinal);

    public static string ConversationId(string name, string world) =>
        ConversationIdPrefix + NormalizeKeyPart(name) + "@" + NormalizeKeyPart(world);

    private static string NormalizeKeyPart(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    public bool ConversationsEnabled => ConversationSettings.Enabled;

    public bool ConversationsInOwnWindow => ConversationSettings.OpenInOwnWindow;

    public IReadOnlyList<ConversationConfig> AllConversations => ConversationSettings.Items;

    public IReadOnlyList<ChatboxChannelState> OpenConversations()
    {
        _openConversations.Clear();

        if (ConversationSettings.OpenInOwnWindow) return _openConversations;

        _conversationOrder.Clear();

        foreach (var entry in ConversationSettings.Items)
        {
            if (entry.Open) _conversationOrder.Add(entry);
        }

        _conversationOrder.Sort(ConversationOrder);

        foreach (var entry in _conversationOrder)
        {
            var state = GetChannel(entry.Id);
            if (state != null) _openConversations.Add(state);
        }

        return _openConversations;
    }

    public ConversationConfig? FindConversation(string id)
    {
        var items = ConversationSettings.Items;

        lock (_conversationIndexGate)
        {
            if (!ReferenceEquals(items, _indexedItems) || items.Count != _indexedCount)
            {
                _conversationIndex.Clear();

                foreach (var entry in items)
                    _conversationIndex[entry.Id] = entry;

                _indexedItems = items;
                _indexedCount = items.Count;
            }

            return _conversationIndex.TryGetValue(id, out var found) ? found : null;
        }
    }

    public ChatboxChannelState? OpenConversation(string name, string world, bool activate)
    {
        name = name?.Trim() ?? string.Empty;
        world = world?.Trim() ?? string.Empty;

        if (name.Length == 0) return null;

        var id = ConversationId(name, world);
        var entry = FindConversation(id);

        if (entry == null)
        {
            entry = new ConversationConfig { Id = id, Name = name, World = world };
            ConversationSettings.Items.Add(entry);
        }
        else
        {
            entry.Name = name;
            if (world.Length > 0) entry.World = world;
        }

        entry.Open = true;
        entry.LastActivityTicks = DateTime.UtcNow.Ticks;

        var state = EnsureConversationChannel(entry);
        MaybeImportXivimHistory(entry);
        _config.Save();
        _conversationWindows.Value?.Sync();

        if (!activate || state == null) return state;

        if (IsConversationDetached(state.Id)) _conversationWindows.Value?.Focus(state.Id);
        else SetActiveChannel(state.Id);

        return state;
    }

    public ChatboxChannelState? OpenConversationFor(string name, string world)
    {
        if (!Config.Enabled || !ConversationSettings.Enabled) return null;

        var state = OpenConversation(name, world, activate: true);
        if (state == null) return null;

        if (IsConversationDetached(state.Id)) return state;

        var window = _window.Value;
        if (window != null) window.IsOpen = true;

        RequestInputFocus = true;
        return state;
    }

    public bool SuppressesGameLog(XivChatType type, string name, string world)
    {
        var settings = ConversationSettings;

        if (!Config.Enabled || !settings.Enabled || !settings.SuppressGameLog) return false;
        if (settings.TellRouting == ConversationTellRouting.ChannelsOnly) return false;
        if (type != XivChatType.TellIncoming && type != XivChatType.TellOutgoing) return false;
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (string.Equals(name, ChatboxMessage.SystemSender, StringComparison.Ordinal)) return false;

        if (GetChannel(ConversationId(name, world)) != null) return true;

        return type == XivChatType.TellIncoming ? settings.AutoOpenIncoming : settings.AutoOpenOutgoing;
    }

    public void CloseConversation(string id)
    {
        var entry = FindConversation(id);
        if (entry == null) return;

        entry.Open = false;

        var state = GetChannel(id);
        if (state != null) PersistState(state);

        _channelLock.EnterWriteLock();
        try
        {
            _channels.Remove(id);
            _channelsDirty = true;
        }
        finally
        {
            _channelLock.ExitWriteLock();
        }

        _conversationConfigs.Remove(id);
        _config.Save();
        _conversationWindows.Value?.Sync();
        SetChannelViewed(id, false);

        if (!string.Equals(ActiveChannelId, id, StringComparison.Ordinal)) return;

        var fallback = Channels.FirstOrDefault(c => c.Config.Enabled && !IsConversationId(c.Id));
        SetActiveChannel(fallback?.Id ?? string.Empty);
    }

    public void RemoveConversation(string id)
    {
        CloseConversation(id);

        var entry = FindConversation(id);
        if (entry == null) return;

        ConversationSettings.Items.Remove(entry);
        _config.Save();
        _conversationWindows.Value?.Sync();
    }

    private void TouchConversation(string id)
    {
        var entry = FindConversation(id);
        if (entry == null) return;

        entry.LastActivityTicks = DateTime.UtcNow.Ticks;
    }

    private void RestoreConversations()
    {
        var settings = ConversationSettings;

        if (!settings.ReopenOnLogin)
        {
            foreach (var entry in settings.Items)
                entry.Open = false;

            return;
        }

        if (!settings.Enabled) return;

        foreach (var entry in settings.Items.Where(e => e.Open).ToList())
            EnsureConversationChannel(entry);

        _conversationWindows.Value?.Sync();
    }

    public void RefreshConversationChannels()
    {
        foreach (var entry in ConversationSettings.Items.Where(e => e.Open).ToList())
        {
            if (GetChannel(entry.Id) == null) continue;

            BuildConversationChannel(entry);
        }

        _conversationWindows.Value?.Sync();
    }

    private ChatboxChannelState? EnsureConversationChannel(ConversationConfig entry)
    {
        var config = BuildConversationChannel(entry);
        ChatboxChannelState? created = null;

        _channelLock.EnterWriteLock();
        try
        {
            if (_channels.TryGetValue(entry.Id, out var existing))
            {
                existing.Config = config;
            }
            else
            {
                created = new ChatboxChannelState(config);
                _channels[entry.Id] = created;
            }

            _channelsDirty = true;
        }
        finally
        {
            _channelLock.ExitWriteLock();
        }

        if (created == null) return GetChannel(entry.Id);

        Hydrate(created);
        return created;
    }

    private ChatboxChannelConfig BuildConversationChannel(ConversationConfig entry)
    {
        if (!_conversationConfigs.TryGetValue(entry.Id, out var config))
        {
            config = new ChatboxChannelConfig
            {
                Id = entry.Id,
                GameChatTypes = new List<XivChatType> { XivChatType.TellIncoming, XivChatType.TellOutgoing },
            };

            _conversationConfigs[entry.Id] = config;
        }

        var settings = ConversationSettings;

        config.Name = settings.ShowWorldInLabel ? entry.Label : entry.Name;
        config.ShortLabel = ConversationInitials(entry.Name);
        config.Color = settings.Color;
        config.OverrideChatColor = false;
        config.Enabled = true;
        config.ShowInNav = true;
        config.IsSeparator = false;
        config.Order = int.MaxValue;
        config.SendGameChatTypes.Clear();
        config.ActiveSendGameChatType = XivChatType.None;
        config.MuteNotifications = settings.MuteNotifications;
        config.MuteGameSound = settings.MuteGameSound;
        config.TreatAllAsMention = settings.TreatAllAsMention;
        config.MaxMessages = 0;
        config.PersistHistory = true;
        config.FilterAdvertisements = false;

        InvalidateChannelOrder();

        return config;
    }

    private static string ConversationInitials(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return "@";

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length >= 2)
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";

        return trimmed.Length >= 2 ? trimmed[..2].ToUpperInvariant() : trimmed.ToUpperInvariant();
    }

    public string ConversationTargetFor(ChatboxChannelState channel)
    {
        var entry = FindConversation(channel.Id);
        if (entry == null) return string.Empty;

        return string.IsNullOrEmpty(entry.World) ? entry.Name : $"{entry.Name}@{entry.World}";
    }

    private ChatboxChannelState? ResolveConversationTarget(XivChatType type, string name, string world)
    {
        var settings = ConversationSettings;

        if (!settings.Enabled || settings.TellRouting == ConversationTellRouting.ChannelsOnly) return null;
        if (type != XivChatType.TellIncoming && type != XivChatType.TellOutgoing) return null;
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (string.Equals(name, ChatboxMessage.SystemSender, StringComparison.Ordinal)) return null;

        var id = ConversationId(name, world);
        var existing = GetChannel(id);

        if (existing != null)
        {
            TouchConversation(id);
            return existing;
        }

        var autoOpen = type == XivChatType.TellIncoming
            ? settings.AutoOpenIncoming
            : settings.AutoOpenOutgoing;

        return autoOpen ? OpenConversation(name, world, activate: false) : null;
    }

    private void RememberTellTarget(string channelId, string name)
    {
        _recentTellChannelId = channelId;
        _recentTellName = name;
        _recentTellStamp = DateTime.UtcNow;
    }

    private void HandleTellFailure(string text)
    {
        RestoreSentTell(text);

        var channelId = _recentTellChannelId;
        var name = _recentTellName;
        var stamp = _recentTellStamp;

        _recentTellChannelId = string.Empty;
        _recentTellName = string.Empty;
        _recentTellStamp = DateTime.MinValue;

        if (channelId.Length == 0) return;
        if (DateTime.UtcNow - stamp > TellFailureWindow) return;
        if (!IsTellFailure(text, name)) return;

        PostConversationSystemMessage(channelId, text);
    }

    private void RememberSentTell(ChatboxChannelState channel, string text, ChatboxReplyRef? reply)
    {
        if (text.Length == 0) return;

        string? target;
        if (text[0] == '/') PartyFinderTells.TryParse(text, out target, out _);
        else if (IsConversationId(channel.Id)) target = ConversationTargetFor(channel);
        else target = IsTellChannel(channel) ? ResolveTellTarget(channel, reply) : null;

        if (string.IsNullOrEmpty(target)) return;

        _sentTell = new SentTell(channel.Id, target.Split('@')[0], new FailedTell(text, reply), DateTime.UtcNow);
    }

    private void RefreshSentTell(string name)
    {
        if (_sentTell is { } sent && string.Equals(sent.Name, name, StringComparison.OrdinalIgnoreCase))
            _sentTell = sent with { Stamp = DateTime.UtcNow };
    }

    private void RestoreSentTell(string error)
    {
        if (_sentTell is not { } sent || !IsTellFailure(error, sent.Name)) return;

        _sentTell = null;
        if (DateTime.UtcNow - sent.Stamp > TellFailureWindow) return;

        _failedTells[sent.ChannelId] = sent.Content;

        if (string.Equals(sent.ChannelId, _recentTellChannelId, StringComparison.Ordinal)) return;
        if (GetChannel(sent.ChannelId)?.Config.GameChatTypes.Contains(XivChatType.ErrorMessage) == true) return;

        PostConversationSystemMessage(sent.ChannelId, error);
    }

    public FailedTell? TakeFailedTell(string channelId) =>
        _failedTells.TryRemove(channelId, out var failed) ? failed : null;

    private static bool IsTellFailure(string text, string name)
    {
        if (text.Length == 0) return false;

        if (text.StartsWith("Unable to send /tell.", StringComparison.Ordinal)) return true;

        if (string.Equals(
                text,
                "Your message was not heard. You must wait before using /tell, /say, /yell, or /shout again.",
                StringComparison.Ordinal))
            return true;

        const string prefix = "Message to ";
        const string failure = " could not be sent.";

        if (name.Length == 0) return false;
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;

        var end = text.IndexOf(failure, StringComparison.Ordinal);
        if (end < prefix.Length) return false;

        return text[prefix.Length..end]
            .Trim()
            .StartsWith(name, StringComparison.OrdinalIgnoreCase);
    }

    private void PostConversationSystemMessage(string channelId, string text)
    {
        var target = GetChannel(channelId);
        if (target == null) return;

        var entry = new ChatboxMessage
        {
            ChannelId = target.Id,
            Origin = ChatboxOrigin.System,
            AuthorName = ChatboxMessage.SystemSender,
            RawContent = text,
            Segments = new[] { ContentSegment.PlainText(text) },
        };

        Publish(target, entry, notify: false, announceConversation: false);
    }

    private void NotifyConversation(ChatboxChannelState channel, ChatboxMessage entry, bool isActive)
    {
        var settings = ConversationSettings;
        if (!settings.Enabled) return;

        var outgoing = entry.GameChatType == XivChatType.TellOutgoing;

        if (!outgoing && !isActive && !settings.MuteNotifications)
        {
            PlayConversationSound();
            AlertGameWindow();
        }

        var autoOpen = outgoing ? settings.AutoOpenOutgoing : settings.AutoOpenIncoming;
        if (!autoOpen) return;

        ShowConversation(channel, outgoing);
    }

    private void AlertGameWindow()
    {
        var settings = ConversationSettings;

        if (!settings.FlashTaskbar && !settings.FocusGameWindow) return;
        if (GameWindowAlert.IsForeground()) return;

        if (settings.FlashTaskbar) _taskbarFlashing = true;

        _ = Service.Framework.RunOnFrameworkThread(() =>
        {
            try
            {
                if (settings.FlashTaskbar) GameWindowAlert.Flash();
                if (settings.FocusGameWindow) GameWindowAlert.BringToFront();
            }
            catch (Exception ex)
            {
                _log.Error("Chatbox", "Failed to alert the game window.", ex);
            }
        });
    }

    private void ClearGameWindowAlert()
    {
        if (!_taskbarFlashing) return;
        if (!GameFocused) return;

        _taskbarFlashing = false;

        try
        {
            GameWindowAlert.StopFlashing();
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", "Failed to stop the taskbar flash.", ex);
        }
    }

    private void ShowConversation(ChatboxChannelState channel, bool outgoing)
    {
        if (IsConversationDetached(channel.Id))
        {
            var manager = _conversationWindows.Value;
            if (manager == null) return;

            manager.Sync();

            if (!manager.TryGet(channel.Id, out var detached)) return;

            detached.IsOpen = true;

            if (outgoing && ConversationSettings.AutoFocusOutgoing) detached.Activate();

            return;
        }

        var window = _window.Value;
        if (window == null) return;

        window.IsOpen = true;

        if (!outgoing) return;

        SetActiveChannel(channel.Id);

        if (ConversationSettings.AutoFocusOutgoing) RequestInputFocus = true;
    }

    public bool IsConversationDetached(string id) =>
        FindConversation(id) != null && ConversationSettings.OpenInOwnWindow;

    private void PlayConversationSound()
    {
        var settings = ConversationSettings;
        if (!settings.PlaySound) return;

        var now = DateTime.UtcNow;
        if (now - _lastConversationSound < TimeSpan.FromSeconds(1)) return;

        _lastConversationSound = now;

        if (settings.UseCustomSound)
        {
            _audio.Play(settings.CustomSoundPath, settings.CustomSoundVolume);
            return;
        }

        PlayConversationGameSound(settings.SoundEffect);
    }

    public void PreviewConversationSound()
    {
        _lastConversationSound = DateTime.MinValue;

        if (ConversationSettings.UseCustomSound)
        {
            PlayConversationSound();
            return;
        }

        Service.Framework.RunOnFrameworkThread(PlayConversationSound);
    }

    private unsafe void PlayConversationGameSound(uint effect)
    {
        try
        {
            UIGlobals.PlayChatSoundEffect(Math.Clamp(effect, MinConversationSound, MaxConversationSound));
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", "Failed to play the conversation sound.", ex);
        }
    }
}
