using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Themes;

public sealed partial class UiTheme
{
    public const float StatsPopupWidth = 400f;
    public const float StatTileHeight = 52f;
    public const float StatTileValueScale = 1.2f;
    public const float BarChartHeight = 64f;
    public const float BarChartMinBar = 2f;

    public void StatTile(Vector2 size, string label, string value)
    {
        var min = ImGui.GetCursorScreenPos();
        var pad = new Vector2(PadX(0.8f), PadY(0.6f));
        var textWidth = size.X - pad.X * 2f;

        Surface(min, min + size, CardBg);

        ImGui.SetCursorScreenPos(min + pad);
        using (ImRaii.PushColor(ImGuiCol.Text, MutedText)) FittedText(label, textWidth);

        ApplyFontScale(StatTileValueScale);
        ImGui.SetCursorScreenPos(new Vector2(min.X + pad.X, min.Y + size.Y - pad.Y - ImGui.GetTextLineHeight()));
        FittedText(value, textWidth);
        ApplyFontScale();

        ImGui.SetCursorScreenPos(min);
        ImGui.Dummy(size);
    }

    public void StatLine(string label, string value, float width)
    {
        var start = ImGui.GetCursorPosX();
        var valueWidth = ImGui.CalcTextSize(value).X;

        FittedText(label, width - valueWidth - Gap());
        ImGui.SameLine(start + width - valueWidth);
        MutedLabel(value);
    }

    public void BarChart(string id, IReadOnlyList<long> values, Vector2 size, Func<int, string> tooltip)
    {
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id, size);
        if (values.Count == 0) return;

        var draw = ImGui.GetWindowDrawList();
        var step = size.X / values.Count;
        var gap = Gap(0.4f);
        var highest = Math.Max(1, values.Max());
        var hovered = ImGui.IsItemHovered()
            ? Math.Clamp((int)((ImGui.GetMousePos().X - min.X) / step), 0, values.Count - 1)
            : -1;

        for (var i = 0; i < values.Count; i++)
        {
            var height = MathF.Max(Scaled(BarChartMinBar), size.Y * values[i] / highest);
            var left = min.X + step * i;
            var color = values[i] == 0 ? FrameBg : i == hovered ? AccentHover : Accent;

            draw.AddRectFilled(
                new Vector2(left, min.Y + size.Y - height),
                new Vector2(left + step - gap, min.Y + size.Y),
                ImGui.GetColorU32(color),
                Radius(0.4f),
                ImDrawFlags.RoundCornersTop);
        }

        if (hovered >= 0) Tooltip(tooltip(hovered));
    }
}
