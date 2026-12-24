using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Core;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Tabs;

public class NotificationsTab : ConfigTabBase
{
    private static string CornerLabel(PopupCorner corner) => corner switch
    {
        PopupCorner.TopLeft => "Top left",
        PopupCorner.TopCenter => "Top centre",
        PopupCorner.TopRight => "Top right",
        PopupCorner.BottomLeft => "Bottom left",
        PopupCorner.BottomCenter => "Bottom centre",
        _ => "Bottom right",
    };

    private static readonly DropdownItem[] Formats =
    [
        new() { Key = nameof(PopupFormat.Merge), Label = "Merge" },
        new() { Key = nameof(PopupFormat.Separate), Label = "Separate" },
        new() { Key = nameof(PopupFormat.Stack), Label = "Stack" },
    ];

    private static readonly DropdownItem[] Groupings =
    [
        new() { Key = nameof(PopupGrouping.PerChannel), Label = "One pile per channel" },
        new() { Key = nameof(PopupGrouping.Everything), Label = "One pile for everything" },
    ];

    private static string FormatSubtitle(PopupFormat format) => format switch
    {
        PopupFormat.Separate => "Every message gets its own popup.",
        PopupFormat.Stack => "Newest in front, older ones behind it. Hover to read them all.",
        _ => "Repeats become one popup with the newest message and a count.",
    };

    private readonly CornerPicker _cornerPicker;

    private static readonly (string Section, (PopupKind Kind, FontAwesomeIcon Icon, string Title, string Subtitle)[] Rows)[] Groups =
    {
        ("Discord bot", new[]
        {
            (PopupKind.BotConnected, FontAwesomeIcon.PlugCircleCheck, "Connected", "When the bot comes online or is back after a drop."),
            (PopupKind.BotConnectionLost, FontAwesomeIcon.PlugCircleExclamation, "Connection lost", "When the bot stays offline for more than 10 seconds."),
            (PopupKind.BotCannotConnect, FontAwesomeIcon.PlugCircleXmark, "Can't connect", "When the bot can't start, with the reason."),
            (PopupKind.DiscordSendFailed, FontAwesomeIcon.PaperPlane, "Messages failed to send", "When Cordi gives up sending something to Discord."),
            (PopupKind.TellThreadCreated, FontAwesomeIcon.CommentMedical, "Tell thread created", "When a new tell partner gets a Discord thread."),
        }),
        ("Discord → game", new[]
        {
            (PopupKind.RelaySent, FontAwesomeIcon.Reply, "Reply sent in game", "When a message you wrote in Discord was sent in game."),
            (PopupKind.RelayFailed, FontAwesomeIcon.ExclamationCircle, "Reply could not be sent", "When a Discord reply couldn't reach the game."),
        }),
        ("Party Radar", new[]
        {
            (PopupKind.PartyMember, FontAwesomeIcon.UserFriends, "Member joined or left", "Someone joins or leaves your party."),
            (PopupKind.PartyFull, FontAwesomeIcon.Users, "Party full", "Your party reaches 8 members."),
        }),
        ("ExtraChat", new[]
        {
            (PopupKind.ExtraChatDiscovered, FontAwesomeIcon.Search, "New channel discovered", "An ExtraChat channel that isn't mapped yet."),
            (PopupKind.ExtraChatSynced, FontAwesomeIcon.Sync, "Sync finished", "After syncing channels from ExtraChat."),
        }),
        ("Cordi", new[]
        {
            (PopupKind.TranslationFailing, FontAwesomeIcon.Language, "Translation failing", "Once, until translation works again."),
            (PopupKind.Updated, FontAwesomeIcon.Gift, "Updated to a new version", "After Cordi updates. Click to see what's new."),
            (PopupKind.ErrorsLogged, FontAwesomeIcon.Bug, "Errors were logged", "Click to open the Logs tab."),
            (PopupKind.AudioDevice, FontAwesomeIcon.VolumeMute, "Audio device unavailable", "The selected output device is missing."),
            (PopupKind.Lodestone, FontAwesomeIcon.Globe, "Lodestone lookup failed", "A character couldn't be found."),
            (PopupKind.SlashCommands, FontAwesomeIcon.Code, "Slash command results", "Registering or removing Discord commands."),
        }),
    };

