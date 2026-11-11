using System;
using System.Collections.Generic;
using System.Text;

namespace Cordi.Services.Chatbox;

[Flags]
public enum TextStyle
{
    None = 0,
    Bold = 1 << 0,
    Italic = 1 << 1,
    Underline = 1 << 2,
    Strike = 1 << 3,
    Code = 1 << 4,
    CodeBlock = 1 << 5,
    Spoiler = 1 << 6,
    Quote = 1 << 7,
    Header1 = 1 << 8,
    Header2 = 1 << 9,
    Header3 = 1 << 10,
    Subtext = 1 << 11,
    LinkText = 1 << 12,
    Bullet = 1 << 13,
    Marker = 1 << 14,
}

public static class ChatboxMarkdown
{
    public const char Atom = '￼';

    public const TextStyle Headers = TextStyle.Header1 | TextStyle.Header2 | TextStyle.Header3;
    public const TextStyle Monospace = TextStyle.Code | TextStyle.CodeBlock;

    private const string SyntaxChars = "*_~`|>#-[\\";
    private const string FilePrefix = "SPOILER_";

    private static readonly (string Marker, TextStyle Style)[] Pairs =
    {
        ("||", TextStyle.Spoiler),
        ("~~", TextStyle.Strike),
        ("***", TextStyle.Bold | TextStyle.Italic),
        ("**", TextStyle.Bold),
        ("__", TextStyle.Underline),
        ("*", TextStyle.Italic),
        ("_", TextStyle.Italic),
    };

    public static bool MayContainSyntax(string text) => text.AsSpan().IndexOfAny(SyntaxChars) >= 0;

