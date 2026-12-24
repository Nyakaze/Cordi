using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Numerics;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;

namespace Cordi.UI.Panels;

public sealed class ChatboxInlineFlow
{
    private const float MaxEmoteAspect = 4f;

    private readonly UiTheme _theme;

    private ImDrawListPtr _draw;
    private Vector2 _origin;
    private float _wrapWidth;
    private float _lineHeight;
    private float _lineSpacing;
    private float _indent;
    private float _x;
    private float _y;
    private float _clipTop;
    private float _clipBottom;
    private bool _active;
    private bool _placed;
    private float _lineExtra;
    private TextStyle _style;
    private bool _quote;
    private float _quoteBase;

    public bool AnyHovered { get; private set; }

    public Func<TextStyle, IDisposable?>? StyleFont { get; set; }

    public ChatboxInlineFlow(UiTheme theme)
    {
        _theme = theme;
    }

    public void Begin(float wrapWidth, float lineHeight, float lineSpacing)
    {
        _draw = ImGui.GetWindowDrawList();
        _origin = ImGui.GetCursorScreenPos();
        _wrapWidth = MathF.Max(wrapWidth, 32f);
        _lineHeight = MathF.Max(lineHeight, ImGui.GetTextLineHeight());
        _lineSpacing = lineSpacing;
        _indent = 0f;
        _x = 0f;
        _y = 0f;
        _active = true;
        _placed = false;
        _lineExtra = 0f;
        _style = TextStyle.None;
        _quote = false;
        _quoteBase = 0f;
        AnyHovered = false;

        var top = ImGui.GetWindowPos().Y;
        _clipTop = top;
        _clipBottom = top + ImGui.GetWindowSize().Y;
    }

    public void Indent(float offset)
    {
        if (!_active) return;

        _indent = Math.Clamp(offset, 0f, _wrapWidth * 0.5f);
        if (_x < _indent) _x = _indent;
    }

    public void NewLine()
    {
        if (!_active) return;
        _x = _indent;
        _y += _lineHeight + _lineSpacing + _lineExtra;
        _lineExtra = 0f;

        if (_quote) DrawQuoteBar();
    }

    public void Quote(bool on)
    {
        if (!_active || on == _quote) return;

        _quote = on;

        if (!on)
        {
            _indent = _quoteBase;
            return;
        }

        _quoteBase = _indent;
        _indent += (UiTheme.QuoteBarWidth + UiTheme.QuoteBarGap) * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale;
        if (_x < _indent) _x = _indent;

        DrawQuoteBar();
    }

    private void DrawQuoteBar()
    {
        var top = _origin.Y + _y;
        if (top > _clipBottom || top + _lineHeight < _clipTop) return;

        _theme.QuoteBarAt(_draw, new Vector2(_origin.X + _quoteBase, top), _lineHeight + _lineSpacing);
    }

    public void CodeBlock(string code, Vector4 color)
    {
        if (!_active) return;

        using var font = StyleFont?.Invoke(TextStyle.CodeBlock);

        if (_x > _indent) NewLine();

        var lines = code.TrimEnd('\n').Split('\n');
        var lineHeight = ImGui.GetTextLineHeight();
        var pad = _theme.PadX(0.5f);
        var height = lines.Length * lineHeight + pad * 2f;

        var min = new Vector2(_origin.X + _x, _origin.Y + _y);
        var max = new Vector2(_origin.X + _wrapWidth, min.Y + height);

        if (max.Y >= _clipTop && min.Y <= _clipBottom)
        {
            _theme.CodeBlockBox(_draw, min, max);
            _draw.PushClipRect(min, max, true);

            var col = ImGui.GetColorU32(color);
            for (var i = 0; i < lines.Length; i++)
                _draw.AddText(min + new Vector2(pad, pad + i * lineHeight), col, lines[i]);

            _draw.PopClipRect();
        }

        _placed = true;
        _lineExtra = MathF.Max(_lineExtra, height - _lineHeight);
        _x = _wrapWidth + 1f;
    }

