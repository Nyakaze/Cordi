using System;
using System.Numerics;
using System.Text;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private const string FormatToolbarId = "##chatbox-format-toolbar";

    private static readonly (FontAwesomeIcon Icon, string Marker, string Tooltip)[] FormatActions =
    {
        (FontAwesomeIcon.Bold, "**", "Bold (Ctrl+B)"),
        (FontAwesomeIcon.Italic, "*", "Italic (Ctrl+I)"),
        (FontAwesomeIcon.Underline, "__", "Underline (Ctrl+U)"),
        (FontAwesomeIcon.Strikethrough, "~~", "Strikethrough"),
        (FontAwesomeIcon.Code, "`", "Code"),
        (FontAwesomeIcon.EyeSlash, "||", "Spoiler"),
    };

    private string _formatInput = string.Empty;
    private TextStyle[] _formatStyles = Array.Empty<TextStyle>();
    private int _caretChar;
    private int _selectionStart = -1;
    private int _selectionEnd = -1;
    private int _toolbarStart = -1;
    private int _toolbarEnd = -1;
    private bool _toolbarHovered;
    private string? _pendingFormat;
    private int _pendingFormatStart;
    private int _pendingFormatEnd;
    private Vector2 _toolbarSize;

    private bool FormattingInput => Config.RenderMarkdown && _input.Length > 0 && ChatboxMarkdown.MayContainSyntax(_input);

    private unsafe bool HandleFormatting(ImGuiInputTextCallbackDataPtr data)
    {
        if (_pendingFormat != null)
        {
            var marker = _pendingFormat;
            _pendingFormat = null;
            _clearSelection = false;

            var text = Encoding.UTF8.GetString(data.BufTextSpan);
            var start = Math.Clamp(_pendingFormatStart, 0, text.Length);
            var end = Math.Clamp(_pendingFormatEnd, start, text.Length);

            data.SelectionStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, start));
            data.SelectionEnd = Encoding.UTF8.GetByteCount(text.AsSpan(0, end));
            ApplyFormat(data, marker);
            return true;
        }

        var io = ImGui.GetIO();
        if (io.KeyCtrl && !io.KeyShift && !io.KeyAlt)
        {
            var shortcut = ImGui.IsKeyPressed(ImGuiKey.B, false) ? "**"
                : ImGui.IsKeyPressed(ImGuiKey.I, false) ? "*"
                : ImGui.IsKeyPressed(ImGuiKey.U, false) ? "__"
                : null;

            if (shortcut != null)
            {
                ApplyFormat(data, shortcut);
                return true;
            }
        }

        return false;
    }

    private unsafe void TrackSelection(ImGuiInputTextCallbackDataPtr data)
    {
        var buffer = data.BufTextSpan;
        var cursor = Math.Clamp(data.CursorPos, 0, buffer.Length);
        _caretChar = Encoding.UTF8.GetCharCount(buffer[..cursor]);

        var a = Math.Clamp(Math.Min(data.SelectionStart, data.SelectionEnd), 0, buffer.Length);
        var b = Math.Clamp(Math.Max(data.SelectionStart, data.SelectionEnd), 0, buffer.Length);

        if (a == b)
        {
            _selectionStart = _selectionEnd = -1;
            return;
        }

        _selectionStart = Encoding.UTF8.GetCharCount(buffer[..a]);
        _selectionEnd = Encoding.UTF8.GetCharCount(buffer[..b]);
    }

    private static unsafe void ApplyFormat(ImGuiInputTextCallbackDataPtr data, string marker)
    {
        var buffer = data.BufTextSpan;
        var length = marker.Length;
        var bytes = Encoding.ASCII.GetBytes(marker);
        var a = Math.Clamp(Math.Min(data.SelectionStart, data.SelectionEnd), 0, buffer.Length);
        var b = Math.Clamp(Math.Max(data.SelectionStart, data.SelectionEnd), 0, buffer.Length);

        if (a == b)
        {
            data.InsertChars(a, marker + marker);
            data.CursorPos = a + length;
            data.ClearSelection();
            return;
        }

        var wrapped = a >= length
                      && b + length <= buffer.Length
                      && buffer.Slice(a - length, length).SequenceEqual(bytes)
                      && buffer.Slice(b, length).SequenceEqual(bytes);

        if (wrapped)
        {
            data.DeleteChars(b, length);
            data.DeleteChars(a - length, length);
            data.SelectionStart = a - length;
            data.SelectionEnd = b - length;
            data.CursorPos = b - length;
            return;
        }

        data.InsertChars(b, marker);
        data.InsertChars(a, marker);
        data.SelectionStart = a + length;
        data.SelectionEnd = b + length;
        data.CursorPos = b + length;
    }

    private float InputScrollX()
    {
        var state = ImGuiP.GetInputTextState(ImGui.GetID("##chatbox-input"));
        return state.IsNull ? 0f : state.ScrollX;
    }

    private void DrawInputFormatting(Vector2 inputMin, Vector2 inputMax, bool active, Vector4 textColor)
    {
        if (!string.Equals(_formatInput, _input, StringComparison.Ordinal))
        {
            _formatInput = _input;
            _formatStyles = ChatboxMarkdown.Analyze(_input);
        }

        var padding = ImGui.GetStyle().FramePadding;
        var origin = new Vector2(inputMin.X + padding.X - InputScrollX(), inputMin.Y + padding.Y);
        var draw = ImGui.GetWindowDrawList();
        var styles = _formatStyles;

        draw.PushClipRect(inputMin + new Vector2(padding.X * 0.5f, 0f), inputMax - new Vector2(padding.X * 0.5f, 0f), true);

        var x = origin.X;
        var start = 0;

        while (start < _input.Length)
        {
            var style = styles[start];
            var end = start + 1;
            while (end < _input.Length && styles[end] == style) end++;

            var run = _input.AsSpan(start, end - start);
            var size = ImGui.CalcTextSize(run);
            var position = new Vector2(x, origin.Y);

            var color = (style & TextStyle.Marker) != 0 ? _theme.MarkdownMarker
                : (style & TextStyle.LinkText) != 0 ? Config.LinkColor
                : (style & TextStyle.Subtext) != 0 ? _theme.MutedText
                : textColor;

            var drawn = (style & TextStyle.Marker) != 0 ? TextStyle.None : style;
            _theme.StyledText(draw, position, size, ImGui.GetColorU32(color), run, drawn);

            x += size.X;
            start = end;
        }

        if (active && CaretVisible())
        {
            var caret = Math.Clamp(_caretChar, 0, _input.Length);
            var caretX = origin.X + (caret == 0 ? 0f : ImGui.CalcTextSize(_input.AsSpan(0, caret)).X);
            var fontSize = ImGui.GetFontSize();

            draw.AddLine(
                new Vector2(caretX, origin.Y + 0.5f),
                new Vector2(caretX, origin.Y + fontSize - 1.5f),
                ImGui.GetColorU32(textColor));
        }

        draw.PopClipRect();
    }

    private bool CaretVisible()
    {
        if (!ImGui.GetIO().ConfigInputTextCursorBlink) return true;

        var state = ImGuiP.GetInputTextState(ImGui.GetID("##chatbox-input"));
        if (state.IsNull) return true;

        var anim = state.CursorAnim;
        return anim <= 0f || anim % 1.2f <= 0.8f;
    }

    private void DrawFormatToolbar(Vector2 inputMin, Vector2 inputMax, bool active)
    {
        if (!Config.ShowFormatToolbar) return;

        if (active && _selectionStart >= 0)
        {
            _toolbarStart = _selectionStart;
            _toolbarEnd = _selectionEnd;
        }
        else if (!_toolbarHovered)
        {
            _toolbarStart = _toolbarEnd = -1;
        }

        if (_toolbarStart < 0 || _toolbarEnd > _input.Length) return;

        var padding = ImGui.GetStyle().FramePadding;
        var left = inputMin.X + padding.X - InputScrollX();
        var startX = left + ImGui.CalcTextSize(_input.AsSpan(0, _toolbarStart)).X;
        var endX = left + ImGui.CalcTextSize(_input.AsSpan(0, _toolbarEnd)).X;
        var gap = _theme.Gap(0.3f);
        var size = _toolbarSize.X > 0f
            ? _toolbarSize
            : new Vector2(
                FormatActions.Length * (ImGui.GetFrameHeight() + _theme.Gap(0.2f)) + _theme.PadX(0.7f),
                ImGui.GetFrameHeight() + _theme.PadY(0.7f));

        var viewport = ImGui.GetWindowViewport();
        var areaMin = viewport.WorkPos;
        var areaMax = viewport.WorkPos + viewport.WorkSize;

        var mid = Math.Clamp((startX + endX) * 0.5f, inputMin.X, inputMax.X);
        var x = Math.Clamp(mid - size.X * 0.5f, areaMin.X, MathF.Max(areaMin.X, areaMax.X - size.X));
        var y = inputMin.Y - gap - size.Y;
        if (y < areaMin.Y) y = inputMax.Y + gap;
        y = Math.Clamp(y, areaMin.Y, MathF.Max(areaMin.Y, areaMax.Y - size.Y));

        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(new Vector2(x, y), ImGuiCond.Always);

        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.AlwaysAutoResize
            | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoNav
            | ImGuiWindowFlags.NoMove;

        using var color = ImRaii.PushColor(ImGuiCol.WindowBg, _theme.CardBg).Push(ImGuiCol.Border, _theme.Border);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(_theme.PadX(0.35f), _theme.PadY(0.35f)))
            .Push(ImGuiStyleVar.WindowRounding, _theme.Radius(0.8f))
            .Push(ImGuiStyleVar.WindowBorderSize, 1f);

        string? chosen = null;

        if (ImGui.Begin(FormatToolbarId, flags))
        {
            ImGuiP.BringWindowToDisplayFront(ImGuiP.GetCurrentWindow());

            for (var i = 0; i < FormatActions.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, _theme.Gap(0.2f));

                var action = FormatActions[i];
                if (_theme.IconButton($"##format-{i}", action.Icon, action.Tooltip)) chosen = action.Marker;
            }

            _toolbarHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            _toolbarSize = ImGui.GetWindowSize();
        }
        else
        {
            _toolbarHovered = false;
        }

        ImGui.End();

        if (chosen == null) return;

        _pendingFormat = chosen;
        _pendingFormatStart = _toolbarStart;
        _pendingFormatEnd = _toolbarEnd;
        _toolbarStart = _toolbarEnd = -1;
        _toolbarHovered = false;
        _focusInput = true;
        _silentFocus = true;
    }
}
