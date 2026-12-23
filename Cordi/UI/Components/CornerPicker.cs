using System;
using System.Numerics;
using Cordi.Configuration;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;

namespace Cordi.UI.Components;

public sealed class CornerPicker
{
    private static readonly PopupCorner[] Corners = Enum.GetValues<PopupCorner>();

    private readonly UiTheme theme;

    public CornerPicker(UiTheme theme)
    {
        this.theme = theme;
    }

    public void Draw(string id, PopupCorner current, Action<PopupCorner> onSelect)
    {
        var size = new Vector2(theme.Scaled(300f), theme.Scaled(150f));
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var radius = theme.Radius();
        var pad = theme.Scaled(8f);
        var cellSize = new Vector2((size.X - pad * 4f) / 3f, (size.Y - pad * 3f) / 2f);
        var accent = theme.Accent;

        draw.AddRectFilled(origin, origin + size, ImGui.GetColorU32(theme.CardBg), radius);
        draw.AddRect(origin, origin + size, ImGui.GetColorU32(theme.Border), radius);

        foreach (var corner in Corners)
        {
            var column = (int)corner % 3;
            var row = (int)corner / 3;
            var min = origin + new Vector2(pad + column * (cellSize.X + pad), pad + row * (cellSize.Y + pad));
            var max = min + cellSize;

            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##{id}-{corner}", cellSize) && corner != current) onSelect(corner);
            var hovered = ImGui.IsItemHovered();
            if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

            var selected = corner == current;
            var fill = selected ? accent with { W = 0.26f } : theme.Text with { W = hovered ? 0.09f : 0.03f };
            draw.AddRectFilled(min, max, ImGui.GetColorU32(fill), theme.Radius(0.6f));
            if (selected)
                draw.AddRect(min, max, ImGui.GetColorU32(accent with { W = 0.85f }), theme.Radius(0.6f),
                    ImDrawFlags.None, theme.Scaled(1.5f));

            DrawBars(draw, min, max, column, row, selected, accent);
        }

        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + size.Y));
        ImGui.Dummy(new Vector2(size.X, 0f));
    }

    private void DrawBars(ImDrawListPtr draw, Vector2 min, Vector2 max, int column, int row, bool selected, Vector4 accent)
    {
        var inset = theme.Scaled(7f);
        var barHeight = theme.Scaled(6f);
        var barGap = theme.Scaled(4f);
        var barWidth = (max.X - min.X) * 0.6f;

        var x = column switch
        {
            0 => min.X + inset,
            1 => min.X + (max.X - min.X - barWidth) * 0.5f,
            _ => max.X - inset - barWidth,
        };
        var y = row == 0 ? min.Y + inset : max.Y - inset - barHeight * 2f - barGap;

        for (var i = 0; i < 2; i++)
        {
            var top = y + i * (barHeight + barGap);
            var color = selected
                ? accent with { W = i == 0 ? 1f : 0.45f }
                : theme.Text with { W = i == 0 ? 0.22f : 0.12f };
            draw.AddRectFilled(new Vector2(x, top), new Vector2(x + barWidth, top + barHeight),
                ImGui.GetColorU32(color), barHeight * 0.5f);
        }
    }
}