    public float End()
    {
        if (!_active) return 0f;
        _active = false;

        if (!_placed) return 0f;

        var height = _y + _lineHeight + _lineExtra;

        ImGui.SetCursorScreenPos(_origin);
        ImGui.Dummy(new Vector2(_wrapWidth, height));
        return height;
    }

    private void EnsureRoom(float width)
    {
        if (_x > _indent && _x + width > _wrapWidth)
            NewLine();
    }

    private Vector2 Place(float width, float height)
    {
        var extra = height - _lineHeight;
        if (extra > 0f && (_style & ChatboxMarkdown.Headers) != 0) _lineExtra = MathF.Max(_lineExtra, extra);

        var top = _lineExtra > 0f && height > _lineHeight ? _y : _y + (_lineHeight - height) * 0.5f;
        var position = new Vector2(_origin.X + _x, _origin.Y + top);
        _x += width;
        _placed = true;
        return position;
    }

    private void Emit(ReadOnlySpan<char> text, Vector4 color, Vector2 size)
    {
        var position = Place(size.X, size.Y);
        if (position.Y + size.Y < _clipTop || position.Y > _clipBottom) return;

        if (_style == TextStyle.None) _draw.AddText(position, ImGui.GetColorU32(color), text);
        else _theme.StyledText(_draw, position, size, ImGui.GetColorU32(color), text, _style);
    }

    public void Text(string text, Vector4 color, bool alignEnd = false, TextStyle style = TextStyle.None)
    {
        if (!_active || string.IsNullOrEmpty(text)) return;

        using var font = style == TextStyle.None ? null : StyleFont?.Invoke(style);
        _style = style;

        try
        {
            DrawText(text, color, alignEnd);
        }
        finally
        {
            _style = TextStyle.None;
        }
    }

    private void DrawText(string text, Vector4 color, bool alignEnd)
    {

        if (ChatboxRtlText.HasRtl(text))
        {
            RtlText(text, color, alignEnd);
            return;
        }

        var span = text.AsSpan();
        if (_x <= _indent) span = span.TrimStart();
        if (span.IsEmpty) return;

        var size = ImGui.CalcTextSize(span);
        if (_x + size.X <= _wrapWidth)
        {
            Emit(span, color, size);
            return;
        }

        var start = 0;
        while (start < span.Length)
        {
            var end = TokenEnd(span, start);
            DrawToken(span[start..end], color);
            start = end;
        }
    }

    private sealed class RtlLayout
    {
        public required string Shaped { get; init; }
        public required bool Rtl { get; init; }
        public (float StartX, float Indent, float Wrap, float FontSize, bool AlignEnd) Key { get; set; }
        public bool Built { get; set; }
        public List<RtlLine> Lines { get; } = new();
    }

    private readonly record struct RtlLine(string Visual, Vector2 Size, bool BreakBefore, bool AlignRight);

    private static readonly ConditionalWeakTable<string, RtlLayout> RtlLayouts = new();

    private void RtlText(string text, Vector4 color, bool alignEnd)
    {
        var layout = RtlLayouts.GetValue(text, value => new RtlLayout
        {
            Shaped = ChatboxRtlText.Shape(value),
            Rtl = ChatboxRtlText.IsRtlParagraph(value),
        });

        var key = (_x, _indent, _wrapWidth, ImGui.GetFontSize(), alignEnd);
        if (!layout.Built || layout.Key != key)
        {
            BuildRtlLayout(layout, alignEnd);
            layout.Key = key;
            layout.Built = true;
        }

        foreach (var line in layout.Lines)
        {
            if (line.BreakBefore) NewLine();
            if (line.AlignRight) _x = MathF.Max(_x, _wrapWidth - line.Size.X);

            Emit(line.Visual, color, line.Size);
        }
    }

