using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Services.Chatbox;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private static readonly TimeSpan DraftSaveDelay = TimeSpan.FromSeconds(2);

    private sealed record ChannelDraft(string Text, ChatboxReplyRef? Reply, List<PendingUpload> Uploads);

    private readonly Dictionary<string, ChannelDraft> _drafts = new(StringComparer.Ordinal);
    private string? _draftChannelId;
    private string _draftSeen = string.Empty;
    private string _draftSaved = string.Empty;
    private DateTime _draftChangedAt;

    private void SwitchDraft(string channelId)
    {
        if (string.Equals(_draftChannelId, channelId, StringComparison.Ordinal))
        {
            PersistDraftWhenIdle();
            return;
        }

        var previous = _draftChannelId;
        _draftChannelId = channelId;

        if (!Config.KeepDraftPerChannel) return;

        if (previous != null)
        {
            PersistDraft(previous, _input);

            if (_input.Length > 0 || _replyTarget != null || _uploads.Count > 0)
                _drafts[previous] = new ChannelDraft(_input, _replyTarget, _uploads.ToList());

            _uploads.Clear();
            _input = string.Empty;
            _replyTarget = null;
        }

        if (_drafts.Remove(channelId, out var draft))
        {
            _input = draft.Text;
            _replyTarget = draft.Reply;
            _uploads.AddRange(draft.Uploads);
        }
        else if (_input.Length == 0 && Config.Drafts.TryGetValue(channelId, out var saved))
        {
            _input = saved;
        }

        _draftSeen = _draftSaved = _input;

        ResetHistory();
        _autocomplete.Reset();
        _pendingToken = null;
    }

    private void PersistDraftWhenIdle()
    {
        if (!Config.KeepDraftPerChannel || _draftChannelId == null) return;

        if (!string.Equals(_draftSeen, _input, StringComparison.Ordinal))
        {
            _draftSeen = _input;
            _draftChangedAt = DateTime.UtcNow;
            return;
        }

        if (string.Equals(_draftSaved, _input, StringComparison.Ordinal)) return;
        if (DateTime.UtcNow - _draftChangedAt < DraftSaveDelay) return;

        PersistDraft(_draftChannelId, _input);
    }

    private void PersistDraft(string channelId, string text)
    {
        var expanded = _fonts.Expand(text).Trim();

        var changed = expanded.Length == 0
            ? Config.Drafts.Remove(channelId)
            : !Config.Drafts.TryGetValue(channelId, out var stored) || !string.Equals(stored, expanded, StringComparison.Ordinal);

        if (expanded.Length > 0) Config.Drafts[channelId] = expanded;

        _draftSaved = text;
        if (changed) _plugin.Config.Save();
    }

    private void ClearDrafts()
    {
        if (Config.KeepDraftPerChannel && _draftChannelId != null) PersistDraft(_draftChannelId, _input);

        foreach (var draft in _drafts.Values)
        {
            foreach (var upload in draft.Uploads)
            {
                upload.Removed = true;
                upload.Preview?.Dispose();
            }
        }

        _drafts.Clear();
    }
}
