using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Domain;
using Cordi.Services.Chatbox;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;

namespace Cordi.UI.Tabs;

public partial class ChatboxTab
{
    private const string GeneralChannelName = "General";
    private const int ChannelSummaryLimit = 6;
    private const int ChannelTooltipColumns = 4;
    private const float ChannelRowControlBand = 140f;

    private const int ChatGroupRefreshMs = 2000;

    private List<ChipSelectorGroup>? chatGroups;
    private long chatGroupsBuiltAt;
    private readonly Dictionary<string, Dictionary<string, ChipHint>> chatHints = new(StringComparer.Ordinal);
    private long chatHintsBuiltAt;

    private IReadOnlyList<ChipSelectorGroup> SelectableChatGroups()
    {
        var now = Environment.TickCount64;
        if (chatGroups != null && now - chatGroupsBuiltAt < ChatGroupRefreshMs)
            return chatGroups;

        chatGroupsBuiltAt = now;
        chatGroups = ChatTypes.SelectableGroups
            .Select(group => new ChipSelectorGroup
            {
                Label = group.Group,
                Items = group.Types
                    .Select(type => new DropdownItem
                    {
                        Key = type.ToString(),
                        Label = ChatboxService.LabelFor(type),
                    })
                    .ToList(),
            })
            .ToList();

        return chatGroups;
    }

    private ChipHint? ChatHintFor(ChatboxChannelConfig channel, string key)
    {
        var now = Environment.TickCount64;
        if (now - chatHintsBuiltAt >= ChatGroupRefreshMs)
        {
            chatHints.Clear();
            chatHintsBuiltAt = now;
        }

        if (!chatHints.TryGetValue(channel.Id, out var hints))
        {
            hints = BuildChatHints(channel);
            chatHints[channel.Id] = hints;
        }

        return hints.TryGetValue(key, out var hint) ? hint : null;
    }

    private Dictionary<string, ChipHint> BuildChatHints(ChatboxChannelConfig channel)
    {
        var names = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var other in Cfg.Channels)
        {
            if (other.Id == channel.Id)
                continue;

            foreach (var type in other.GameChatTypes)
            {
                var key = type.ToString();
                if (!names.TryGetValue(key, out var list))
                    names[key] = list = new List<string>();

                if (!list.Contains(other.Name))
                    list.Add(other.Name);
            }
        }

        var hints = new Dictionary<string, ChipHint>(StringComparer.Ordinal);
        foreach (var (key, list) in names)
        {
            var shortText = list.Count == 1 ? $"→ {list[0]}" : $"→ {list[0]} +{list.Count - 1}";
            hints[key] = new ChipHint(shortText, $"Also lands in {string.Join(", ", list)}");
        }

