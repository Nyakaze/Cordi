using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Domain;
using Cordi.Services.Chatbox;
using Cordi.Services.Features;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private const int ScrollSettleFrames = 3;
    private const float CullMargin = 240f;

    private int _rowRepeats = 1;
    private long _scrollToSeq;
    private float _scrollToAlign = 0.5f;
    private long _anchorSeq;
    private float _anchorTop;
    private float _lastScrollY;
    private float _lastScrollMax;
    private bool _stickToBottom = true;
    private ChatboxChannelConfig? _drawChannel;
    private readonly System.Collections.Generic.HashSet<long> _revealedAds = new();
    private readonly System.Collections.Generic.HashSet<long> _revealedSpoilers = new();

    private void RevealSpoilers(ChatboxMessage message)
    {
        _revealedSpoilers.Add(message.Seq);
        ForgetRow(message.Seq);
    }
    private readonly System.Collections.Generic.List<ChatboxMessage> _drawBuffer = new();
    private ChatboxChannelState? _drawSource;
    private long _drawVersion = -1;

    private void RefreshDrawBuffer(ChatboxChannelState channel)
    {
        if (ReferenceEquals(_drawSource, channel) && _drawVersion == channel.Version) return;

        _drawVersion = channel.SnapshotInto(_drawBuffer);
        _drawSource = channel;
    }

    private bool HoveringRect(Vector2 min, Vector2 max) =>
        ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
        && ImGui.IsMouseHoveringRect(min, max)
        && !_autocomplete.Covers(ImGui.GetIO().MousePos);

    private void DrawMessages(ChatboxChannelState channel)
    {
        _drawChannel = channel.Config;
        _toolbarShown = _toolbarDrawn;
        _toolbarDrawn = default;

        if (Config.AutoScroll && _stickToBottom && _scrollToSeq == 0 && _scrollToBottomFrames == 0)
            Chatbox.ReleaseOlderHistory(channel);

        HookTranslation();
        DrainTranslationDirty();

        RefreshDrawBuffer(channel);
        if (_drawBuffer.Count == 0)
        {
            ImGui.Dummy(new Vector2(0, _theme.Gap()));
            _theme.MutedLabel($"No messages in {channel.Config.Name} yet.");
            return;
        }

        UpdateStickToBottom();
        var dividerSeq = Config.ShowNewMessageDivider ? channel.DividerSeq : 0;
        var pendingJump = _scrollToSeq;

        if (DrawHistoryLoader(channel)) RefreshDrawBuffer(channel);

        SyncRowMetrics(MathF.Max(ImGui.GetContentRegionAvail().X, 80f), dividerSeq);

        var rowSpacing = ImRaii.PushStyle(
            ImGuiStyleVar.ItemSpacing,
            new Vector2(ImGui.GetStyle().ItemSpacing.X, 0f));

        var scrollY = ImGui.GetScrollY();
        var viewTop = scrollY - CullMargin;
        var viewBottom = scrollY + ImGui.GetWindowHeight() + CullMargin;
        var spacing = ImGui.GetStyle().ItemSpacing.Y;

        var draw = ImGui.GetWindowDrawList();
        draw.ChannelsSplit(3);
        draw.ChannelsSetCurrent(2);

        ChatboxMessage? previous = null;
        var repeats = 1;
        var dividerPending = false;
        var dividerDone = false;
        var anchorTop = float.NaN;
        var nextAnchorSeq = 0L;
        var nextAnchorTop = 0f;

        var baseTop = ImGui.GetCursorPosY();
        var start = ResolveFirstRow(viewTop - baseTop);
        var culled = start > 0 ? _rowTops[start] : 0f;
        var cursor = baseTop + culled;

        if (start > 0 && dividerSeq != 0 && _drawBuffer[start - 1].Seq >= dividerSeq) dividerDone = true;

        for (var index = start; index < _drawBuffer.Count; index++)
        {
            var message = _drawBuffer[index];
            var pinned = message.Seq == _scrollToSeq || message.Seq == _highlightSeq;

            WriteRowTop(index, cursor - baseTop);

            if (dividerSeq != 0 && !dividerDone && message.Seq >= dividerSeq)
            {
                dividerPending = true;
                dividerDone = true;
            }

            RowMetrics metrics = default;
            var cached = !pinned && _rowMetrics.TryGetValue(message.Seq, out metrics);
            bool grouped;

            if (cached)
            {
                if (metrics.Collapsed && index + 1 < _drawBuffer.Count)
                {
                    repeats++;
                    continue;
                }

                grouped = metrics.Grouped;
            }
            else
            {
                if (index + 1 < _drawBuffer.Count && CollapsesInto(message, _drawBuffer[index + 1]))
                {
                    _rowMetrics[message.Seq] = new RowMetrics(0f, false, 0, true);
                    repeats++;
                    continue;
                }

                grouped = ShouldGroup(previous, message);
            }

            previous = message;

            if (cached
                && metrics.Repeats == repeats
                && (cursor + metrics.Height < viewTop || cursor > viewBottom))
            {
                if (message.Seq == _anchorSeq) anchorTop = cursor;
                if (nextAnchorSeq == 0 && cursor >= scrollY)
                {
                    nextAnchorSeq = message.Seq;
                    nextAnchorTop = cursor;
                }

                culled += metrics.Height;
                cursor += metrics.Height;
                repeats = 1;
                continue;
            }

            FlushCulledRows(ref culled, spacing);

            var top = ImGui.GetCursorPosY();
            if (message.Seq == _anchorSeq) anchorTop = top;
            if (nextAnchorSeq == 0 && top >= scrollY)
            {
                nextAnchorSeq = message.Seq;
                nextAnchorTop = top;
            }

            if (dividerPending)
            {
                DrawNewMessageDivider();
                dividerPending = false;
            }

            DrawMessage(draw, channel, message, grouped, repeats);

            cursor = ImGui.GetCursorPosY();
            _rowMetrics[message.Seq] = new RowMetrics(cursor - top, grouped, repeats, false);

            repeats = 1;
        }

        FlushCulledRows(ref culled, spacing);

        draw.ChannelsMerge();

        rowSpacing.Dispose();

        DrawLinkPopup();
        DrawMessageLanguageMenu();

        if (pendingJump != 0 && _scrollToSeq == pendingJump)
        {
            _scrollToSeq = 0;
            _anchorSeq = 0;
            nextAnchorSeq = 0;
        }
        else
        {
            ApplyScrollAnchor(anchorTop);
        }

        if (nextAnchorSeq != 0)
        {
            _anchorSeq = nextAnchorSeq;
            _anchorTop = nextAnchorTop;
        }

        ImGui.Dummy(new Vector2(0f, 4f * ImGuiHelpers.GlobalScale));

        if (_scrollToBottomFrames > 0)
        {
            ImGui.SetScrollHereY(1f);
            _scrollToBottomFrames--;
        }
        else if (pendingJump == 0 && Config.AutoScroll && _stickToBottom)
        {
            ImGui.SetScrollHereY(1f);
        }
    }

    private bool DrawHistoryLoader(ChatboxChannelState channel)
    {
        if (!channel.HasMoreHistory) return false;

        var width = MathF.Max(ImGui.GetContentRegionAvail().X, 80f);

        ImGui.Dummy(new Vector2(0f, _theme.Gap(0.3f)));

        if (!_theme.DividerAction("##cordi-load-older", "Load older messages", width)) return false;
        if (!Chatbox.LoadOlderHistory(channel)) return false;

        _stickToBottom = false;
        _scrollToBottomFrames = 0;

        return true;
    }

    private void DrawMessage(
        ImDrawListPtr draw, ChatboxChannelState channel, ChatboxMessage message, bool grouped, int repeats)
    {
        Chatbox.EnsureSegments(channel, message);
        PrepareEmbeds(message);

        _rowRepeats = repeats;

        ImGui.PushID(unchecked((int)message.Seq));

        var systemLine = message.IsSystemLine && Config.CompactSystemMessages;

        var gap = Config.MessageSpacing * ImGuiHelpers.GlobalScale;
        var lineSpacing = Config.LineSpacing * ImGuiHelpers.GlobalScale;
        if (!grouped && !systemLine && gap > 0f) ImGui.Dummy(new Vector2(0, gap));

        draw.ChannelsSetCurrent(2);

        var origin = ImGui.GetCursorScreenPos();
        var width = MathF.Max(ImGui.GetContentRegionAvail().X, 80f);

        var concealed = message.FilteredAsAd && !_revealedAds.Contains(message.Seq);

        using (ImRaii.PushStyle(
                   ImGuiStyleVar.ItemSpacing,
                   new Vector2(ImGui.GetStyle().ItemSpacing.X, lineSpacing)))
        {
            if (message.Reply != null && Config.ShowReplyPreview && Config.EnableReplies && !concealed)
                DrawReplyLine(channel, message.Reply, width);

            if (concealed)
            {
                DrawBlockedNotice(message);
            }
            else if (systemLine)
            {
                DrawSystemLine(message, width);
            }
            else
            {
                switch (Config.Layout)
                {
                    case ChatboxLayout.Compact:
                        DrawCompact(message, width);
                        break;
                    default:
                        DrawCozy(message, grouped, width);
                        break;
                }
            }
        }

        var end = ImGui.GetCursorScreenPos().Y - lineSpacing;
        var rowMin = new Vector2(origin.X - _theme.PadX(0.3f), origin.Y);
        var rowMax = new Vector2(origin.X + width, MathF.Max(end, origin.Y + ImGui.GetTextLineHeight()));
        var overToolbar = _toolbarShown.Seq != 0 && HoveringRect(_toolbarShown.Min, _toolbarShown.Max);
        var hovered = overToolbar ? _toolbarShown.Seq == message.Seq : HoveringRect(rowMin, rowMax);

        if (Chatbox.ImageCache.HasUnloaded && ImGui.IsRectVisible(rowMin, rowMax)) RequestRowMedia(message);

        draw.ChannelsSetCurrent(0);
        DrawRowBackground(draw, message, rowMin, rowMax, hovered);
        draw.ChannelsSetCurrent(2);

        if (hovered && !concealed) DrawTranslationTooltip(message);

        if (hovered && Config.ShowHoverToolbar && !message.IsSystem && !concealed)
            DrawHoverToolbar(message, rowMin, rowMax);

        if (_scrollToSeq == message.Seq)
        {
            ImGui.SetScrollHereY(_scrollToAlign);
            _scrollToSeq = 0;
        }

        ImGui.PopID();
    }

    private void DrawRowBackground(ImDrawListPtr draw, ChatboxMessage message, Vector2 min, Vector2 max, bool hovered)
    {
        if (message.MentionsMe)
            _theme.HighlightRow(draw, min, max, Config.MentionHighlightColor, Config.MentionColor);
        else if (hovered)
            _theme.HoverRow(draw, min, max);

        if (_highlightSeq == message.Seq && DateTime.Now < _highlightUntil)
            _theme.HighlightRow(draw, min, max, Config.MentionHighlightColor);
    }

    private float DrawContent(ChatboxMessage message, float wrapWidth, Vector4 textColor, Action? prefix)
    {
        _flow.Begin(MathF.Max(wrapWidth, 60f), MeasureLineHeight(message), Config.LineSpacing * ImGuiHelpers.GlobalScale);
        prefix?.Invoke();

        if (ReplacesContent(message)) DrawTranslatedContent(message);
        else DrawSegments(message, textColor, EmoteSizeFor(message));

        if (_rowRepeats > 1) _flow.Text($"  ({_rowRepeats}x)", _theme.FaintText);

        return _flow.End();
    }

    private static int LastVisibleSegment(IReadOnlyList<ContentSegment> segments)
    {
        for (var i = segments.Count - 1; i >= 0; i--)
        {
            if (segments[i].Kind != SegmentKind.Text || !string.IsNullOrWhiteSpace(segments[i].Text)) return i;
        }

        return -1;
    }

    private void DrawSegments(ChatboxMessage message, Vector4 textColor, float emoteSize)
    {
        var segments = message.Segments;
        var last = _rowRepeats > 1 ? -1 : LastVisibleSegment(segments);

        var hideSpoilers = !_revealedSpoilers.Contains(message.Seq);

        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var style = segment.Style;

            _flow.Quote((style & TextStyle.Quote) != 0);

            if ((style & TextStyle.CodeBlock) != 0)
            {
                index = DrawCodeBlock(segments, index, textColor);
                continue;
            }

            if (segment.Spoiler && hideSpoilers)
            {
                var cover = segment.Kind == SegmentKind.Text ? segment.Text : "      ";

                if (_flow.Pill(cover, UiTheme.SpoilerFill, UiTheme.SpoilerFill, _theme.Radius(0.3f), out var spoilerHovered))
                    RevealSpoilers(message);

                if (spoilerHovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

                continue;
            }

            var color = (style & TextStyle.Subtext) != 0 ? _theme.MutedText : segment.Color ?? textColor;

            switch (segment.Kind)
            {
                case SegmentKind.LineBreak:
                    _flow.NewLine();
                    break;

                case SegmentKind.Emote:
                    DrawEmoteSegment(message, segment, emoteSize, color);
                    break;

                case SegmentKind.Mention:
                    DrawMentionSegment(segment);
                    break;

                case SegmentKind.ChannelRef:
                    _flow.Pill(segment.Text, DimColor(_theme.Accent, 0.25f), _theme.Accent, _theme.Radius(0.4f));
                    break;

                case SegmentKind.GameLink:
                    DrawGameLink(message, segment);
                    break;

                case SegmentKind.AutoTranslate:
                    _flow.Text(segment.Text, color, index == last, style);
                    break;

                case SegmentKind.GameIcon:
                    DrawGameIconSegment(segment, textColor);
                    break;

                case SegmentKind.Link:
                {
                    var url = segment.Url ?? segment.Text;
                    if (IsHiddenLink(url)) break;
                    if (_flow.Link(segment.Text, Config.LinkColor, Config.OutlineLinks)) OpenLink(url);
                    break;
                }

                default:
                    _flow.Text(segment.Text, color, index == last, style);
                    break;
            }
        }

        _flow.Quote(false);
    }

    private int DrawCodeBlock(IReadOnlyList<ContentSegment> segments, int start, Vector4 textColor)
    {
        var code = new System.Text.StringBuilder();
        var index = start;

        for (; index < segments.Count && (segments[index].Style & TextStyle.CodeBlock) != 0; index++)
        {
            var segment = segments[index];
            code.Append(segment.Kind == SegmentKind.LineBreak ? "\n" : segment.Text);
        }

        _flow.CodeBlock(code.ToString(), textColor);
        return index - 1;
    }

    private void RequestRowMedia(ChatboxMessage message)
    {
        var cache = Chatbox.ImageCache;

        foreach (var media in _embedMedia)
            cache.Request(media);

        foreach (var attachment in message.Attachments)
            cache.Request(attachment);

        foreach (var segment in message.Segments)
        {
            if (segment.Kind == SegmentKind.Emote) cache.Request(segment.ImageUrl);
        }

        cache.Request(AvatarUrlFor(message));
        cache.Request(message.Reply?.AvatarUrl);
    }

    private void DrawEmoteSegment(ChatboxMessage message, ContentSegment segment, float emoteSize, Vector4 color)
    {
        var texture = Config.ImageCacheEnabled && !string.IsNullOrEmpty(segment.ImageUrl)
            ? Chatbox.ImageCache.Get(segment.ImageUrl)
            : null;

        if (texture == null)
        {
            _flow.Text(segment.Text, color, style: segment.Style);
            return;
        }

        if (_flow.Image(texture, emoteSize, segment.Text)
            && IsTwitchEmote(segment)
            && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            OpenLinkPopup(message, segment);
    }

    private void DrawGameIconSegment(ContentSegment segment, Vector4 textColor)
    {
        if (GameFontIcons.TryResolve(
                segment.IconId, ImGui.GetTextLineHeight(), out var texture, out var size, out var uv0, out var uv1))
        {
            _flow.Icon(texture, size, uv0, uv1);
            return;
        }

        if (segment.Text.Length > 0) _flow.Text(segment.Text, segment.Color ?? textColor);
    }

    private void DrawMentionSegment(ContentSegment segment)
    {
        var background = DimColor(Config.MentionColor, segment.TargetsMe ? 0.75f : 0.30f);
        var foreground = segment.TargetsMe ? Vector4.One : Lighten(Config.MentionColor);
        _flow.Pill(segment.Text, background, foreground, _theme.Radius(0.4f));
    }

    private void DrawAttachments(ChatboxMessage message, float width)
    {
        if (message.Attachments.Count == 0) return;

        foreach (var attachment in message.Attachments)
        {
            if (Chatbox.IsEmbedHidden(message.Seq, attachment)) continue;

            var texture = Config.ImageCacheEnabled && IsImageUrl(attachment)
                ? Chatbox.ImageCache.Get(attachment)
                : null;

            if (texture == null)
            {
                if (_theme.SecondaryButton($"{ShortUrl(attachment)}##att-{message.Seq}-{attachment.GetHashCode()}")) OpenLink(attachment);
                continue;
            }

            var maxWidth = MathF.Min(width, 320f * ImGuiHelpers.GlobalScale);
            var ratio = texture.Height / MathF.Max(1f, texture.Width);
            var size = new Vector2(MathF.Min(maxWidth, texture.Width), 0f);
            size.Y = size.X * ratio;

            var origin = ImGui.GetCursorScreenPos();

            if (ChatboxMarkdown.IsSpoilerUrl(attachment) && !_revealedSpoilers.Contains(message.Seq))
            {
                if (_theme.SpoilerCover($"##spoiler-{message.Seq}-{attachment.GetHashCode()}", origin, origin + size))
                    RevealSpoilers(message);

                ImGui.SetCursorScreenPos(origin);
                ImGui.Dummy(size);
                continue;
            }

            AnimatedTextureWrap.MarkVisible(texture, size);
            ImGui.Image(texture.Handle, size);
            var imageMax = origin + size;
            var hovered = HoveringRect(origin, imageMax);

            var btnSize = 18f * ImGuiHelpers.GlobalScale;
            var btnPos = new Vector2(origin.X + size.X - btnSize - 3f * ImGuiHelpers.GlobalScale, origin.Y + 3f * ImGuiHelpers.GlobalScale);
            var btnMax = btnPos + new Vector2(btnSize, btnSize);
            var btnHovered = HoveringRect(btnPos, btnMax);

            if (hovered || btnHovered)
            {
                _theme.OverlayIconButton(btnPos, btnSize, FontAwesomeIcon.Times, btnHovered, 0.65f);

                if (btnHovered)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip("Hide image");
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    {
                        Chatbox.HideEmbed(message.Seq, attachment);
                        return;
                    }
                }
                else if (hovered)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) OpenImageViewer(attachment, attachment);
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) OpenLink(attachment);
                }
            }
        }
    }

    private void DrawReplyLine(ChatboxChannelState channel, ChatboxReplyRef reply, float width)
    {
        var gutter = Config.ShowAvatars && Config.Layout == ChatboxLayout.Cozy
            ? MathF.Max(16f, Config.AvatarSize) * ImGuiHelpers.GlobalScale + _theme.Gap(0.8f)
            : 0f;

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + gutter);

        var avatar = Config.ShowAvatars && !string.IsNullOrEmpty(reply.AvatarUrl)
            ? Chatbox.ImageCache.Get(reply.AvatarUrl)
            : null;

        if (avatar != null)
        {
            var mini = ImGui.GetTextLineHeight();
            var origin = ImGui.GetCursorScreenPos();

            ImGui.Dummy(new Vector2(mini, mini));

            _theme.Avatar(
                origin,
                origin + new Vector2(mini, mini),
                avatar,
                mini * 0.5f,
                _theme.Accent,
                onImage: AnimatedTextureWrap.MarkVisible);

            ImGui.SameLine(0, _theme.Gap(0.3f));
        }

        var excerpt = reply.Excerpt.Replace('\n', ' ');
        ImGui.TextColored(_theme.MutedText, $"↰ {reply.AuthorName}: {excerpt}");

        if (!ImGui.IsItemHovered() || _autocomplete.Covers(ImGui.GetIO().MousePos)) return;

        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) JumpTo(channel, reply.Seq);
    }

    private void DrawNewMessageDivider()
    {
        _theme.DividerTrailing("New", ImGui.GetContentRegionAvail().X, Config.UnreadBadgeColor);
    }

    private void JumpTo(ChatboxChannelState channel, long seq)
    {
        if (seq == 0 || channel.FindBySeq(seq) == null) return;

        _scrollToSeq = seq;
        _scrollToAlign = 0.5f;
        _scrollToBottomFrames = 0;
        _stickToBottom = false;
        _highlightSeq = seq;
        _highlightUntil = DateTime.Now.AddSeconds(2);
    }

    private void ScrollToUnread(ChatboxChannelState? channel, long dividerSeq)
    {
        if (dividerSeq == 0 || channel == null) return;
        if (!channel.Config.ScrollToFirstUnread || channel.FindBySeq(dividerSeq) == null) return;

        _scrollToSeq = dividerSeq;
        _scrollToAlign = 0.2f;
        _scrollToBottomFrames = 0;
        _stickToBottom = false;
    }

    private float EmoteSizeFor(ChatboxMessage message)
    {
        var line = ImGui.GetTextLineHeight();
        return message.OnlyEmotes && Config.JumboLoneEmotes
            ? line * MathF.Max(1f, Config.JumboEmoteScale)
            : line * MathF.Max(0.5f, Config.EmoteScale);
    }

    private float MeasureLineHeight(ChatboxMessage message)
    {
        var line = ImGui.GetTextLineHeight();
        return HasEmoteSegments(message) ? MathF.Max(line, EmoteSizeFor(message)) : line;
    }

    private static bool HasEmoteSegments(ChatboxMessage message)
    {
        var segments = message.Segments;

        for (var i = 0; i < segments.Count; i++)
            if (segments[i].Kind == SegmentKind.Emote)
                return true;

        return false;
    }

    private Vector4 TextColorFor(ChatboxMessage message)
    {
        if (message.IsSystem) return _theme.MutedText;

        return Config.ColorMessagesByChannel && AuthorColorFor(message) is { } color
            ? color
            : _theme.Text;
    }

    private Vector4? AuthorColorFor(ChatboxMessage message) =>
        _drawChannel != null && message.GameChatType != XivChatType.None
            ? Chatbox.ColorFor(_drawChannel, message.GameChatType)
            : message.AuthorColor;

    private Vector4 NameColorFor(ChatboxMessage message) =>
        (ChatTypes.IsParty(message.GameChatType) ? message.AuthorPrefixColor : null)
        ?? (Config.ColorNamesByChannel && AuthorColorFor(message) is { } color
            ? color
            : _theme.Accent);

    private string FormatTimestamp(DateTime timestamp) => Config.Timestamps switch
    {
        ChatboxTimestampStyle.Time => timestamp.ToString("HH:mm"),
        ChatboxTimestampStyle.TimeWithSeconds => timestamp.ToString("HH:mm:ss"),
        ChatboxTimestampStyle.DateAndTime => timestamp.ToString("dd.MM. HH:mm"),
        ChatboxTimestampStyle.Relative => RelativeTime(timestamp),
        _ => string.Empty,
    };

    private float TimestampGutter()
    {
        var sample = Config.Timestamps switch
        {
            ChatboxTimestampStyle.Time => "00:00",
            ChatboxTimestampStyle.TimeWithSeconds => "00:00:00",
            ChatboxTimestampStyle.DateAndTime => "00.00. 00:00",
            ChatboxTimestampStyle.Relative => "00m ago",
            _ => string.Empty,
        };

        return sample.Length == 0 ? 0f : ImGui.CalcTextSize(sample).X + _theme.Gap(0.75f);
    }

    private void DrawTimestampGutter(ChatboxMessage message, Vector4 color)
    {
        var stamp = FormatTimestamp(message.Timestamp);
        if (stamp.Length == 0) return;

        _flow.Text(stamp + " ", color);
        _flow.Indent(TimestampGutter());
    }

    private static string RelativeTime(DateTime timestamp)
    {
        var delta = DateTime.Now - timestamp;
        if (delta.TotalSeconds < 60) return "now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        return $"{(int)delta.TotalDays}d ago";
    }

    private string? AvatarUrlFor(ChatboxMessage message)
    {
        if (Config.ShowLodestoneAvatars
            && message.AuthorWorld.Length > 0
            && _plugin.Characters.TryGet(message.AuthorName, message.AuthorWorld, out var record)
            && record.Avatar is { } current)
            return current;

        return message.AvatarUrl is { } saved && !saved.StartsWith(LodestoneService.FallbackAvatarPrefix, StringComparison.OrdinalIgnoreCase)
            ? saved
            : null;
    }

    private void DrawAvatar(ChatboxMessage message, Vector2 origin, float size)
    {
        var url = AvatarUrlFor(message);
        var texture = Config.ImageCacheEnabled && url != null
            ? Chatbox.ImageCache.Get(url)
            : null;

        _theme.Avatar(
            origin,
            origin + new Vector2(size, size),
            texture,
            Config.RoundAvatars ? size * 0.5f : _theme.Radius(0.5f),
            DimColor(AuthorColorFor(message) ?? _theme.Accent, 0.8f),
            Initials(message.AuthorName),
            AnimatedTextureWrap.MarkVisible);
    }

    private static string Initials(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2
            ? $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}"
            : char.ToUpperInvariant(parts[0][0]).ToString();
    }

    private static Vector4 DimColor(Vector4 color, float alpha) => new(color.X, color.Y, color.Z, alpha);

    private static Vector4 Lighten(Vector4 color) => new(
        MathF.Min(1f, color.X + 0.35f),
        MathF.Min(1f, color.Y + 0.35f),
        MathF.Min(1f, color.Z + 0.35f),
        1f);

    private static bool IsImageUrl(string url)
    {
        var trimmed = url.Split('?')[0];
        return trimmed.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
            || trimmed.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static string ShortUrl(string url) => url.Length <= 48 ? url : url[..45] + "...";

    private static void OpenLink(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }
}
