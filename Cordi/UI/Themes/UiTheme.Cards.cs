using System;
using System.Numerics;
using Cordi.Extensions;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Themes;
using Cordi.Configuration;
using Dalamud.Interface.Components;

public sealed partial class UiTheme
{
    public void DrawPluginCardAuto(
        string id,
        string title,
        Action<float> drawContent,
        ref bool enabled,
        bool showCheckbox = false,
        string? mutedText = null,
        Action? drawHeaderRight = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float padX = PadX(0.9f);
        float padY = PadY(0.9f);
        float radius = Radius(1.0f);

        var draw = ImGui.GetWindowDrawList();
        var startPos = ImGui.GetCursorScreenPos();
        var availW = ImGui.GetContentRegionAvail().X;

        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);

        using (var group = ImRaii.Group())
        {
            ImGui.Dummy(new Vector2(0, padY));

            float contentStartX = padX;

            if (showCheckbox)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + padX);
                bool chk = enabled;
                if (ImGui.Checkbox($"##chk_{id}", ref chk))
                {
                    enabled = chk;
                }

                ImGui.SameLine();
                contentStartX = 0;
                HoverHandIfItem();
            }
            else
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + padX);
            }

            using (ImRaii.PushColor(ImGuiCol.Text, Text))
            {
                ImGui.TextUnformatted(title);
            }

            if (!string.IsNullOrEmpty(mutedText))
            {
                ImGui.SameLine();
                ImGui.TextColored(MutedText, mutedText);
            }

            if (drawHeaderRight != null)
            {
                ImGui.SameLine();
                float reservedWidth = 10f * scale;
                float headerRightCursorX = (startPos.X + availW - padX) - reservedWidth;
                if (headerRightCursorX < ImGui.GetCursorPosX()) headerRightCursorX = ImGui.GetCursorPosX() + 10f;
                ImGui.SetCursorScreenPos(new Vector2(headerRightCursorX, ImGui.GetCursorScreenPos().Y));

                drawHeaderRight();
                ImGui.NewLine();
            }

            SpacerY(0.5f);

            using (ImRaii.PushIndent(padX))
            {
                float innerWidth = availW - (padX * 2);
                using (ImRaii.ItemWidth(innerWidth))
                {
                    drawContent(innerWidth);
                }
            }

            ImGui.Dummy(new Vector2(0, padY));
        }

        var itemMin = ImGui.GetItemRectMin();
        var itemMax = ImGui.GetItemRectMax();


        float totalH = itemMax.Y - startPos.Y;

        var endPos = new Vector2(startPos.X + availW, itemMax.Y);

        draw.ChannelsSetCurrent(0);


        draw.AddRectFilled(startPos, endPos, ImGui.GetColorU32(CardBg), radius);
        draw.AddRect(startPos, endPos, ImGui.GetColorU32(WindowBorder), radius);


        draw.ChannelsMerge();


        ImGui.SetCursorScreenPos(new Vector2(startPos.X, endPos.Y));
    }


    public void MutedLabel(string text)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, MutedText))
        {
            ImGui.TextUnformatted(text);
        }
    }

    public string Fit(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (maxWidth <= 0f) return string.Empty;
        if (ImGui.CalcTextSize(text).X <= maxWidth) return text;

        const string ellipsis = "...";
        float ellipsisWidth = ImGui.CalcTextSize(ellipsis).X;
        if (ellipsisWidth >= maxWidth) return string.Empty;

        float budget = maxWidth - ellipsisWidth;
        int low = 0;
        int high = text.Length;

        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid]).X <= budget) low = mid;
            else high = mid - 1;
        }

        return low == 0 ? ellipsis : text[..low].TrimEnd() + ellipsis;
    }

    public void FittedText(string text, float maxWidth) => ImGui.TextUnformatted(Fit(text, maxWidth));

    public Vector2 MeasureWrapped(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0f)
            return Vector2.Zero;

        return ImGui.CalcTextSize(text, false, maxWidth);
    }

    public void WrappedText(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text))
            return;

        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + MathF.Max(maxWidth, 1f));
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    public void WrappedText(string text, float maxWidth, Vector4 color)
    {
        using (ImRaii.PushColor(ImGuiCol.Text, color))
            WrappedText(text, maxWidth);
    }
    public void SpacerY(float mul = 1f) => ImGui.Dummy(new Vector2(0, Gap(mul)));
    public void SameLineGap(float mul = 1f) => ImGui.SameLine(0f, Gap(mul));

    static Vector4 Lerp(in Vector4 a, in Vector4 b, float t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);
    public void HoverHandIfItem() { if (ImGui.IsItemHovered()) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand); }

    public void Tooltip(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var padding = ImGui.GetStyle().WindowPadding;
        var size = ImGui.CalcTextSize(text) + padding * 2f;
        var mouse = ImGui.GetMousePos();
        var viewport = ImGui.GetMainViewport();
        var workMin = viewport.WorkPos;
        var workMax = viewport.WorkPos + viewport.WorkSize;

        float x = Math.Clamp(mouse.X, workMin.X, MathF.Max(workMin.X, workMax.X - size.X));
        float y = mouse.Y + Scaled(TooltipCursorOffset);

        if (y + size.Y > workMax.Y)
            y = MathF.Max(workMin.Y, mouse.Y - size.Y - Scaled(TooltipCursorOffset * 0.5f));

        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);

        using (ImRaii.Tooltip())
        {
            ImGui.TextUnformatted(text);
        }
    }
}
