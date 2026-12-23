using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Cordi.Services;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Components;

public readonly record struct PopupCardSlot(CordiNotification Popup, Vector2 Position, Vector2 Size, float Alpha,
    float Progress, int Count, bool ShowContent, bool Interactive);

public readonly record struct PopupPileResult(CordiNotification? Clicked, CordiNotification? Closed, bool Hovered);

internal enum PopupCardAction
{
    None,
    Click,
    Close,
}

public sealed class PopupCard
{
    private const int MaxMessageLines = 4;
    private const float TitleGap = 3f;

    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing |
        ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoScrollWithMouse;

    private readonly UiTheme theme;

    public PopupCard(UiTheme theme)
    {
        this.theme = theme;
    }

    private float AccentBar => theme.Scaled(UiTheme.PopupAccentBarWidth);
    private float PadX => theme.PadX(1.2f);
    private float PadY => theme.PadY(1.1f);
    private float IconBox => theme.Scaled(UiTheme.PopupIconBox);
    private float IconGap => theme.Gap(1.2f);
    private float CloseBox => theme.Scaled(UiTheme.PopupCloseBox);

    private float TextWidth(float width) =>
        MathF.Max(width - AccentBar - PadX * 2f - IconBox - IconGap - CloseBox, 40f);

    private List<string> Lines(CordiNotification popup, float width) =>
        WrapLines(popup.Message, TextWidth(width), MaxMessageLines, text => ImGui.CalcTextSize(text).X);

    public float Measure(CordiNotification popup, float width)
    {
        var lineHeight = ImGui.GetTextLineHeight();
        var lines = Lines(popup, width).Count;
        var body = lineHeight + (lines > 0 ? theme.Scaled(TitleGap) + lines * lineHeight : 0f);
        return PadY * 2f + MathF.Max(body, IconBox) + theme.Scaled(UiTheme.PopupProgressHeight);
    }

    public PopupPileResult DrawPile(string id, IReadOnlyList<PopupCardSlot> backToFront, bool interactive)
    {
        var visible = backToFront.Where(slot => slot.Alpha > 0.005f).ToArray();
        if (visible.Length == 0) return default;

        var min = visible.Select(slot => slot.Position).Aggregate(Vector2.Min);
        var max = visible.Select(slot => slot.Position + slot.Size).Aggregate(Vector2.Max);

        ImGui.SetNextWindowPos(min, ImGuiCond.Always);
        ImGui.SetNextWindowSize(max - min + Vector2.One, ImGuiCond.Always);

        using var padding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        using var border = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, 0f);

        CordiNotification? clicked = null;
        CordiNotification? closed = null;
        var hovered = false;

        if (ImGui.Begin(id, interactive ? BaseFlags : BaseFlags | ImGuiWindowFlags.NoInputs))
        {
            hovered = interactive && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            foreach (var slot in visible)
            {
                using var scope = ImRaii.PushId(slot.Popup.Id);
                using var fade = ImRaii.PushStyle(ImGuiStyleVar.Alpha, slot.Alpha);
                var action = DrawCard(slot, hovered);
                if (action == PopupCardAction.Close) closed = slot.Popup;
                else if (action == PopupCardAction.Click) clicked = slot.Popup;
            }
        }
        ImGui.End();