        return hints;
    }

    private static IReadOnlyList<XivChatType> ResolveChatTypes(string key) =>
        Enum.TryParse<XivChatType>(key, out var parsed)
            ? new[] { parsed }
            : Array.Empty<XivChatType>();

    private const string ChannelPayload = "CORDI_CHATBOX_CHANNEL";
    private static readonly byte[] ChannelPayloadData = { 1 };

    private string? editingChannelId;
    private string? pendingRemoveId;
    private int draggedChannelIndex = -1;
    private int pendingDropIndex = -1;
    private bool channelDragActive;

    public void DrawChannels()
    {
        ConsumeScroll();

        var editing = Cfg.Channels.FirstOrDefault(c => c.Id == editingChannelId);

        if (editing != null)
        {
            DrawChannelEditor(editing);
            return;
        }

        editingChannelId = null;

        Layout.Draw(
            "Channels",
            "A channel bundles the game chat types that share one tab.",
            innerWidth => theme.ButtonRow(
                innerWidth,
                new UiBarButton
                {
                    Label = "Add Channel##chatbox",
                    Width = 160f,
                    Primary = true,
                    OnClick = AddChannel,
                },
                new UiBarButton
                {
                    Label = "Add Separator##chatbox",
                    Width = 170f,
                    OnClick = AddSeparator,
                },
                new UiBarButton
                {
                    Label = "Create General Chat##chatbox",
                    Width = 200f,
                    OnClick = CreateGeneralChannel,
                },
                new UiBarButton
                {
                    Label = "Sort by Order##chatbox",
                    Width = 160f,
                    OnClick = SortChannelsByOrder,
                }));

        Card.Draw(
            "chatbox-channel-list",
            innerWidth =>
            {
                if (Cfg.Channels.Count == 0)
                {
                    ImGui.TextColored(theme.FaintText, "No channels configured yet.");
                    return;
                }

                for (int i = 0; i < Cfg.Channels.Count; i++)
                    DrawChannelListRow(Cfg.Channels[i], i, innerWidth);
            },
            "Configured Channels",
            anchor => DrawCountChip(anchor, Cfg.Channels.Count == 1 ? "1 channel" : $"{Cfg.Channels.Count} channels"));

        if (!ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            channelDragActive = false;

        ApplyPendingChannelChanges();
    }

    private static bool IsGeneralChannel(ChatboxChannelConfig channel) =>
        string.Equals(channel.Name, GeneralChannelName, StringComparison.OrdinalIgnoreCase);

    private void AddChannel()
    {
        var created = new ChatboxChannelConfig
        {
            Name = "New Channel",
            Order = Cfg.Channels.Count,
        };

        Cfg.Channels.Add(created);
        Save();
        plugin.Chatbox.RebuildChannels();
        OpenChannelEditor(created.Id);
    }

    private void AddSeparator()
    {
        var divider = new ChatboxChannelConfig
        {
            Name = string.Empty,
            IsSeparator = true,
            Order = Cfg.Channels.Count,
        };

        Cfg.Channels.Add(divider);
        Save();
        plugin.Chatbox.RebuildChannels();
        OpenChannelEditor(divider.Id);
    }

    private void SortChannelsByOrder()
    {
        Cfg.Channels.Sort((a, b) => a.Order.CompareTo(b.Order));
        Save();
        plugin.Chatbox.RebuildChannels();
    }

    private void CreateGeneralChannel()
    {
        var general = Cfg.Channels.FirstOrDefault(IsGeneralChannel);

        if (general == null)
        {
            general = new ChatboxChannelConfig { Name = GeneralChannelName };
            Cfg.Channels.Insert(0, general);
        }

        general.ShortLabel = string.Empty;
        general.Enabled = true;
        general.ShowInNav = true;
        general.IsSeparator = false;
        general.Order = 0;
        general.SendGameChatTypes.Clear();
        general.ActiveSendGameChatType = XivChatType.None;
        general.MuteNotifications = true;
        general.TreatAllAsMention = false;
        general.MaxMessages = 5000;
        general.PersistHistory = false;
        general.FilterAdvertisements = true;
        general.GameChatTypes = ChatTypes.GeneralChannelTypes();

        Save();
        plugin.Chatbox.RebuildChannels();
    }

    private void OpenChannelEditor(string id)
    {
        editingChannelId = id;
        pendingScrollTop = true;
    }

    private void DrawChannelListRow(ChatboxChannelConfig channel, int index, float rowWidth)
    {
        string fallback = channel.IsSeparator ? "Separator" : $"Channel {index + 1}";
        string title = string.IsNullOrWhiteSpace(channel.Name) ? fallback : channel.Name;
        string subtitle = DescribeChannel(channel);

        var rowMin = ImGui.GetCursorScreenPos();

        var result = Row.Draw(
            id: $"chatbox-channel-{channel.Id}",
            icon: channel.IsSeparator ? FontAwesomeIcon.GripLines : FontAwesomeIcon.Hashtag,
            iconColor: channel.Enabled ? channel.Color : theme.MutedText,
            title: title,
            subtitle: subtitle,
            controlWidth: 80f,
            drawControl: (pos, width) =>
            {
                float size = theme.Scaled(UiTheme.ActionButtonSize);

                if (theme.ToggleAction($"##chatbox-power-{channel.Id}", pos, channel.Enabled, channel.Enabled ? "Disable channel" : "Enable channel"))
                {
                    channel.Enabled = !channel.Enabled;
                    Save();
                    plugin.Chatbox.RebuildChannels();
                }

                var next = new Vector2(pos.X + width - size, pos.Y);

                if (theme.DeleteAction($"##chatbox-del-{channel.Id}", next, "Delete channel"))
                    pendingRemoveId = channel.Id;
            },
            showChevron: true,
            rowWidth: rowWidth,
            onRowItem: () => HandleChannelDrag(index, title));

        var rowMax = new Vector2(
            rowMin.X + rowWidth - theme.Scaled(ChannelRowControlBand),
            ImGui.GetCursorScreenPos().Y);

        if (!channelDragActive && ImGui.IsMouseHoveringRect(rowMin, rowMax))
            theme.Tooltip(ChannelChatTooltip(channel));

        if ((result.RowClicked || result.ChevronClicked) && !channelDragActive)
            OpenChannelEditor(channel.Id);
    }

    private void HandleChannelDrag(int index, string title)
    {
        if (ImGui.BeginDragDropSource())
        {
            draggedChannelIndex = index;
            channelDragActive = true;
            ImGui.SetDragDropPayload(ChannelPayload, ChannelPayloadData, ImGuiCond.Always);
            ImGui.TextUnformatted(title);
            ImGui.EndDragDropSource();
        }

        if (!ImGui.BeginDragDropTarget())
            return;

        var payload = ImGui.AcceptDragDropPayload(ChannelPayload, ImGuiDragDropFlags.None);

        if (!payload.IsNull && draggedChannelIndex >= 0 && draggedChannelIndex != index)
            pendingDropIndex = index;

        ImGui.EndDragDropTarget();
    }

    private static List<string> ChannelChatLabels(ChatboxChannelConfig channel) =>
        channel.GameChatTypes.Select(ChatboxService.LabelFor)
            .Concat(ChatboxService.HasExtraChat(channel) ? new[] { channel.ExtraChatChannel } : Array.Empty<string>())
            .Distinct().ToList();

    private static string DescribeChannel(ChatboxChannelConfig channel)
    {
        if (channel.IsSeparator)
            return string.IsNullOrWhiteSpace(channel.Name)
                ? "Divider between channels"
                : "Labelled divider between channels";

        var labels = ChannelChatLabels(channel);

        if (labels.Count == 0)
            return "No game chat";

        return labels.Count <= ChannelSummaryLimit
            ? string.Join(", ", labels)
            : $"{string.Join(", ", labels.Take(ChannelSummaryLimit))} +{labels.Count - ChannelSummaryLimit} more";
    }

    private static string ChannelChatTooltip(ChatboxChannelConfig channel)
    {
        var labels = ChannelChatLabels(channel);

        if (labels.Count <= ChannelSummaryLimit)
            return string.Empty;

        return string.Join("\n", labels
            .Select((label, index) => (label, index))
            .GroupBy(entry => entry.index / ChannelTooltipColumns)
            .Select(group => string.Join(", ", group.Select(entry => entry.label))));
    }

    private void ApplyPendingChannelChanges()
    {
        if (pendingRemoveId != null)
        {
            if (editingChannelId == pendingRemoveId)
                editingChannelId = null;

            Cfg.Channels.RemoveAll(c => c.Id == pendingRemoveId);
            pendingRemoveId = null;
            Save();
            plugin.Chatbox.RebuildChannels();
        }

        if (pendingDropIndex < 0)
            return;

        int from = draggedChannelIndex;
        int to = pendingDropIndex;

        draggedChannelIndex = -1;
        pendingDropIndex = -1;

        if (from < 0 || from >= Cfg.Channels.Count || to < 0 || to >= Cfg.Channels.Count || from == to)
            return;

        var moved = Cfg.Channels[from];
        Cfg.Channels.RemoveAt(from);
        Cfg.Channels.Insert(to, moved);

        for (int i = 0; i < Cfg.Channels.Count; i++)
            Cfg.Channels[i].Order = i;

        Save();
        plugin.Chatbox.RebuildChannels();
    }

    private void DrawChannelEditor(ChatboxChannelConfig channel)
    {
        string fallback = channel.IsSeparator ? "Separator" : "Channel";
        string title = string.IsNullOrWhiteSpace(channel.Name) ? fallback : channel.Name;

        Layout.Draw(title, DescribeChannel(channel), innerWidth =>
        {
            var back = Row.Draw(
                id: "chatbox-channel-back",
                icon: FontAwesomeIcon.ArrowLeft,
                iconColor: theme.Accent,
                title: "Back to Channels",
                subtitle: "Return to the channel list",
                rowWidth: innerWidth);

            if (back.RowClicked)
            {
                editingChannelId = null;
                pendingScrollTop = true;
            }
        });

        if (editingChannelId == null)
            return;

        if (channel.IsSeparator)
        {
            DrawSeparatorIdentity(channel);
            ApplyPendingChannelChanges();
            return;
        }

        DrawChannelIdentity(channel);
        DrawChannelSources(channel);
        DrawChannelExtraChat(channel);
        DrawChannelSending(channel);
        DrawChannelBehaviour(channel);
        DrawChannelHistory(channel);

        ApplyPendingChannelChanges();
    }

    private void DrawSeparatorIdentity(ChatboxChannelConfig channel) =>
        Card.Draw($"chatbox-separator-{channel.Id}", innerWidth =>
        {
            theme.WrappedText(
                "A separator splits the navigation into groups. Drag it between channels to place it.",
                innerWidth,
                theme.MutedText);
            theme.SpacerY(0.6f);

            DrawToggleRow(
                $"chatbox-enabled-{channel.Id}", FontAwesomeIcon.PowerOff,
                "Enabled", "Disabled separators are hidden everywhere.",
                innerWidth,
                () => channel.Enabled,
                v => channel.Enabled = v,
                UiTheme.TileGreen);

            DrawToggleRow(
                $"chatbox-nav-{channel.Id}", FontAwesomeIcon.Bars,
                "Show in Navigation", "Draws the separator in the chatbox navigation.",
                innerWidth, () => channel.ShowInNav, v => channel.ShowInNav = v);

            DrawTextRow(
                $"chatbox-name-{channel.Id}", FontAwesomeIcon.Tag,
                "Label", "Optional caption. Leave empty for a plain divider.",
                innerWidth, () => channel.Name, v => channel.Name = v, 32, "Category");
        }, "Separator");

    private void DrawChannelIdentity(ChatboxChannelConfig channel) =>
        Card.Draw($"chatbox-identity-{channel.Id}", innerWidth =>
        {
            DrawToggleRow(
                $"chatbox-enabled-{channel.Id}", FontAwesomeIcon.PowerOff,
                "Enabled", "Messages are only captured while the channel is enabled.",
                innerWidth,
                () => channel.Enabled,
                v =>
                {
                    channel.Enabled = v;
                    plugin.Chatbox.RebuildChannels();
                },
                UiTheme.TileGreen);

            DrawToggleRow(
                $"chatbox-nav-{channel.Id}", FontAwesomeIcon.Bars,
                "Show in Navigation", "Lists the channel in the chatbox sidebar.",
                innerWidth, () => channel.ShowInNav, v => channel.ShowInNav = v);

            DrawTextRow(
                $"chatbox-name-{channel.Id}", FontAwesomeIcon.Tag,
                "Name", "Shown in the chatbox navigation.",
                innerWidth, () => channel.Name, v => channel.Name = v, 64, "Channel name");

            DrawTextRow(
                $"chatbox-short-{channel.Id}", FontAwesomeIcon.Font,
                "Rail Label", "Up to six characters, used by the server rail.",
                innerWidth, () => channel.ShortLabel, v => channel.ShortLabel = v, 6, "ABC", 120f);

            DrawTextRow(
                $"chatbox-icon-{channel.Id}", FontAwesomeIcon.Image,
                "Icon URL", "Optional image shown instead of the label.",
                innerWidth, () => channel.IconUrl, v => channel.IconUrl = v, 260, "https://...", 320f);

            DrawColorRow(
                $"chatbox-color-{channel.Id}",
                "Colour", "Tints the channel entry and its names.",
                innerWidth, () => channel.Color, v => channel.Color = v);

            DrawToggleRow(
                $"chatbox-override-color-{channel.Id}", FontAwesomeIcon.Palette,
                "Override Chat Colours", "Messages take this channel's colour instead of the global colour of their chat type.",
                innerWidth, () => channel.OverrideChatColor, v => channel.OverrideChatColor = v);

            DrawToggleRow(
                $"chatbox-custom-tile-{channel.Id}", FontAwesomeIcon.Palette,
                "Custom Rail Tile Background",
                "Off uses the theme colour. The tile still turns the channel colour while you are on it.",
                innerWidth, () => channel.CustomTileColor, v => channel.CustomTileColor = v);

            if (channel.CustomTileColor)
            {
                DrawColorRow(
                    $"chatbox-tile-color-{channel.Id}",
                    "Rail Tile Background", "Background of this channel's server rail button.",
                    innerWidth, () => channel.TileColor, v => channel.TileColor = v);
            }
        }, "Identity");

    private void DrawChannelSources(ChatboxChannelConfig channel) =>
        Card.Draw($"chatbox-sources-{channel.Id}", innerWidth =>
        {
            theme.WrappedText(
                "Which in-game chat types land in this channel. Game Master messages always arrive.",
                innerWidth,
                theme.MutedText);
            theme.SpacerY(0.6f);

            Chips.Draw(
                $"chatbox-types-{channel.Id}",
                innerWidth,
                SelectableChatGroups(),
                key => IsChatKeySelected(channel, key),
                key => ToggleChatKey(channel, key),
                (keys, enabled) => SetChatTypes(channel, keys, enabled),
                key => ChatHintFor(channel, key));
        }, "Game Chats");

    private static bool ApplyChatType(ChatboxChannelConfig channel, XivChatType type, bool enabled)
    {
        if (channel.GameChatTypes.Contains(type) == enabled)
            return false;

        if (enabled)
            channel.GameChatTypes.Add(type);
        else
            channel.GameChatTypes.Remove(type);

        if (!ChatTypes.IsTell(type))
            return true;

        if (enabled)
        {
            if (!channel.GameChatTypes.Contains(XivChatType.TellOutgoing))
                channel.GameChatTypes.Add(XivChatType.TellOutgoing);
        }
        else
        {
            channel.GameChatTypes.Remove(XivChatType.TellOutgoing);
        }

        return true;
    }

    private static bool IsChatKeySelected(ChatboxChannelConfig channel, string key)
    {
        var types = ResolveChatTypes(key);

        return types.Count > 0 && types.All(channel.GameChatTypes.Contains);
    }

    private void ToggleChatKey(ChatboxChannelConfig channel, string key)
    {
        var types = ResolveChatTypes(key);

        if (types.Count == 0)
            return;

        ApplyChatTypes(channel, types, !types.All(channel.GameChatTypes.Contains));
    }

    private void SetChatTypes(ChatboxChannelConfig channel, IReadOnlyList<string> keys, bool enabled) =>
        ApplyChatTypes(channel, keys.SelectMany(ResolveChatTypes).ToList(), enabled);

    private void ApplyChatTypes(ChatboxChannelConfig channel, IReadOnlyList<XivChatType> types, bool enabled)
    {
        bool changed = false;

        foreach (var type in types)
            changed |= ApplyChatType(channel, type, enabled);

        if (!changed)
            return;

        Save();
        plugin.Chatbox.RebuildChannels();
    }

    private void DrawChannelExtraChat(ChatboxChannelConfig channel)
    {
        var mappings = plugin.Config.Chat.ExtraChatMappings;
        var loaded = Services.Features.ExtraChatService.IsLoaded();

        if (!loaded && mappings.Count == 0 && !ChatboxService.HasExtraChat(channel))
            return;

        Card.Draw($"chatbox-extrachat-{channel.Id}", innerWidth =>
        {
            var items = new List<DropdownItem> { new() { Key = string.Empty, Label = "None" } };
            items.AddRange(mappings.Keys
                .Append(channel.ExtraChatChannel)
                .Where(label => label.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(label => label, StringComparer.OrdinalIgnoreCase)
                .Select(label => new DropdownItem { Key = label, Label = label }));

            Row.Draw(
                id: $"chatbox-extrachat-row-{channel.Id}",
                icon: FontAwesomeIcon.ProjectDiagram,
                iconColor: UiTheme.TilePurple,
                title: "ExtraChat Channel",
                subtitle: loaded
                    ? "Messages from this ExtraChat channel land here, and everything sent from this channel goes out through ExtraChat. Channels are found under Chats, ExtraChat Mappings."
                    : "ExtraChat isn't loaded. Nothing arrives or sends until it is.",
                controlWidth: 240f,
                drawControl: (pos, width) =>
                {
                    ImGui.SetCursorScreenPos(pos);
                    theme.OptionPicker(
                        $"chatbox-extrachat-picker-{channel.Id}",
                        channel.ExtraChatChannel,
                        items,
                        key =>
                        {
                            channel.ExtraChatChannel = key;
                            Save();
                        },
                        width);
                },
                rowWidth: innerWidth);
        }, "ExtraChat");
    }

    private void DrawChannelSending(ChatboxChannelConfig channel) =>
        Card.Draw($"chatbox-sending-{channel.Id}", innerWidth =>
        {
            var items = ChatTypes.Sendable
                .Select(type => new DropdownItem
                {
                    Key = type.ToString(),
                    Label = ChatboxService.LabelFor(type),
                    Group = ChatTypes.SendGroup(type),
                })
                .ToList();

            Row.Draw(
                id: $"chatbox-sendtype-{channel.Id}",
                icon: FontAwesomeIcon.Reply,
                iconColor: theme.Accent,
                title: "Send as",
                subtitle: "Game chat types this channel may send in. Pick none to follow the picker next to the chatbox input, one to pin it, or several to swap between them there.",
                controlWidth: 240f,
                drawControl: (pos, width) =>
                {
                    ImGui.SetCursorScreenPos(pos);
                    theme.MultiPicker(
                        $"chatbox-sendtype-picker-{channel.Id}",
                        SendTypePreview(channel),
                        channel.SendGameChatTypes.Count > 0,
                        items,
                        key => Enum.TryParse<XivChatType>(key, out var parsed)
                               && channel.SendGameChatTypes.Contains(parsed),
                        key => ToggleSendType(channel, key),
                        width);
                },
                rowWidth: innerWidth);
        }, "Sending");

    private static string SendTypePreview(ChatboxChannelConfig channel) => channel.SendGameChatTypes.Count switch
    {
        0 => "None",
        1 => ChatboxService.LabelFor(channel.SendGameChatTypes[0]),
        var count => $"{count} chat types",
    };

    private void ToggleSendType(ChatboxChannelConfig channel, string key)
    {
        if (!Enum.TryParse<XivChatType>(key, out var parsed)) return;

        if (!channel.SendGameChatTypes.Remove(parsed))
            channel.SendGameChatTypes.Add(parsed);

        if (!channel.SendGameChatTypes.Contains(channel.ActiveSendGameChatType))
            channel.ActiveSendGameChatType = XivChatType.None;

        Save();
    }

    private void DrawChannelBehaviour(ChatboxChannelConfig channel) =>
        Card.Draw($"chatbox-behaviour-{channel.Id}", innerWidth =>
        {
            DrawToggleRow(
                $"chatbox-mute-{channel.Id}", FontAwesomeIcon.BellSlash,
                "Mute Notifications", "No sounds, badges or popups from this channel.",
                innerWidth, () => channel.MuteNotifications, v => channel.MuteNotifications = v);

            DrawToggleRow(
                $"chatbox-gamesound-{channel.Id}", FontAwesomeIcon.VolumeMute,
                "Mute the Game Sound", "Turns off the game's own arrival sound for this channel's chat types.",
                innerWidth, () => channel.MuteGameSound, v => channel.MuteGameSound = v);

            DrawToggleRow(
                $"chatbox-allmention-{channel.Id}", FontAwesomeIcon.At,
                "Treat every Message as Mention", "Every message here counts as a mention.",
                innerWidth, () => channel.TreatAllAsMention, v => channel.TreatAllAsMention = v);

            DrawToggleRow(
                $"chatbox-ads-{channel.Id}", FontAwesomeIcon.Filter,
                "Hide Advertisements", "Uses the Advertisement Filter from the Chats page. Blocked messages collapse into a placeholder.",
                innerWidth, () => channel.FilterAdvertisements, v => channel.FilterAdvertisements = v);

            DrawToggleRow(
                $"chatbox-scroll-unread-{channel.Id}", FontAwesomeIcon.LevelUpAlt,
                "Jump to first unread Message",
                "Opening this channel scrolls up to where you stopped reading instead of to the newest message.",
                innerWidth, () => channel.ScrollToFirstUnread, v => channel.ScrollToFirstUnread = v);
        }, "Behaviour");

    private void DrawChannelHistory(ChatboxChannelConfig channel) =>
        Card.Draw($"chatbox-history-{channel.Id}", innerWidth =>
        {
            DrawToggleRow(
                $"chatbox-persist-{channel.Id}", FontAwesomeIcon.Save,
                "Save History", "Keeps this channel's messages on disk between sessions.",
                innerWidth, () => channel.PersistHistory, v => channel.PersistHistory = v);

            DrawIntSliderRow(
                $"chatbox-limit-{channel.Id}", FontAwesomeIcon.Sort,
                "Messages loaded",
                channel.MaxMessages <= 0
                    ? $"0 uses the global default ({Cfg.MaxMessagesPerChannel})."
                    : "How many messages this channel loads. Older ones stay on disk and load on demand.",
                innerWidth, 0, 50000,
                () => channel.MaxMessages, v => channel.MaxMessages = v);

            DrawActionRow(
                $"chatbox-forget-{channel.Id}", FontAwesomeIcon.TrashAlt, UiTheme.TileRed,
                "Delete History", $"{plugin.Chatbox.Store.CountFor(channel.Id)} messages stored.",
                "Delete History", innerWidth,
                () => plugin.Chatbox.ForgetChannel(channel.Id));
        }, "History");
}
