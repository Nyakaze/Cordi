using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Themes;

public sealed partial class UiTheme
{
    private string _confirmArmedId = string.Empty;
    private int _confirmArmFrame;

    public void OpenConfirmDialog(string id)
    {
        ImGui.OpenPopup(id);

        _confirmArmedId = id;
        _confirmArmFrame = ImGui.GetFrameCount() + 1;
    }

    public bool ImageViewer(string id, IDalamudTextureWrap? image, string caption, Action<float> drawActions)
    {
        if (!ImGui.IsPopupOpen(id)) return false;

        var viewport = ImGui.GetMainViewport();
        var pad = new Vector2(PadX(1.2f), PadY(1.2f));
        var bar = Scaled(ControlHeight) + Gap(0.6f);
        var room = viewport.WorkSize * ImageViewerFill - pad * 2f - new Vector2(0f, bar);
        var size = new Vector2(Scaled(240f), Scaled(160f));

        if (image != null)
        {
            var fit = MathF.Min(1f, MathF.Min(room.X / MathF.Max(1f, image.Width), room.Y / MathF.Max(1f, image.Height)));
            size = new Vector2(image.Width * fit, image.Height * fit);
        }

        var window = new Vector2(MathF.Max(size.X, Scaled(320f)), size.Y + bar) + pad * 2f;

        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(window, ImGuiCond.Always);

        using var color = ImRaii.PushColor(ImGuiCol.PopupBg, CardBg)
            .Push(ImGuiCol.Border, WindowBorder)
            .Push(ImGuiCol.Text, Text);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.PopupRounding, Radius(1.2f))
            .Push(ImGuiStyleVar.WindowPadding, pad)
            .Push(ImGuiStyleVar.WindowBorderSize, 1f * ImGuiHelpers.GlobalScale);

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoScrollbar;

        if (!ImGui.BeginPopupModal(id, flags)) return false;

        try
        {
            var origin = ImGui.GetCursorScreenPos();
            var offset = new Vector2((ImGui.GetContentRegionAvail().X - size.X) * 0.5f, 0f);

            if (image != null)
            {
                ImGui.SetCursorScreenPos(origin + offset);
                ImGui.Image(image.Handle, size);
            }
            else
            {
                Surface(origin + offset, origin + offset + size, FrameBg, rounding: Radius(0.6f));
                ImGui.Dummy(size);
            }

            ImGui.Dummy(new Vector2(0f, Gap(0.3f)));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(MutedText, Fit(caption, ImGui.GetContentRegionAvail().X * 0.5f));
            ImGui.SameLine();
            drawActions(ImGui.GetContentRegionAvail().X);

            var outside = !ImGui.IsWindowAppearing()
                          && ImGui.IsMouseClicked(ImGuiMouseButton.Left)
                          && !ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);

            if (ImGui.IsKeyPressed(ImGuiKey.Escape) || outside)
            {
                ImGui.CloseCurrentPopup();
                return false;
            }

            return true;
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    public UiConfirmResult ConfirmDialog(
        string id,
        string title,
        string message,
        string confirmLabel,
        string cancelLabel,
        FontAwesomeIcon icon = FontAwesomeIcon.ExclamationTriangle,
        Vector4? accent = null) =>
        FormDialog(id, title, message, confirmLabel, cancelLabel, icon, accent);

    public UiConfirmResult FormDialog(
        string id,
        string title,
        string message,
        string confirmLabel,
        string cancelLabel,
        FontAwesomeIcon icon = FontAwesomeIcon.ExclamationTriangle,
        Vector4? accent = null,
        Action<float>? drawBody = null,
        bool confirmEnabled = true,
        bool closeOnConfirm = true,
        bool close = false,
        float width = ConfirmDialogWidth)
    {
        if (!ImGui.IsPopupOpen(id)) return UiConfirmResult.None;

        var viewport = ImGui.GetMainViewport();

        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(Scaled(width), 0f), ImGuiCond.Always);