        return new PopupPileResult(clicked, closed, hovered);
    }

    private PopupCardAction DrawCard(PopupCardSlot slot, bool pileHovered)
    {
        var popup = slot.Popup;
        var draw = ImGui.GetWindowDrawList();
        var min = new Vector2(MathF.Floor(slot.Position.X), MathF.Floor(slot.Position.Y));
        var max = min + slot.Size;
        var radius = theme.Radius(UiTheme.PopupRadiusMul);
        var accent = AccentFor(popup.Type);
        var hovered = pileHovered && slot.Interactive && ImGui.IsMouseHoveringRect(min, max);

        draw.AddRectFilled(min, max, ImGui.GetColorU32(theme.PanelBg), radius);
        if (hovered) draw.AddRectFilled(min, max, ImGui.GetColorU32(theme.Text with { W = 0.045f }), radius);
        draw.AddRect(min, max, ImGui.GetColorU32(theme.Border), radius, ImDrawFlags.None, theme.Scaled(1f));
        draw.AddRectFilled(min, new Vector2(min.X + AccentBar, max.Y), ImGui.GetColorU32(accent), radius,
            ImDrawFlags.RoundCornersLeft);

        if (!slot.ShowContent) return PopupCardAction.None;

        var lineHeight = ImGui.GetTextLineHeight();
        var textTop = min.Y + PadY;
        var iconCenter = new Vector2(min.X + AccentBar + PadX + IconBox * 0.5f, textTop + lineHeight * 0.5f);
        var textLeft = min.X + AccentBar + PadX + IconBox + IconGap;

        DrawIcon(draw, popup.Type, accent, iconCenter);

        ImGui.SetCursorScreenPos(new Vector2(textLeft, textTop));
        ImGui.TextUnformatted(popup.Title);
        if (slot.Count > 1)
        {
            ImGui.SameLine();
            using (ImRaii.PushColor(ImGuiCol.Text, theme.FaintText))
                ImGui.TextUnformatted($"×{slot.Count}");
        }

        var y = textTop + lineHeight + theme.Scaled(TitleGap);
        using (ImRaii.PushColor(ImGuiCol.Text, theme.MutedText))
        {
            foreach (var line in Lines(popup, slot.Size.X))
            {
                ImGui.SetCursorScreenPos(new Vector2(textLeft, y));
                ImGui.TextUnformatted(line);
                y += lineHeight;
            }
        }

        DrawProgress(draw, min, max, accent, radius, slot.Progress);

        if (!slot.Interactive) return PopupCardAction.None;

        var closeMin = new Vector2(max.X - PadX - CloseBox, textTop + (lineHeight - CloseBox) * 0.5f);
        ImGui.SetCursorScreenPos(closeMin);
        var closed = ImGui.InvisibleButton("##popup-close", new Vector2(CloseBox, CloseBox));
        var closeHovered = ImGui.IsItemHovered();
        if (closeHovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (hovered) DrawCross(draw, closeMin + new Vector2(CloseBox * 0.5f), closeHovered ? theme.Text : theme.MutedText);

        var clicked = hovered && !closeHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (closed) return PopupCardAction.Close;
        return clicked ? PopupCardAction.Click : PopupCardAction.None;
    }

    private void DrawIcon(ImDrawListPtr draw, CordiNotificationType type, Vector4 accent, Vector2 center)
    {
        draw.AddCircleFilled(center, IconBox * 0.5f, ImGui.GetColorU32(accent with { W = accent.W * 0.18f }), 24);

        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        var glyph = GlyphFor(type).ToIconString();
        ImGui.SetCursorScreenPos(center - ImGui.CalcTextSize(glyph) * 0.5f);
        using (ImRaii.PushColor(ImGuiCol.Text, accent))
            ImGui.TextUnformatted(glyph);
    }

    private void DrawProgress(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector4 accent, float radius, float progress)
    {
        var top = max.Y - theme.Scaled(UiTheme.PopupProgressHeight);
        draw.AddRectFilled(new Vector2(min.X, top), max, ImGui.GetColorU32(theme.Text with { W = 0.07f }), radius,
            ImDrawFlags.RoundCornersBottom);

        if (progress <= 0f) return;

        draw.AddRectFilled(new Vector2(min.X, top), new Vector2(min.X + (max.X - min.X) * progress, max.Y),
            ImGui.GetColorU32(accent), radius, ImDrawFlags.RoundCornersBottomLeft);
    }

    private void DrawCross(ImDrawListPtr draw, Vector2 center, Vector4 color)
    {
        var arm = CloseBox * 0.23f;
        var thickness = theme.Scaled(1.6f);
        var col = ImGui.GetColorU32(color);
        draw.AddLine(center - new Vector2(arm, arm), center + new Vector2(arm, arm), col, thickness);
        draw.AddLine(center + new Vector2(arm, -arm), center + new Vector2(-arm, arm), col, thickness);
    }

    public static List<string> WrapLines(string text, float maxWidth, int maxLines, Func<string, float> measure)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(text) || maxWidth <= 0f) return lines;

        foreach (var paragraph in text.Replace("\r", string.Empty).Split('\n'))
        {
            var current = string.Empty;

            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = current.Length == 0 ? word : current + " " + word;
                if (measure(candidate) <= maxWidth)
                {
                    current = candidate;
                    continue;
                }

                if (current.Length > 0) lines.Add(current);
                current = string.Empty;

                foreach (var ch in word)
                {
                    if (current.Length > 0 && measure(current + ch) > maxWidth)
                    {
                        lines.Add(current);
                        current = string.Empty;
                    }

                    current += ch;
                }
            }

            if (current.Length > 0) lines.Add(current);
        }

        if (lines.Count <= maxLines) return lines;

        lines.RemoveRange(maxLines, lines.Count - maxLines);
        lines[maxLines - 1] = Ellipsize(lines[maxLines - 1], maxWidth, measure);
        return lines;
    }

    private static string Ellipsize(string line, float maxWidth, Func<string, float> measure)
    {
        const string suffix = "…";
        var trimmed = line;
        while (trimmed.Length > 1 && measure(trimmed + suffix) > maxWidth)
            trimmed = trimmed[..^1];

        return trimmed.TrimEnd() + suffix;
    }

    private static FontAwesomeIcon GlyphFor(CordiNotificationType type) => type switch
    {
        CordiNotificationType.Success => FontAwesomeIcon.CheckCircle,
        CordiNotificationType.Warning => FontAwesomeIcon.ExclamationTriangle,
        CordiNotificationType.Error => FontAwesomeIcon.TimesCircle,
        _ => FontAwesomeIcon.InfoCircle,
    };

    private Vector4 AccentFor(CordiNotificationType type) => type switch
    {
        CordiNotificationType.Success => UiTheme.ColorSuccessText,
        CordiNotificationType.Warning => UiTheme.ColorWarning,
        CordiNotificationType.Error => UiTheme.ColorDangerText,
        _ => theme.Accent,
    };
}
