using System.Linq;
using System.Numerics;
using Cordi.Services;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Components;

public sealed class StatsPopup
{
    private const string PopupId = "##cordi-stats-popup";

    private readonly UiTheme theme;
    private readonly HeaderStatsService stats;

    private HeaderStat stat;
    private HeaderStat? openAtPress;
    private Vector2 anchor;
    private float height;

    public StatsPopup(UiTheme theme, HeaderStatsService stats)
    {
        this.theme = theme;
        this.stats = stats;
    }

    public void Toggle(HeaderStat target, Vector2 bottomRight)
    {
        if (openAtPress == target)
        {
            openAtPress = null;
            return;
        }

        stat = target;
        anchor = bottomRight;
        _ = stats.Open(target);
        ImGui.OpenPopup(PopupId);
    }

    public void Draw()
    {
        var open = ImGui.IsPopupOpen(PopupId);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) openAtPress = open ? stat : null;
        if (!open) return;

        var width = theme.Scaled(UiTheme.StatsPopupWidth);
        var viewport = ImGui.GetWindowViewport();
        var position = new Vector2(anchor.X - width, anchor.Y + theme.Gap(0.5f));
        var lowest = Vector2.Max(viewport.WorkPos, viewport.WorkPos + viewport.WorkSize - new Vector2(width, height));

        ImGui.SetNextWindowPos(Vector2.Clamp(position, viewport.WorkPos, lowest), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(width, 0f), ImGuiCond.Always);

        using var scope = theme.PickerPopupScope(1f);
        using var popup = ImRaii.Popup(PopupId, ImGuiWindowFlags.NoMove);
        if (!popup) return;

        theme.ApplyFontScale();
        DrawView(stats.View(stat), ImGui.GetContentRegionAvail().X);
        height = ImGui.GetWindowHeight();
    }

    private void DrawView(HeaderStatsView? view, float width)
    {
        if (view == null)
        {
            theme.MutedLabel("Loading...");
            return;
        }

        if (view.Tiles.Count == 0)
        {
            theme.WrappedText(view.EmptyHint, width, theme.MutedText);
            return;
        }

        var gap = theme.Gap(0.7f);
        var tile = new Vector2((width - gap * (view.Tiles.Count - 1)) / view.Tiles.Count, theme.Scaled(UiTheme.StatTileHeight));

        for (var i = 0; i < view.Tiles.Count; i++)
        {
            if (i > 0) ImGui.SameLine(0f, gap);
            theme.StatTile(tile, view.Tiles[i].Label, view.Tiles[i].Value);
        }

        DrawTitle("Last 14 days");

        if (view.Days.Count == 0)
            theme.MutedLabel(view.EmptyHint);
        else
            theme.BarChart("##stats-days", view.Days.Select(d => d.Count).ToArray(),
                new Vector2(width, theme.Scaled(UiTheme.BarChartHeight)),
                i => $"{view.Days[i].Day:ddd d MMM}: {view.Days[i].Count:N0}");

        foreach (var section in view.Sections)
        {
            DrawTitle(section.Title);
            if (section.Rows.Count == 0) theme.MutedLabel(view.EmptyHint);
            foreach (var row in section.Rows) theme.StatLine(row.Label, row.Value, width);
        }
    }

    private void DrawTitle(string title)
    {
        theme.SpacerY(0.6f);
        using (ImRaii.PushColor(ImGuiCol.Text, theme.AccentHover))
            ImGui.TextUnformatted(title);
    }
}
