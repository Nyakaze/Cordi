using System;
using System.Numerics;
using Cordi.Services.Chatbox;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace Cordi.UI.Themes;

public sealed partial class UiTheme
{
    public const float ItalicShear = 0.2f;
    public const float QuoteBarWidth = 4f;
    public const float QuoteBarGap = 8f;
    public const float CodePadding = 3f;

    public Vector4 CodeBackground => new(FrameBg.X * 0.8f, FrameBg.Y * 0.8f, FrameBg.Z * 0.8f, MathF.Max(FrameBg.W, 0.85f));
    public Vector4 QuoteBar => new(MutedText.X, MutedText.Y, MutedText.Z, 0.45f);
    public Vector4 MarkdownMarker => new(MutedText.X, MutedText.Y, MutedText.Z, 0.55f);
    public Vector4 SpoilerBackdrop => new(Text.X, Text.Y, Text.Z, 0.1f);

    public static bool IsBold(TextStyle style) => (style & (TextStyle.Bold | ChatboxMarkdown.Headers)) != 0;

    public void CodeBox(ImDrawListPtr draw, Vector2 min, Vector2 max)
    {
        var pad = new Vector2(CodePadding * ImGuiHelpers.GlobalScale, 0f);
        draw.AddRectFilled(min - pad, max + pad, ImGui.GetColorU32(CodeBackground), Radius(0.4f));
    }

    public unsafe void StyledText(ImDrawListPtr draw, Vector2 position, Vector2 size, uint color, ReadOnlySpan<char> text, TextStyle style)
    {
        if ((style & TextStyle.Spoiler) != 0)
        {
            var pad = new Vector2(CodePadding * ImGuiHelpers.GlobalScale, 0f);
            draw.AddRectFilled(position - pad, position + size + pad, ImGui.GetColorU32(SpoilerBackdrop), Radius(0.3f));
        }

        if ((style & TextStyle.Code) != 0) CodeBox(draw, position, position + size);

        var first = draw.VtxBuffer.Size;

        draw.AddText(position, color, text);

        if (IsBold(style))
            draw.AddText(position + new Vector2(MathF.Max(1f, ImGui.GetFontSize() / 18f), 0f), color, text);

        if ((style & TextStyle.Italic) != 0)
        {
            var baseline = position.Y + size.Y * 0.8f;
            var vertices = draw.VtxBuffer;

            for (var i = first; i < vertices.Size; i++)
                vertices.Data[i].Pos.X += (baseline - vertices.Data[i].Pos.Y) * ItalicShear;
        }

        if ((style & TextStyle.Underline) != 0)
            draw.AddLine(new Vector2(position.X, position.Y + size.Y - 1f), new Vector2(position.X + size.X, position.Y + size.Y - 1f), color);

        if ((style & TextStyle.Strike) != 0)
        {
            var y = position.Y + size.Y * 0.55f;
            draw.AddLine(new Vector2(position.X, y), new Vector2(position.X + size.X, y), color);
        }
    }

    public void QuoteBarAt(ImDrawListPtr draw, Vector2 min, float height)
    {
        var width = QuoteBarWidth * ImGuiHelpers.GlobalScale;
        draw.AddRectFilled(min, min + new Vector2(width, height), ImGui.GetColorU32(QuoteBar), width * 0.5f);
    }

    public void CodeBlockBox(ImDrawListPtr draw, Vector2 min, Vector2 max)
    {
        draw.AddRectFilled(min, max, ImGui.GetColorU32(CodeBackground), Radius(0.6f));
        draw.AddRect(min, max, ImGui.GetColorU32(Border), Radius(0.6f));
    }
}