    public override string Label => "Notifications";

    public NotificationsTab(CordiPlugin plugin, UiTheme theme) : base(plugin, theme)
    {
        _cornerPicker = new CornerPicker(theme);
    }

    private NotificationConfig Settings => plugin.Config.Notifications;

    protected override IReadOnlyList<(string Label, Action Draw)> GetSubTabs() => new (string, Action)[]
    {
        ("Popups", DrawPopups),
        ("Which popups", DrawKinds),
    };

    private void DrawPopups()
    {
        Card.Draw("notifications-master", innerWidth =>
        {
            DrawToggleRow("notifications-enabled", FontAwesomeIcon.Bell, theme.Accent,
                "Show popups", "Turn off to silence every Cordi popup.",
                innerWidth, () => Settings.Enabled, v => Settings.Enabled = v);

            Row.Draw(
                id: "notifications-test",
                icon: FontAwesomeIcon.Play,
                iconColor: UiTheme.TileGreen,
                title: "Send test popup",
                subtitle: "Shows one sample of each look: info, success, warning and error.",
                controlWidth: 140f,
                drawControl: (pos, width) =>
                {
                    float buttonHeight = theme.Scaled(32f);
                    ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + (theme.Scaled(UiTheme.ControlHeight) - buttonHeight) * 0.5f));
                    if (theme.SecondaryButton("Test", new Vector2(width, buttonHeight)))
                        plugin.NotificationManager.SendTest();
                },
                rowWidth: innerWidth);

            DrawChoiceRow("notifications-format", FontAwesomeIcon.Clone, "Format", FormatSubtitle(Settings.Format),
                innerWidth, Formats, Settings.Format, v => Settings.Format = v);

            if (Settings.Format == PopupFormat.Stack)
                DrawChoiceRow("notifications-grouping", FontAwesomeIcon.LayerGroup, "Stack grouping",
                    "Whether each channel gets its own pile.",
                    innerWidth, Groupings, Settings.Grouping, v => Settings.Grouping = v);
        }, label: "Popups");

        theme.SpacerY(1f);

        Card.Draw("notifications-placement", innerWidth =>
        {
            ImGui.TextUnformatted("Corner");
            using (ImRaii.PushColor(ImGuiCol.Text, theme.MutedText))
                ImGui.TextUnformatted($"{CornerLabel(Settings.Corner)}. Popups stack away from this corner.");
            theme.SpacerY(0.4f);
            _cornerPicker.Draw("notifications-corner", Settings.Corner, corner =>
            {
                Settings.Corner = corner;
                Save();
            });
            theme.SpacerY(0.6f);

            DrawSliderRow("notifications-offset-x", FontAwesomeIcon.ArrowsAltH, UiTheme.TileBlue,
                "Offset X", "Distance from the side of the screen.", innerWidth,
                0f, 2000f, 1f, () => Settings.OffsetX, v => Settings.OffsetX = v, suffix: " px");
            DrawSliderRow("notifications-offset-y", FontAwesomeIcon.ArrowsAltV, UiTheme.TileBlue,
                "Offset Y", "Distance from the top or bottom of the screen.", innerWidth,
                0f, 2000f, 1f, () => Settings.OffsetY, v => Settings.OffsetY = v, suffix: " px");
            DrawSliderRow("notifications-width", FontAwesomeIcon.TextWidth, UiTheme.TilePurple,
                "Width", "How wide each popup is.", innerWidth,
                200f, 600f, 10f, () => Settings.Width, v => Settings.Width = v, suffix: " px");
            DrawSliderRow("notifications-duration", FontAwesomeIcon.Clock, UiTheme.TilePurple,
                "Duration", "How long a popup stays on screen.", innerWidth,
                2f, 20f, 1f, () => Settings.DurationSeconds, v => Settings.DurationSeconds = v, suffix: " s");
            DrawNumberRow("notifications-max", FontAwesomeIcon.LayerGroup, UiTheme.TilePurple,
                "Max shown", Settings.Format == PopupFormat.Stack
                    ? "How many piles show at once. The quietest one closes first."
                    : "Older popups close early beyond this.", innerWidth,
                1, 8, () => Settings.MaxShown, v => Settings.MaxShown = v);
        }, label: "Position & look");

        theme.SpacerY(1f);

        Card.Draw("notifications-quiet", innerWidth =>
        {
            DrawToggleRow("notifications-quiet-combat", FontAwesomeIcon.FistRaised, UiTheme.TileRed,
                "In combat", "Skip popups while you're in combat.",
                innerWidth, () => Settings.QuietInCombat, v => Settings.QuietInCombat = v);
            DrawToggleRow("notifications-quiet-duty", FontAwesomeIcon.Dungeon, UiTheme.TileRed,
                "In a duty", "Skip popups inside dungeons, trials and raids.",
                innerWidth, () => Settings.QuietInDuty, v => Settings.QuietInDuty = v);
            DrawToggleRow("notifications-quiet-cutscene", FontAwesomeIcon.Film, UiTheme.TileRed,
                "In a cutscene or GPose", "Skip popups while a cutscene or GPose is running.",
                innerWidth, () => Settings.QuietInCutscene, v => Settings.QuietInCutscene = v);
        }, label: "Quiet times");
    }

    private void DrawChoiceRow<T>(string id, FontAwesomeIcon icon, string title, string subtitle, float innerWidth,
        DropdownItem[] items, T current, Action<T> set) where T : struct, Enum
    {
        Row.Draw(
            id: id,
            icon: icon,
            iconColor: UiTheme.TilePurple,
            title: title,
            subtitle: subtitle,
            controlWidth: 200f,
            drawControl: (pos, width) =>
            {
                ImGui.SetCursorScreenPos(pos);
                theme.OptionPicker(id, current.ToString(), items, key =>
                {
                    set(Enum.Parse<T>(key));
                    Save();
                }, width);
            },
            rowWidth: innerWidth);
    }

    private void DrawKinds()
    {
        Card.Draw("notifications-chatbox", innerWidth =>
        {
            DrawKindRow(PopupKind.Mention, FontAwesomeIcon.At, "Mentions", "When you're mentioned in any channel. Click to open it.", innerWidth);

            var conversations = plugin.Config.Chatbox.Conversations;
            DrawToggleRow("notifications-dm", FontAwesomeIcon.Envelope, UiTheme.TileTeal,
                "Direct messages", "A popup for every new direct message.",
                innerWidth, () => conversations.PopupOnMessage, v => conversations.PopupOnMessage = v);

            foreach (var channel in plugin.Config.Chatbox.Channels.Where(c => !c.IsSeparator))
            {
                var muted = channel.MuteNotifications;
                DrawToggleRow($"notifications-channel-{channel.Id}",
                    muted ? FontAwesomeIcon.BellSlash : FontAwesomeIcon.Hashtag, channel.Color,
                    muted ? $"{channel.Name} (muted)" : channel.Name,
                    muted
                        ? "Muted in ChatBox: no unread badges, pulse or mention sound. Popups still follow this switch."
                        : "A popup for every new message in this channel.",
                    innerWidth, () => channel.PopupOnMessage, v => channel.PopupOnMessage = v);
            }
        }, label: "ChatBox");

        foreach (var (section, rows) in Groups)
        {
            theme.SpacerY(1f);
            Card.Draw($"notifications-{section}", innerWidth =>
            {
                foreach (var (kind, icon, title, subtitle) in rows)
                    DrawKindRow(kind, icon, title, subtitle, innerWidth);
            }, label: section);
        }
    }

    private void DrawKindRow(PopupKind kind, FontAwesomeIcon icon, string title, string subtitle, float innerWidth) =>
        DrawToggleRow($"notifications-kind-{kind}", icon, theme.Accent, title, subtitle, innerWidth,
            () => Settings.IsOn(kind), v => Settings.Set(kind, v));
}