    private void BuildRtlLayout(RtlLayout layout, bool alignEnd)
    {
        layout.Lines.Clear();

        var shaped = layout.Shaped;
        var x = _x;
        var line = new StringBuilder();
        var breakBefore = false;

        void Flush(string content, bool last)
        {
            if (content.Length == 0) return;

            var visual = ChatboxRtlText.Visual(content, layout.Rtl);
            var size = ImGui.CalcTextSize(visual);
            var alignRight = layout.Rtl && x <= _indent && (!last || alignEnd);

            layout.Lines.Add(new RtlLine(visual, size, breakBefore, alignRight));
            x = alignRight ? _wrapWidth : x + size.X;
        }

        var start = 0;
        while (start < shaped.Length)
        {
            var end = TokenEnd(shaped, start);
            var token = shaped[start..end];
            start = end;

            if (line.Length == 0)
            {
                if (x <= _indent && string.IsNullOrWhiteSpace(token)) continue;

                if (x > _indent && x + ImGui.CalcTextSize(token).X > _wrapWidth)
                {
                    breakBefore = true;
                    x = _indent;
                }

                line.Append(token);
                continue;
            }

            var candidate = string.Concat(line.ToString(), token).TrimEnd();
            if (x + ImGui.CalcTextSize(candidate).X <= _wrapWidth)
            {
                line.Append(token);
                continue;
            }

            Flush(line.ToString().TrimEnd(), false);
            breakBefore = true;
            x = _indent;
            line.Clear();

            if (!string.IsNullOrWhiteSpace(token)) line.Append(token);
        }

        Flush(line.ToString(), true);
    }

    private static int TokenEnd(ReadOnlySpan<char> text, int start)
    {
        var isSpace = char.IsWhiteSpace(text[start]);
        var end = start + 1;
        while (end < text.Length && char.IsWhiteSpace(text[end]) == isSpace)
            end++;

        return end;
    }

    private void DrawToken(ReadOnlySpan<char> token, Vector4 color)
    {
        var size = ImGui.CalcTextSize(token);

        if (size.X > _wrapWidth)
        {
            DrawOversizedToken(token, color);
            return;
        }

        if (_x <= _indent && token.IsWhiteSpace()) return;

        EnsureRoom(size.X);
        Emit(token, color, size);
    }

    private void DrawOversizedToken(ReadOnlySpan<char> token, Vector4 color)
    {
        while (!token.IsEmpty)
        {
            var length = FitLength(token, _wrapWidth - _x);
            var slice = token[..length];

            Emit(slice, color, ImGui.CalcTextSize(slice));

            token = token[length..];
            if (!token.IsEmpty) NewLine();
        }
    }