    public static bool IsSpoilerUrl(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;

        return System.IO.Path.GetFileName(uri.AbsolutePath).StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase);
    }

    public static TextStyle[] Analyze(string text, Func<int, bool>? isLinkAtom = null)
    {
        var styles = new TextStyle[text.Length];
        if (text.Length == 0 || !MayContainSyntax(text)) return styles;

        var locked = new bool[text.Length];

        MarkCodeBlocks(text, styles, locked);
        MarkLines(text, styles, locked);
        MarkInline(text, 0, text.Length, styles, locked, isLinkAtom);

        return styles;
    }

    private static void Mark(TextStyle[] styles, int start, int end, TextStyle style)
    {
        for (var i = start; i < end; i++) styles[i] |= style;
    }

    private static void Lock(bool[] locked, int start, int end)
    {
        for (var i = start; i < end; i++) locked[i] = true;
    }

    private static void MarkCodeBlocks(string text, TextStyle[] styles, bool[] locked)
    {
        var at = 0;

        while ((at = text.IndexOf("```", at, StringComparison.Ordinal)) >= 0)
        {
            var close = text.IndexOf("```", at + 3, StringComparison.Ordinal);
            if (close < 0) return;

            var contentStart = at + 3;
            var newline = text.IndexOf('\n', contentStart, close - contentStart);

            if (newline > contentStart && IsLanguage(text, contentStart, newline))
                contentStart = newline + 1;
            else if (newline == contentStart)
                contentStart = newline + 1;

            Mark(styles, at, contentStart, TextStyle.Marker);
            Mark(styles, contentStart, close, TextStyle.CodeBlock);
            Mark(styles, close, close + 3, TextStyle.Marker);
            Lock(locked, at, close + 3);

            at = close + 3;
        }
    }

    private static bool IsLanguage(string text, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c) && c != '+' && c != '#' && c != '-' && c != '_') return false;
        }

        return true;
    }

    private static void MarkLines(string text, TextStyle[] styles, bool[] locked)
    {
        var quoteRest = false;
        var start = 0;

        while (start <= text.Length)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;

            if (start < text.Length && !locked[start])
                MarkLine(text, start, end, styles, ref quoteRest);
            else if (quoteRest)
                Mark(styles, start, end, TextStyle.Quote);

            start = end + 1;
        }
    }

    private static void MarkLine(string text, int start, int end, TextStyle[] styles, ref bool quoteRest)
    {
        var at = start;

        if (quoteRest)
        {
            Mark(styles, start, end, TextStyle.Quote);
        }
        else if (Starts(text, at, end, ">>> "))
        {
            Mark(styles, at, at + 4, TextStyle.Marker);
            Mark(styles, at + 4, end, TextStyle.Quote);
            at += 4;
            quoteRest = true;
        }
        else if (Starts(text, at, end, "> "))
        {
            Mark(styles, at, at + 2, TextStyle.Marker);
            Mark(styles, at + 2, end, TextStyle.Quote);
            at += 2;
        }

        if (Starts(text, at, end, "### ")) MarkPrefix(styles, at, 4, end, TextStyle.Header3);
        else if (Starts(text, at, end, "## ")) MarkPrefix(styles, at, 3, end, TextStyle.Header2);
        else if (Starts(text, at, end, "# ")) MarkPrefix(styles, at, 2, end, TextStyle.Header1);
        else if (Starts(text, at, end, "-# ")) MarkPrefix(styles, at, 3, end, TextStyle.Subtext);
        else if (Starts(text, at, end, "- ") || Starts(text, at, end, "* ")) styles[at] |= TextStyle.Bullet;
    }

    private static void MarkPrefix(TextStyle[] styles, int at, int length, int end, TextStyle style)
    {
        Mark(styles, at, at + length, TextStyle.Marker);
        Mark(styles, at + length, end, style);
    }

    private static bool Starts(string text, int at, int end, string prefix) =>
        end - at > prefix.Length && string.CompareOrdinal(text, at, prefix, 0, prefix.Length) == 0;

    private static void MarkInline(
        string text, int from, int to, TextStyle[] styles, bool[] locked, Func<int, bool>? isLinkAtom)
    {
        var i = from;

        while (i < to)
        {
            if (locked[i] || (styles[i] & TextStyle.Marker) != 0)
            {
                i++;
                continue;
            }

            var c = text[i];

            if (c == '\\' && i + 1 < to && SyntaxChars.Contains(text[i + 1]))
            {
                styles[i] |= TextStyle.Marker;
                locked[i + 1] = true;
                i += 2;
                continue;
            }

            if (c == '`' && TryCode(text, i, to, styles, locked, out var codeEnd))
            {
                i = codeEnd;
                continue;
            }

            if (c == '[' && TryMaskedLink(text, i, to, styles, locked, isLinkAtom, out var linkEnd))
            {
                i = linkEnd;
                continue;
            }

            if (TryPair(text, i, to, styles, locked, isLinkAtom, out var pairEnd))
            {
                i = pairEnd;
                continue;
            }

            i++;
        }
    }

    private static bool TryCode(string text, int at, int to, TextStyle[] styles, bool[] locked, out int end)
    {
        end = at;

        var run = 0;
        while (at + run < to && text[at + run] == '`' && run < 2) run++;

        var fence = new string('`', run);
        var close = text.IndexOf(fence, at + run, to - at - run, StringComparison.Ordinal);

        while (close >= 0 && close + run < to && text[close + run] == '`')
            close = text.IndexOf(fence, close + run + 1, to - close - run - 1, StringComparison.Ordinal);

        if (close <= at + run || Locked(locked, at + run, close)) return false;

        Mark(styles, at, at + run, TextStyle.Marker);
        Mark(styles, at + run, close, TextStyle.Code);
        Mark(styles, close, close + run, TextStyle.Marker);
        Lock(locked, at, close + run);

        end = close + run;
        return true;
    }

    private static bool TryMaskedLink(
        string text, int at, int to, TextStyle[] styles, bool[] locked, Func<int, bool>? isLinkAtom, out int end)
    {
        end = at;

        var labelEnd = text.IndexOf("](", at + 1, to - at - 1, StringComparison.Ordinal);
        if (labelEnd <= at + 1 || text.IndexOf('\n', at, labelEnd - at) >= 0) return false;

        var target = labelEnd + 2;
        if (target >= to) return false;

        int close;

        if (text[target] == Atom && isLinkAtom?.Invoke(target) == true)
        {
            close = target + 1;
            if (close >= to || text[close] != ')') return false;
        }
        else if (string.CompareOrdinal(text, target, "http", 0, 4) == 0)
        {
            close = text.IndexOf(')', target, to - target);
            if (close < 0 || text.IndexOf(' ', target, close - target) >= 0) return false;
        }
        else
        {
            return false;
        }

        styles[at] |= TextStyle.Marker;
        Mark(styles, at + 1, labelEnd, TextStyle.LinkText);
        Mark(styles, labelEnd, close + 1, TextStyle.Marker);
        Lock(locked, labelEnd, close + 1);

        end = close + 1;
        return true;
    }

    private static bool TryPair(
        string text, int at, int to, TextStyle[] styles, bool[] locked, Func<int, bool>? isLinkAtom, out int end)
    {
        end = at;

        foreach (var (marker, style) in Pairs)
        {
            var length = marker.Length;
            if (at + length > to || string.CompareOrdinal(text, at, marker, 0, length) != 0) continue;

            var single = length == 1;
            var underscore = marker[0] == '_';

            if (single && (at + 1 >= to || char.IsWhiteSpace(text[at + 1]))) continue;
            if (underscore && single && at > 0 && char.IsLetterOrDigit(text[at - 1])) continue;

            var close = FindCloser(text, marker, at + length, to, locked, single, underscore);
            if (close < 0) continue;

            Mark(styles, at, at + length, TextStyle.Marker);
            Mark(styles, at + length, close, style);
            Mark(styles, close, close + length, TextStyle.Marker);

            MarkInline(text, at + length, close, styles, locked, isLinkAtom);

            end = close + length;
            return true;
        }

        return false;
    }

    private static int FindCloser(string text, string marker, int from, int to, bool[] locked, bool single, bool underscore)
    {
        var length = marker.Length;

        for (var i = from + 1; i + length <= to; i++)
        {
            if (locked[i]) continue;
            if (string.CompareOrdinal(text, i, marker, 0, length) != 0) continue;

            if (single)
            {
                if (char.IsWhiteSpace(text[i - 1])) continue;
                if (i + 1 < to && text[i + 1] == marker[0]) continue;
                if (underscore && i + 1 < to && char.IsLetterOrDigit(text[i + 1])) continue;
            }

            return i;
        }

        return -1;
    }

    private static bool Locked(bool[] locked, int start, int end)
    {
        for (var i = start; i < end; i++)
            if (locked[i]) return true;

        return false;
    }

    public static IReadOnlyList<ContentSegment> Apply(IReadOnlyList<ContentSegment> segments)
    {
        var builder = new StringBuilder();
        var origin = new List<int>();

        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];

            switch (segment.Kind)
            {
                case SegmentKind.Text:
                    builder.Append(segment.Text);
                    for (var i = 0; i < segment.Text.Length; i++) origin.Add(-1 - index);
                    break;

                case SegmentKind.LineBreak:
                    builder.Append('\n');
                    origin.Add(index);
                    break;

                default:
                    builder.Append(Atom);
                    origin.Add(index);
                    break;
            }
        }

        var text = builder.ToString();
        if (!MayContainSyntax(text)) return segments;

        var styles = Analyze(text, i => origin[i] >= 0 && segments[origin[i]].Kind == SegmentKind.Link);

        var result = new List<ContentSegment>(segments.Count + 4);
        var run = new StringBuilder();
        var runStyle = TextStyle.None;
        var runSource = -1;

        void FlushRun()
        {
            if (run.Length == 0) return;

            result.Add(new ContentSegment
            {
                Kind = SegmentKind.Text,
                Text = run.ToString(),
                Color = runSource >= 0 ? segments[runSource].Color : null,
                Style = runStyle,
            });

            run.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var style = styles[i];

            if ((style & TextStyle.LinkText) != 0)
            {
                FlushRun();

                var labelEnd = i;
                while (labelEnd < text.Length && (styles[labelEnd] & TextStyle.LinkText) != 0) labelEnd++;

                var url = LinkTarget(text, labelEnd, origin, segments);
                result.Add(new ContentSegment
                {
                    Kind = SegmentKind.Link,
                    Text = Visible(text, styles, i, labelEnd),
                    Url = url,
                    Style = style & ~(TextStyle.LinkText | TextStyle.Marker),
                });

                i = labelEnd - 1;
                continue;
            }

            if ((style & TextStyle.Marker) != 0) continue;

            if (origin[i] >= 0)
            {
                FlushRun();

                var atom = segments[origin[i]];
                atom.Style = style;
                result.Add(atom);
                continue;
            }

            var source = -1 - origin[i];

            if (style != runStyle || source != runSource)
            {
                FlushRun();
                runStyle = style;
                runSource = source;
            }

            run.Append((style & TextStyle.Bullet) != 0 ? '•' : text[i]);
        }

        FlushRun();
        return result;
    }

    private static string Visible(string text, TextStyle[] styles, int start, int end)
    {
        var builder = new StringBuilder(end - start);

        for (var i = start; i < end; i++)
            if ((styles[i] & TextStyle.Marker) == 0) builder.Append(text[i]);

        return builder.ToString();
    }

    private static string LinkTarget(string text, int labelEnd, List<int> origin, IReadOnlyList<ContentSegment> segments)
    {
        var target = labelEnd + 2;
        if (target >= text.Length) return string.Empty;

        if (text[target] == Atom && origin[target] >= 0)
        {
            var atom = segments[origin[target]];
            return atom.Url ?? atom.Text;
        }

        var close = text.IndexOf(')', target);
        return close > target ? text[target..close] : string.Empty;
    }
}
