using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Configuration;
using Cordi.Core;
using Cordi.Domain;
using Cordi.Services.Features;
using Cordi.Services.Translation;
using Dalamud.Game.Text;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxService : IDisposable
{
    private readonly Configuration.Configuration _config;
    private readonly ChatboxConversationStore _conversationStore;
    private readonly CordiLogService _log;
    private readonly Discord.Connection.DiscordConnection _connection;
    private readonly Discord.Projections.DiscordChannelProjection _discordChannels;
    private readonly Discord.AdvertisementFilterService _adFilter;
    private readonly Emojis.EmojiTranslator _emoji;
    private readonly Features.LodestoneService _lodestone;
    private readonly AudioService _audio;
    private readonly NotificationManager _notifications;
    private readonly Packets.Handler.Chat.ChatMessenger _chat;
    private readonly Discord.Send.DiscordSender _sender;
    private readonly LocalPlayerProvider _localPlayer;
    private readonly Lazy<UI.Windows.ChatboxWindow> _window;
    private readonly Lazy<UI.Windows.ConversationWindowManager> _conversationWindows;
    private readonly Dictionary<string, ChatboxChannelState> _channels = new(StringComparer.Ordinal);
    private readonly ChatboxContentParser _parser;
    private readonly ReaderWriterLockSlim _channelLock = new(LockRecursionPolicy.SupportsRecursion);
    private long _sequence;
    private bool _disposed;

    public ChatboxService(
        Configuration.Configuration config,
        CordiLogService log,
        Discord.Connection.DiscordConnection connection,
        Discord.Projections.DiscordChannelProjection discordChannels,
        Discord.AdvertisementFilterService adFilter,
        Emojis.EmojiTranslator emoji,
        Features.LodestoneService lodestone,
        AudioService audio,
        NotificationManager notifications,
        Packets.Handler.Chat.ChatMessenger chat,
        Discord.Send.DiscordSender sender,
        LocalPlayerProvider localPlayer,
        Lazy<UI.Windows.ChatboxWindow> window,
        Lazy<UI.Windows.ConversationWindowManager> conversationWindows)
    {
        _config = config;
        _log = log;
        _connection = connection;
        _discordChannels = discordChannels;
        _adFilter = adFilter;
        _emoji = emoji;
        _lodestone = lodestone;
        _audio = audio;
        _notifications = notifications;
        _chat = chat;
        _sender = sender;
        _localPlayer = localPlayer;
        _window = window;
        _conversationWindows = conversationWindows;
        _parser = new ChatboxContentParser(() => config.Chatbox);

        var configDirectory = CordiPlugin.PluginInterface.ConfigDirectory.FullName;
        ChatboxImageCache.RemoveLegacyDirectory(configDirectory);

        Database = new ChatboxDatabase(configDirectory);
        _conversationStore = new ChatboxConversationStore(Database);
        _conversationStore.Attach(config.Chatbox.Conversations);
        config.Saved += SaveConversations;
        Store = new ChatboxMessageStore(Database);
        ImageCache = new ChatboxImageCache(
            Database,
            () => config.Chatbox.ImageCacheMaxEntries,
            () => config.Chatbox.AnimateGifs,
            () => config.Chatbox.AnimateIdleUnloadSeconds)
        {
            AttachmentRefresher = RefreshAttachmentAsync
        };
        EmbedCache = new ChatboxEmbedCache(Database, () => config.Chatbox.EmbedCacheDays);
        Emotes = new ChatboxEmoteLibrary(Database, () => config.Chatbox.SeenEmoteLimit);
        Giphy = new GiphyClient(configDirectory, () => config.Chatbox.GiphyApiKey, log);
        TwitchEmotes = new TwitchEmotes(configDirectory, () => config.Chatbox.TwitchEmotes, log);
        _emoji.Twitch = TwitchEmotes;
        _sequence = Store.HighestSeq();
        Translator = new TranslationService(configDirectory, () => config.Translation, log, notifications);
        XivimLogs = new XivimLogImporter(config, log);

        RebuildChannels();
        RestoreConversations();
        LoadHiddenEmbeds();
        InitializeSourceHook();
        InitializeContextMenu();
        ChatboxAutoTranslate.Preload(log);
    }

    private async Task<string?> RefreshAttachmentAsync(string url, CancellationToken cancellationToken)
    {
        var rest = _connection.Context?.Rest;
        if (rest == null) return null;

        var refreshed = await rest.RefreshAttachmentUrlsAsync([url], cancellationToken).ConfigureAwait(false);

        return refreshed.Count > 0 ? refreshed[0].Refreshed : null;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(long Seq, string Url), byte> _hiddenEmbeds = new();

    private void LoadHiddenEmbeds()
    {
        Database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT seq, url FROM hidden_embeds;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var seq = reader.GetInt64(0);
                var url = reader.GetString(1);
                _hiddenEmbeds[(seq, url)] = 1;
            }
            return true;
        }, false, "load hidden embeds");
    }

    public bool IsEmbedHidden(long seq, string url) =>
        _hiddenEmbeds.ContainsKey((seq, url));

    public void HideEmbed(long seq, string url)
    {
        _hiddenEmbeds[(seq, url)] = 1;
        Database.Write(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT OR IGNORE INTO hidden_embeds(seq, url) VALUES ($seq, $url);";
            command.Parameters.AddWithValue("$seq", seq);
            command.Parameters.AddWithValue("$url", url);
            command.ExecuteNonQuery();
        }, "hide embed");
    }

    public ChatboxImageCache ImageCache { get; }

    public ChatboxEmbedCache EmbedCache { get; }

    public ChatboxEmoteLibrary Emotes { get; }

    public GiphyClient Giphy { get; }

    public TwitchEmotes TwitchEmotes { get; }

    public TranslationService Translator { get; }

    public ChatboxInputHistory InputHistory { get; } = new();

    private ChatboxConfig Config => _config.Chatbox;

    private void SaveConversations() => _conversationStore.Sync(Config.Conversations.Items);

    public string ActiveChannelId { get; private set; } = string.Empty;

    public bool WindowFocused { get; set; }

    private readonly HashSet<string> _viewedChannels = new(StringComparer.Ordinal);


    private ChatboxChannelState[] _orderedChannels = Array.Empty<ChatboxChannelState>();
    private volatile bool _channelsDirty = true;

    private static readonly Comparison<ChatboxChannelState> ChannelOrder = (a, b) =>
    {
        var order = a.Config.Order.CompareTo(b.Config.Order);
        return order != 0
            ? order
            : string.Compare(a.Config.Name, b.Config.Name, StringComparison.OrdinalIgnoreCase);
    };

    internal void InvalidateChannelOrder() => _channelsDirty = true;

    public IReadOnlyList<ChatboxChannelState> Channels
    {
        get
        {
            if (!_channelsDirty) return Volatile.Read(ref _orderedChannels);

            _channelsDirty = false;

            ChatboxChannelState[] snapshot;

            _channelLock.EnterReadLock();
            try
            {
                snapshot = new ChatboxChannelState[_channels.Count];
                _channels.Values.CopyTo(snapshot, 0);
            }
            finally
            {
                _channelLock.ExitReadLock();
            }

            Array.Sort(snapshot, ChannelOrder);
            Volatile.Write(ref _orderedChannels, snapshot);

            return snapshot;
        }
    }

    public Vector4 ColorFor(ChatboxChannelConfig config, XivChatType type) =>
        config.OverrideChatColor ? config.Color : Config.ChatTypeColor(type) ?? config.Color;

    public int TotalUnread => SumChannels(false);

    public int TotalMentions => SumChannels(true);

    private int SumChannels(bool mentions)
    {
        var channels = Channels;
        var total = 0;

        for (var i = 0; i < channels.Count; i++)
        {
            var channel = channels[i];
            if (channel.Config.MuteNotifications) continue;

            total += mentions ? channel.MentionCount : channel.UnreadCount;
        }

        return total;
    }

    public ChatboxChannelState? GetChannel(string id)
    {
        _channelLock.EnterReadLock();
        try
        {
            return _channels.TryGetValue(id, out var state) ? state : null;
        }
        finally
        {
            _channelLock.ExitReadLock();
        }
    }

    public ChatboxChannelState? ActiveChannel => GetChannel(ResolveActiveChannelId());

    public string ResolveActiveChannelId()
    {
        if (!string.IsNullOrEmpty(ActiveChannelId) && GetChannel(ActiveChannelId) != null)
            return ActiveChannelId;

        if (!string.IsNullOrEmpty(Config.ActiveChannelId) && GetChannel(Config.ActiveChannelId) != null)
        {
            ActiveChannelId = Config.ActiveChannelId;
            return ActiveChannelId;
        }

        var first = Channels.FirstOrDefault(c => c.Config.Enabled);
        ActiveChannelId = first?.Id ?? string.Empty;
        return ActiveChannelId;
    }

    public long SetActiveChannel(string id)
    {
        ActiveChannelId = id;
        Config.ActiveChannelId = id;

        var active = GetChannel(id);
        var divider = active?.BeginViewing() ?? 0;
        if (active != null)
        {
            PersistState(active);
            PropagateGlobalRead(active);
        }

        _config.Save();
        return divider;
    }

    public long BeginViewingActive() => BeginViewing(GetChannel(ResolveActiveChannelId()));

    public long BeginViewing(ChatboxChannelState? channel)
    {
        if (channel is null) return 0;

        var divider = channel.BeginViewing();
        PersistState(channel);
        PropagateGlobalRead(channel);
        return divider;
    }

    public void MarkActiveRead() => MarkChannelRead(GetChannel(ResolveActiveChannelId()));

    public void MarkChannelRead(ChatboxChannelState? channel)
    {
        if (channel is null) return;

        var before = channel.LastReadSeq;
        channel.MarkRead();

        if (channel.LastReadSeq == before) return;

        PersistState(channel);
        PropagateGlobalRead(channel);
    }

    private void PropagateGlobalRead(ChatboxChannelState source)
    {
        if (!Config.GlobalRead || IsConversationId(source.Id)) return;

        var types = source.Config.GameChatTypes;
        if (types.Count == 0) return;

        var shared = new HashSet<XivChatType>(types);
        var channels = Channels;

        for (var i = 0; i < channels.Count; i++)
        {
            var channel = channels[i];
            if (ReferenceEquals(channel, source) || IsConversationId(channel.Id)) continue;
            if (channel.UnreadCount == 0) continue;
            if (!channel.Config.GameChatTypes.Any(shared.Contains)) continue;

            if (channel.MarkTypesRead(shared)) PersistState(channel);
        }
    }

    public void SetChannelViewed(string channelId, bool viewed)
    {
        if (string.IsNullOrEmpty(channelId)) return;

        lock (_viewedChannels)
        {
            if (viewed) _viewedChannels.Add(channelId);
            else _viewedChannels.Remove(channelId);
        }
    }

    public bool IsChannelViewed(string channelId)
    {
        lock (_viewedChannels)
        {
            if (_viewedChannels.Contains(channelId)) return true;
        }

        return WindowFocused
               && _window.Value?.IsOpen == true
               && string.Equals(ResolveActiveChannelId(), channelId, StringComparison.Ordinal);
    }

    public static bool NormalizeTellTypes(ChatboxChannelConfig config)
    {
        var changed = false;

        if (config.SendGameChatTypes.RemoveAll(ChatTypes.IsTell) > 0)
            changed = true;

        if (ChatTypes.IsTell(config.ActiveSendGameChatType))
        {
            config.ActiveSendGameChatType = XivChatType.None;
            changed = true;
        }

        var hasIncoming = config.GameChatTypes.Contains(XivChatType.TellIncoming);
        var hasOutgoing = config.GameChatTypes.Contains(XivChatType.TellOutgoing);
        if (hasIncoming == hasOutgoing) return changed;

        config.GameChatTypes.Add(hasIncoming ? XivChatType.TellOutgoing : XivChatType.TellIncoming);
        return true;
    }

    public void RebuildChannels()
    {
        var added = new List<ChatboxChannelState>();

        var normalized = false;
        foreach (var config in Config.Channels)
            normalized |= NormalizeTellTypes(config);

        if (normalized) _config.Save();

        _channelLock.EnterWriteLock();
        try
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var config in Config.Channels)
            {
                if (config.IsSeparator) continue;

                seen.Add(config.Id);
                if (_channels.TryGetValue(config.Id, out var existing))
                {
                    existing.Config = config;
                    continue;
                }

                var created = new ChatboxChannelState(config);
                _channels[config.Id] = created;
                added.Add(created);
            }

            foreach (var stale in _channels.Keys.Where(k => !seen.Contains(k) && !IsConversationId(k)).ToList())
                _channels.Remove(stale);

            _channelsDirty = true;
        }
        finally
        {
            _channelLock.ExitWriteLock();
        }

        foreach (var channel in added)
            Hydrate(channel);
    }

    public static bool IsSendTargetAvailable(XivChatType type) =>
        ChatTypes.IsSendable(type) && LinkshellNameService.IsJoined(type);

    public static string LabelFor(XivChatType type) =>
        LinkshellNameService.LabelFor(type) ?? ChatTypes.Label(type);

    public void ClearAll()
    {
        foreach (var channel in Channels)
            channel.Clear();
        Store.DeleteAll();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        DisposeSourceHook();
        DisposeChatLogHook();
        DisposeContextMenu();
        RestoreGameChat();
        RestoreGameSounds();
        PersistAllState();
        _config.Saved -= SaveConversations;
        SaveConversations();
        Translator.Dispose();
        Giphy.Dispose();
        TwitchEmotes.Dispose();
        EmbedCache.Dispose();
        ImageCache.Dispose();
        Store.Dispose();
        Database.Dispose();
        _channelLock.Dispose();
    }
}
