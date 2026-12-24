using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Domain;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private readonly record struct RowMetrics(float Height, bool Grouped, int Repeats, bool Collapsed);
    private readonly Dictionary<long, RowMetrics> _rowMetrics = new();
    private readonly List<float> _rowTops = new();
    private int _rowMetricsKey;
    private int _rowTopsValid;
    private long _rowTopsSeq0;
    private long _metricsScrollToSeq;
    private long _metricsHighlightSeq;
    private long _metricsDividerSeq;

    private void SyncRowMetrics(float width, long dividerSeq)
    {
        var key = HashCode.Combine(
            HashCode.Combine(
                (int)(width * 4f),
                (int)Config.Layout,
                Config.ShowAvatars,
                Config.AvatarSize,
                Config.MessageSpacing,
                Config.LineSpacing,
                Config.EmoteScale,
                Config.JumboEmoteScale),
            HashCode.Combine(
                (int)Config.Timestamps,
                (int)Config.NameStyle,
                Config.ShowReplyPreview,
                Config.GroupConsecutive,
                Config.CompactSystemMessages,
                Config.JumboLoneEmotes,
                ImGuiHelpers.GlobalScale,
                ImGui.GetTextLineHeight()),
            HashCode.Combine(
                Config.GroupWindowSeconds,
                Config.CollapseRepeats,
                Config.CollapseWindowSeconds,
                Config.EnableReplies,
                Config.RenderMarkdown,
                _fonts.Available,
                TranslationMetricsKey(),
                Chatbox.EmoteFormat));

        if (key != _rowMetricsKey || dividerSeq != _metricsDividerSeq)
        {
            _rowMetricsKey = key;
            _metricsDividerSeq = dividerSeq;
            _metricsScrollToSeq = _scrollToSeq;
            _metricsHighlightSeq = _highlightSeq;
            ResetRowMetrics();
            return;
        }

        if (_scrollToSeq != _metricsScrollToSeq)
        {
            ForgetRow(_metricsScrollToSeq);
            ForgetRow(_scrollToSeq);
            _metricsScrollToSeq = _scrollToSeq;
        }

        if (_highlightSeq != _metricsHighlightSeq)
        {
            ForgetRow(_metricsHighlightSeq);
            ForgetRow(_highlightSeq);
            _metricsHighlightSeq = _highlightSeq;
        }

        if (_rowMetrics.Count > _drawBuffer.Count * 2 + 64)
        {
            ResetRowMetrics();
            return;
        }

        if (_rowTopsValid == 0)
        {
            _rowTopsSeq0 = _drawBuffer[0].Seq;
            return;
        }

        if (_drawBuffer[0].Seq != _rowTopsSeq0) InvalidateRowTops();
        else if (_rowTopsValid > _drawBuffer.Count) _rowTopsValid = _drawBuffer.Count;
    }

    private void ResetRowMetrics()
    {
        _rowMetrics.Clear();
        InvalidateRowTops();
    }

    private void InvalidateRowTops()
    {
        _rowTops.Clear();
        _rowTopsValid = 0;
        _rowTopsSeq0 = _drawBuffer.Count > 0 ? _drawBuffer[0].Seq : 0;
    }

    internal void ForgetRow(long seq)
    {
        if (seq == 0) return;
        if (!_rowMetrics.Remove(seq)) return;

        InvalidateRowTops();
    }

    private void WriteRowTop(int index, float top)
    {
        if (index < _rowTops.Count) _rowTops[index] = top;
        else if (index == _rowTops.Count) _rowTops.Add(top);
        else return;

        if (index >= _rowTopsValid) _rowTopsValid = index + 1;
    }

    private int ResolveFirstRow(float viewTop)
    {
        var limit = Math.Min(_rowTopsValid, _drawBuffer.Count);
        if (limit <= 1 || viewTop <= 0f) return 0;

        var lo = 0;
        var hi = limit - 1;
        var found = 0;

        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            if (_rowTops[mid] <= viewTop)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        while (found > 0 && _rowTops[found - 1] >= _rowTops[found]) found--;

        return found;
    }

    private bool CollapsesInto(ChatboxMessage message, ChatboxMessage next)
    {
        if (!Config.CollapseRepeats) return false;
        if (message.Seq == _scrollToSeq || message.Seq == _highlightSeq) return false;
        if (message.FilteredAsAd || next.FilteredAsAd) return false;
        if (message.Reply != null || next.Reply != null) return false;
        if (message.Attachments.Count > 0 || next.Attachments.Count > 0) return false;
        if (message.Origin != next.Origin || message.GameChatType != next.GameChatType) return false;
        if (!string.Equals(message.AuthorKey, next.AuthorKey, StringComparison.Ordinal)) return false;
        if (message.RawContent.Length == 0) return false;
        if (!string.Equals(message.RawContent, next.RawContent, StringComparison.Ordinal)) return false;

        return (next.Timestamp - message.Timestamp).TotalSeconds <= Config.CollapseWindowSeconds;
    }

    private static void FlushCulledRows(ref float height, float spacing)
    {
        if (height <= 0f) return;

        ImGui.Dummy(new Vector2(0f, MathF.Max(height - spacing, 0f)));
        height = 0f;
    }

    private void ApplyScrollAnchor(float anchorTop)
    {
        if (_anchorSeq == 0 || float.IsNaN(anchorTop)) return;
        if (_stickToBottom || _scrollToBottomFrames > 0 || _scrollToSeq != 0) return;

        var delta = anchorTop - _anchorTop;
        if (MathF.Abs(delta) < 0.5f) return;

        ImGui.SetScrollY(ImGui.GetScrollY() + delta);
        _lastScrollY += delta;
        _lastScrollMax = ImGui.GetScrollMaxY();
    }

    private void UpdateStickToBottom()
    {
        var scrollY = ImGui.GetScrollY();
        var maxScroll = ImGui.GetScrollMaxY();
        var threshold = 6f * ImGuiHelpers.GlobalScale;
        var scrolledUp = maxScroll >= _lastScrollMax - 0.5f && scrollY < _lastScrollY - 0.5f;
        var grew = maxScroll > _lastScrollMax + 0.5f;

        if (_scrollToBottomFrames > 0)
        {
            if (scrolledUp) _scrollToBottomFrames = 0;
            else if (grew) _scrollToBottomFrames = ScrollSettleFrames;
        }

        if (_scrollToBottomFrames > 0)
            _stickToBottom = true;
        else if (scrolledUp)
            _stickToBottom = false;
        else if (maxScroll <= 0f || scrollY >= maxScroll - threshold)
            _stickToBottom = true;

        _lastScrollY = scrollY;
        _lastScrollMax = maxScroll;
    }

    private bool ShouldGroup(ChatboxMessage? previous, ChatboxMessage message)
    {
        if (!Config.GroupConsecutive || previous == null) return false;
        if (Config.Layout == ChatboxLayout.Compact) return false;
        if (message.Reply != null || previous.IsSystem || message.IsSystem) return false;
        if (message.FilteredAsAd || previous.FilteredAsAd) return false;
        if (!string.Equals(previous.AuthorKey, message.AuthorKey, StringComparison.Ordinal)) return false;
        if (previous.Origin != message.Origin || previous.GameChatType != message.GameChatType) return false;

        return (message.Timestamp - previous.Timestamp).TotalSeconds <= Config.GroupWindowSeconds;
    }
}