    private static int FitLength(ReadOnlySpan<char> token, float available)
    {
        var low = 1;
        var high = token.Length;
        var best = 1;

        while (low <= high)
        {
            var mid = low + (high - low) / 2;
            if (ImGui.CalcTextSize(token[..mid]).X <= available)
            {
                best = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        if (best < token.Length && char.IsHighSurrogate(token[best - 1]))
            best = Math.Max(1, best - 1);

        return best;
    }

    public static Vector2 EmoteSize(Vector2 source, float height)
    {
        if (source.X <= 0f || source.Y <= 0f) return new Vector2(height, height);

        return new Vector2(height * MathF.Min(source.X / source.Y, MaxEmoteAspect), height);
    }

    public static Vector2 FitInside(Vector2 source, float side)
    {
        var longest = MathF.Max(source.X, source.Y);
        return longest <= 0f ? new Vector2(side, side) : source * (side / longest);
    }

    public bool Image(IDalamudTextureWrap texture, float height, string tooltip)
    {
        if (!_active) return false;

        var size = EmoteSize(texture.Size, height);

        EnsureRoom(size.X);
        var position = Place(size.X, size.Y);

        ImGui.SetCursorScreenPos(position);
        AnimatedTextureWrap.MarkVisible(texture, size);
        ImGui.Image(texture.Handle, size);

        if (!ImGui.IsItemHovered()) return false;

        AnyHovered = true;
        if (!string.IsNullOrEmpty(tooltip)) ImGui.SetTooltip(tooltip);
        return true;
    }

    public void Icon(IDalamudTextureWrap texture, Vector2 size, Vector2 uv0, Vector2 uv1)
    {
        if (!_active) return;

        EnsureRoom(size.X);
        var position = Place(size.X, size.Y);
        if (position.Y + size.Y < _clipTop || position.Y > _clipBottom) return;

        _draw.AddImage(texture.Handle, position, position + size, uv0, uv1);
    }

    public void Placeholder(string text, float size, Vector4 color)
    {
        if (!_active) return;

        var textSize = ImGui.CalcTextSize(text);
        var width = MathF.Min(textSize.X, size * 3f);
        EnsureRoom(width);

        var position = Place(width, textSize.Y);
        if (position.Y + textSize.Y < _clipTop || position.Y > _clipBottom) return;

        _draw.AddText(position, ImGui.GetColorU32(color), text);
    }

    private void DrawOutline(ImDrawListPtr draw, Vector2 position, ReadOnlySpan<char> token, float alpha) =>
        _theme.TextOutline(draw, position, token, alpha);

    public bool Pill(string text, Vector4 background, Vector4 foreground, float rounding) =>
        Pill(text, background, foreground, rounding, out _);

    public bool Pill(
        string text,
        Vector4 background,
        Vector4 foreground,
        float rounding,
        out bool hovered,
        bool backgroundOnHover = false)
    {
        hovered = false;
        if (!_active) return false;

        var width = _theme.ChipInlineWidth(text);

        EnsureRoom(width);
        var position = Place(width, _lineHeight);
        var bounds = _theme.ChipInlineBounds(text, position, _lineHeight);

        hovered = ImGui.IsMouseHoveringRect(bounds.Min, bounds.Max);

        if (bounds.Min.Y > _clipBottom || bounds.Max.Y < _clipTop) return false;

        _theme.ChipInline(
            _draw,
            bounds,
            text,
            foreground,
            !backgroundOnHover || hovered ? background : null,
            rounding);

        if (hovered) AnyHovered = true;
        return hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }

    public bool LinkChip(string text, IDalamudTextureWrap? icon, Vector4 color, out bool hovered)
    {
        hovered = false;
        if (!_active) return false;

        var iconSpace = _theme.LinkChipIconSpace(icon != null);
        var width = _theme.ChipInlineWidth(text) + iconSpace;

        EnsureRoom(width);
        var position = Place(width, _lineHeight);
        var textBounds = _theme.ChipInlineBounds(text, position, _lineHeight);
        var bounds = new UiRect(textBounds.Min, textBounds.Max + new Vector2(iconSpace, 0f));

        hovered = ImGui.IsMouseHoveringRect(bounds.Min, bounds.Max);

        if (bounds.Min.Y > _clipBottom || bounds.Max.Y < _clipTop) return false;

        _theme.LinkChip(_draw, bounds, text, icon, color, hovered);

        if (hovered) AnyHovered = true;
        return hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }

    public bool Link(string text, Vector4 color, bool outlined = false)
    {
        if (!_active) return false;

        var span = text.AsSpan();
        var clicked = false;
        var start = 0;

        while (start < span.Length)
        {
            var end = TokenEnd(span, start);
            if (DrawLinkToken(span[start..end], color, outlined)) clicked = true;
            start = end;
        }

        return clicked;
    }

    private bool DrawLinkToken(ReadOnlySpan<char> token, Vector4 color, bool outlined)
    {
        var size = ImGui.CalcTextSize(token);
        EnsureRoom(size.X);
        var position = Place(size.X, size.Y);

        if (position.Y + size.Y < _clipTop || position.Y > _clipBottom) return false;

        if (outlined) DrawOutline(_draw, position, token, color.W);

        ImGui.SetCursorScreenPos(position);
        ImGui.TextColored(color, token);

        _theme.TextUnderline(_draw, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), color, outlined);

        if (!ImGui.IsItemHovered()) return false;

        AnyHovered = true;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }
}