        using var color = ImRaii.PushColor(ImGuiCol.PopupBg, CardBg)
            .Push(ImGuiCol.Border, WindowBorder)
            .Push(ImGuiCol.Text, Text);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.PopupRounding, Radius(1.2f))
            .Push(ImGuiStyleVar.WindowPadding, new Vector2(PadX(1.2f), PadY(1.2f)))
            .Push(ImGuiStyleVar.WindowBorderSize, 1f * ImGuiHelpers.GlobalScale);

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar
            | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoScrollbar;

        if (!ImGui.BeginPopupModal(id, flags)) return UiConfirmResult.None;

        var result = UiConfirmResult.None;

        try
        {
            var tint = accent ?? TileAmber;
            var glyph = Scaled(IconTileSize);
            var origin = ImGui.GetCursorScreenPos();

            Surface(origin, origin + new Vector2(glyph, glyph), new Vector4(tint.X, tint.Y, tint.Z, 0.18f), rounding: Radius(0.6f));
            IconGlyph(origin, new Vector2(glyph, glyph), icon, tint);

            ImGui.SetCursorScreenPos(new Vector2(origin.X + glyph + Gap(0.7f), origin.Y));

            using (ImRaii.Group())
            {
                ImGui.TextUnformatted(title);
                ImGui.PushTextWrapPos(0f);
                ImGui.TextColored(MutedText, message);
                ImGui.PopTextWrapPos();
            }

            var bottom = MathF.Max(ImGui.GetCursorScreenPos().Y, origin.Y + glyph);
            ImGui.SetCursorScreenPos(new Vector2(origin.X, bottom));

            if (drawBody != null)
            {
                SpacerY(0.4f);
                drawBody(ImGui.GetContentRegionAvail().X);
            }

            SpacerY(0.4f);
            DividerMark(ImGui.GetContentRegionAvail().X);

            var height = Scaled(ControlHeight);
            var buttonWidth = MathF.Max(Scaled(110f), (ImGui.GetContentRegionAvail().X - Gap(0.6f)) * 0.5f);

            if (SecondaryButton(cancelLabel + "##" + id, new Vector2(buttonWidth, height)))
                result = UiConfirmResult.Cancelled;

            SameLineGap(0.6f);

            using (ImRaii.Disabled(!confirmEnabled))
            {
                if (PrimaryButton(confirmLabel + "##" + id, new Vector2(buttonWidth, height)))
                    result = UiConfirmResult.Confirmed;
            }

            if (ConfirmKeysArmed(id))
            {
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) result = UiConfirmResult.Cancelled;
                if (confirmEnabled && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
                    result = UiConfirmResult.Confirmed;
            }

            if (close || result == UiConfirmResult.Cancelled || (result == UiConfirmResult.Confirmed && closeOnConfirm))
                ImGui.CloseCurrentPopup();
        }
        finally
        {
            ImGui.EndPopup();
        }

        return result;
    }

    private bool ConfirmKeysArmed(string id) =>
        !string.Equals(_confirmArmedId, id, StringComparison.Ordinal)
        || ImGui.GetFrameCount() >= _confirmArmFrame;

    public void GridCell(
        Vector2 min,
        Vector2 max,
        bool hovered,
        bool marked,
        IDalamudTextureWrap? image = null,
        float inset = 0f,
        Action<IDalamudTextureWrap?, Vector2, Vector2>? onImage = null)
    {
        var draw = ImGui.GetWindowDrawList();

        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            draw.AddRectFilled(min, max, ImGui.GetColorU32(AccentSelected), Radius(0.4f));
        }

        if (hovered || marked)
            draw.AddRect(min, max, ImGui.GetColorU32(hovered ? AccentHover : Accent), Radius(0.4f), ImDrawFlags.None, 1f);

        if (image == null) return;

        var imageMin = min + new Vector2(inset, inset);
        var imageMax = max - new Vector2(inset, inset);
        var box = imageMax - imageMin;
        var source = image.Size;

        if (source.X > 0f && source.Y > 0f && box.X > 0f && box.Y > 0f)
        {
            var scale = MathF.Min(box.X / source.X, box.Y / source.Y);
            var fitted = source * scale;
            imageMin += (box - fitted) * 0.5f;
            imageMax = imageMin + fitted;
        }

        onImage?.Invoke(image, imageMin, imageMax);
        draw.AddImage(image.Handle, imageMin, imageMax);
    }

    public void Surface(Vector2 min, Vector2 max, Vector4 fill, Vector4? border = null, float? rounding = null)
    {
        var draw = ImGui.GetWindowDrawList();
        var radius = rounding ?? Radius();

        draw.AddRectFilled(min, max, ImGui.GetColorU32(fill), radius);

        if (border.HasValue)
            draw.AddRect(min, max, ImGui.GetColorU32(border.Value), radius);
    }

    public void SurfaceOutline(Vector2 min, Vector2 max, Vector4 color, float? rounding = null, float thickness = 1f) =>
        ImGui.GetWindowDrawList().AddRect(
            min,
            max,
            ImGui.GetColorU32(color),
            rounding ?? Radius(),
            ImDrawFlags.None,
            thickness);

    public void AccentCard(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector4 fill, Vector4 barColor, float barWidth)
    {
        draw.AddRectFilled(min, max, ImGui.GetColorU32(fill), Radius(0.5f));

        draw.AddRectFilled(
            min,
            new Vector2(min.X + barWidth, max.Y),
            ImGui.GetColorU32(barColor),
            Radius(0.5f),
            ImDrawFlags.RoundCornersLeft);
    }

    public void OverlayIconButton(Vector2 min, float size, Dalamud.Interface.FontAwesomeIcon icon, bool hovered, float alpha = 0.55f)
    {
        var box = new Vector2(size, size);

        ImGui.GetWindowDrawList().AddRectFilled(
            min,
            min + box,
            ImGui.GetColorU32(hovered ? ColorDanger : new Vector4(0f, 0f, 0f, alpha)),
            Radius(0.3f));

        IconGlyph(min, box, icon, Vector4.One);
    }

    public void HighlightRow(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector4 fill, Vector4? accent = null)
    {
        draw.AddRectFilled(min, max, ImGui.GetColorU32(fill));

        if (!accent.HasValue) return;

        draw.AddRectFilled(
            min,
            new Vector2(min.X + RuleThickness() * 2f, max.Y),
            ImGui.GetColorU32(accent.Value));
    }

    public void SpotlightRow(ImDrawListPtr draw, Vector2 min, Vector2 max, float strength)
    {
        var pulse = 0.35f + 0.65f * PulseAmount(SpotlightPulseMs);
        var fill = AccentSoft;
        fill.W *= strength * pulse;
        var border = AccentBorder;
        border.W *= strength;

        draw.AddRectFilled(min, max, ImGui.GetColorU32(fill), Radius());
        draw.AddRect(min, max, ImGui.GetColorU32(border), Radius(), ImDrawFlags.None, RuleThickness() * 2f);
    }

    public void HoverRow(ImDrawListPtr draw, Vector2 min, Vector2 max) =>
        draw.AddRectFilled(min, max, ImGui.GetColorU32(Hover), Radius(0.4f));

    public void Avatar(
        Vector2 min,
        Vector2 max,
        IDalamudTextureWrap? image,
        float rounding,
        Vector4 fallback,
        string initials = "",
        Action<IDalamudTextureWrap?, Vector2, Vector2>? onImage = null)
    {
        var draw = ImGui.GetWindowDrawList();

        if (image != null)
        {
            onImage?.Invoke(image, min, max);
            draw.AddImageRounded(image.Handle, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFF, rounding);
            return;
        }

        draw.AddRectFilled(min, max, ImGui.GetColorU32(fallback), rounding);

        if (initials.Length == 0) return;

        var textSize = ImGui.CalcTextSize(initials);
        draw.AddText(min + (max - min - textSize) * 0.5f, 0xFFFFFFFF, initials);
    }

    public void Thumbnail(Vector2 min, Vector2 max, IDalamudTextureWrap? image)
    {
        var draw = ImGui.GetWindowDrawList();
        var rounding = Radius(0.5f);

        draw.AddRectFilled(min, max, ImGui.GetColorU32(FrameBg), rounding);

        if (image != null)
        {
            var aspect = image.Width / (float)Math.Max(1, image.Height);
            var uv0 = Vector2.Zero;
            var uv1 = Vector2.One;

            if (aspect > 1f)
            {
                var inset = (1f - 1f / aspect) * 0.5f;
                uv0.X = inset;
                uv1.X = 1f - inset;
            }
            else
            {
                var inset = (1f - aspect) * 0.5f;
                uv0.Y = inset;
                uv1.Y = 1f - inset;
            }

            draw.AddImageRounded(image.Handle, min, max, uv0, uv1, 0xFFFFFFFF, rounding);
        }

        draw.AddRect(min, max, ImGui.GetColorU32(Border), rounding);
    }

    public Vector2 BadgedThumbnail(Vector2 min, float size, IDalamudTextureWrap? image, IDalamudTextureWrap? badge)
    {
        var max = min + new Vector2(size, size);
        var badgeRadius = size * 0.18f;
        var badgeCenter = max - new Vector2(badgeRadius * 0.7f, badgeRadius * 0.7f);
        var badgeMin = badgeCenter - new Vector2(badgeRadius, badgeRadius);

        Thumbnail(min, max, image);
        if (image == null) IconGlyph(min, max - min, FontAwesomeIcon.Image, FaintText);

        if (badge != null)
        {
            ImGui.GetWindowDrawList().AddCircleFilled(badgeCenter, badgeRadius + Scaled(3f), ImGui.GetColorU32(RowBg));
            Avatar(badgeMin, badgeCenter + new Vector2(badgeRadius, badgeRadius), badge, badgeRadius, FrameBg);
        }

        return badgeMin;
    }

    public bool SpoilerCover(string id, Vector2 min, Vector2 max)
    {
        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton(id, Vector2.Max(max - min, Vector2.One));
        var hovered = ImGui.IsItemHovered();

        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, ImGui.GetColorU32(hovered ? UiTheme.SpoilerFillHover : UiTheme.SpoilerFill), Radius(0.6f));

        const string label = "SPOILER";
        var size = ImGui.CalcTextSize(label);
        draw.AddText(min + (max - min - size) * 0.5f, ImGui.GetColorU32(MutedText), label);

        return clicked;
    }

    public void InputBadge(Vector2 inputMin, Vector2 inputMax, string text, Vector4 color)
    {
        var draw = ImGui.GetWindowDrawList();
        var size = ImGui.CalcTextSize(text);
        var pad = new Vector2(PadX(0.4f), PadY(0.15f));
        var max = new Vector2(inputMax.X - PadX(0.4f), inputMin.Y + (inputMax.Y - inputMin.Y + size.Y) * 0.5f + pad.Y);
        var min = max - size - pad * 2f;

        draw.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(color.X, color.Y, color.Z, 0.22f)), Radius(0.4f));
        draw.AddText(min + pad, ImGui.GetColorU32(color), text);
    }

    public void Meter(Vector2 min, Vector2 max, float fraction, Vector4 color)
    {
        var draw = ImGui.GetWindowDrawList();
        var rounding = (max.Y - min.Y) * 0.5f;

        draw.AddRectFilled(min, max, ImGui.GetColorU32(FrameBg), rounding);

        if (fraction <= 0f) return;

        var fill = new Vector2(min.X + (max.X - min.X) * Math.Clamp(fraction, 0f, 1f), max.Y);
        draw.AddRectFilled(min, fill, ImGui.GetColorU32(color), rounding);
    }

    public void DirectionArrow(ImDrawListPtr draw, Vector2 center, float size, float angle, uint color)
    {
        var screenAngle = angle - MathF.PI / 2f;
        var dir = new Vector2(MathF.Cos(screenAngle), MathF.Sin(screenAngle));
        var tip = center + dir * size;
        var baseCenter = center - dir * size * 0.4f;
        var perp = new Vector2(-dir.Y, dir.X);

        draw.AddTriangleFilled(tip, baseCenter + perp * size * 0.5f, baseCenter - perp * size * 0.5f, color);
    }

    public bool FoldRow(
        string id,
        string label,
        string note,
        bool open,
        float width,
        IReadOnlyList<(string Text, Vector4 Color)> trailing)
    {
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, Scaled(FoldRowHeight));
        var max = min + size;

        var clicked = ImGui.InvisibleButton(id, size);
        Surface(min, max, ImGui.IsItemHovered() ? RowHover : RowBg);
        HoverHandIfItem();

        var iconWidth = Scaled(16f);
        var left = min.X + PadX(0.5f);
        var right = max.X - PadX(0.8f);
        var textY = min.Y + (size.Y - ImGui.GetTextLineHeight()) * 0.5f;

        IconGlyph(new Vector2(left, min.Y), new Vector2(iconWidth, size.Y),
            open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, FaintText);
        left += iconWidth + Gap(0.6f);

        for (var i = trailing.Count - 1; i >= 0; i--)
        {
            right -= ImGui.CalcTextSize(trailing[i].Text).X;
            draw.AddText(new Vector2(right, textY), ImGui.GetColorU32(trailing[i].Color), trailing[i].Text);
            right -= Gap(1.2f);
        }

        var fitted = Fit(label, right - left);
        draw.AddText(new Vector2(left, textY), ImGui.GetColorU32(Text), fitted);
        left += ImGui.CalcTextSize(fitted).X + Gap();

        if (note.Length > 0 && right > left)
            draw.AddText(new Vector2(left, textY), ImGui.GetColorU32(MutedText), Fit(note, right - left));

        return clicked;
    }

    public void Tag(Vector2 min, Vector2 size, string text, Vector4 color)
    {
        Surface(min, min + size, new Vector4(color.X, color.Y, color.Z, 0.16f), rounding: Radius(0.7f));

        ApplyFontScale(0.88f);
        ImGui.GetWindowDrawList().AddText(min + (size - ImGui.CalcTextSize(text)) * 0.5f, ImGui.GetColorU32(color), text);
        ApplyFontScale();
    }

    public void RowSurface(Vector2 min, Vector2 max, bool selected)
    {
        if (selected) Surface(min, max, AccentSoft, AccentBorder);
        else Surface(min, max, RowBg);
    }

    public void AccentBar(Vector2 min, Vector2 max, Vector4 color) =>
        ImGui.GetWindowDrawList().AddRectFilled(min, max, ImGui.GetColorU32(color), Scaled(1.5f));

    public void AccentSwatch(Vector2 pos, float size, Vector4 color, bool selected, bool hovered)
    {
        Surface(pos, pos + new Vector2(size, size), color, rounding: Radius(0.9f));

        if (!selected && !hovered) return;

        var ring = Scaled(3f);

        SurfaceOutline(
            pos - new Vector2(ring, ring),
            pos + new Vector2(size + ring, size + ring),
            selected ? Text : MutedText,
            Radius(1.1f),
            Scaled(2f));
    }
}
