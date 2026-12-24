using System.Collections.Generic;
using System.Numerics;
using Cordi.Services;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Windows;

public sealed partial class ConfigWindow
{
    private void DrawTopBar()
    {
        float height = theme.Scaled(UiTheme.StatChipHeight) + theme.Gap(1.5f);

        using var bar = ImRaii.Child("##cordi-topbar", new Vector2(0, height), false);
        if (!bar)
            return;

        var origin = ImGui.GetCursorScreenPos();
        float availWidth = ImGui.GetContentRegionAvail().X;
        float chipTop = origin.Y;

        var chips = BuildStatChips();
        float chipsWidth = 0f;
        StatChipClick? click = null;

        if (chips.Count > 0)
        {
            bool compact = availWidth - statChips.Measure(chips, false) - theme.Gap(2f) < theme.Scaled(UiTheme.SearchMinWidth);
            chipsWidth = statChips.Draw(chips, new Vector2(origin.X + availWidth, chipTop), compact, out click);
        }

        if (click is { } hit)
            statsPopup.Toggle(hit.Stat, hit.BottomRight);

        statsPopup.Draw();

        float searchWidth = availWidth - chipsWidth - theme.Gap(2f);
        float maxSearchWidth = theme.Scaled(320f);
        if (searchWidth > maxSearchWidth)
            searchWidth = maxSearchWidth;

        if (searchWidth > theme.Scaled(120f))
        {
            ImGui.SetCursorScreenPos(new Vector2(origin.X, chipTop + theme.Scaled(10f)));
            searchBox.Draw(searchWidth);
        }

        ImGui.SetCursorScreenPos(new Vector2(origin.X, chipTop + theme.Scaled(UiTheme.StatChipHeight) + theme.Gap(0.6f)));
    }

    private (bool Messages, bool Peers, bool Emotes, long MessageCount, long PeerCount, long EmoteCount) statChipKey;
    private IReadOnlyList<StatChip>? statChipCache;

    private IReadOnlyList<StatChip> BuildStatChips()
    {
        var stats = config.Stats;
        var key = (config.Chat.Mappings.Count > 0, config.Peeper.Enabled, config.EmoteLog.Enabled,
            stats.TotalMessages, stats.TotalPeepsTracked, stats.TotalEmotesTracked);

        if (statChipCache != null && key == statChipKey)
            return statChipCache;

        statChipKey = key;
        var chips = new List<StatChip>();
        statChipCache = chips;

        if (config.Chat.Mappings.Count > 0)
        {
            chips.Add(new StatChip
            {
                Stat = HeaderStat.Messages,
                Label = "Messages",
                Value = stats.TotalMessages.ToString("N0"),
                Icon = FontAwesomeIcon.CommentDots,
                Tooltip = "Total messages relayed with Discord, click for stats",
            });
        }

        if (config.Peeper.Enabled)
        {
            chips.Add(new StatChip
            {
                Stat = HeaderStat.Peers,
                Label = "Peers",
                Value = stats.TotalPeepsTracked.ToString("N0"),
                Icon = FontAwesomeIcon.UserFriends,
                Tooltip = "Times players looked at you, click for stats",
            });
        }

        if (config.EmoteLog.Enabled)
        {
            chips.Add(new StatChip
            {
                Stat = HeaderStat.Emotes,
                Label = "Emotes",
                Value = stats.TotalEmotesTracked.ToString("N0"),
                Icon = FontAwesomeIcon.SmileBeam,
                Tooltip = "Emotes used on you, click for stats",
            });
        }

        return chips;
    }
}
