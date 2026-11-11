using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Services.Chatbox;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private sealed record ChannelDraft(string Text, ChatboxReplyRef? Reply, List<PendingUpload> Uploads);

    private readonly Dictionary<string, ChannelDraft> _drafts = new(StringComparer.Ordinal);
    private string? _draftChannelId;

    private void SwitchDraft(string channelId)
    {
        if (string.Equals(_draftChannelId, channelId, StringComparison.Ordinal)) return;

        var previous = _draftChannelId;
        _draftChannelId = channelId;

        if (previous == null || !Config.KeepDraftPerChannel) return;

        if (_input.Length > 0 || _replyTarget != null || _uploads.Count > 0)
            _drafts[previous] = new ChannelDraft(_input, _replyTarget, _uploads.ToList());

        _uploads.Clear();

        if (_drafts.Remove(channelId, out var draft))
        {
            _input = draft.Text;
            _replyTarget = draft.Reply;
            _uploads.AddRange(draft.Uploads);
        }
        else
        {
            _input = string.Empty;
            _replyTarget = null;
        }

        ResetHistory();
        _autocomplete.Reset();
        _pendingToken = null;
    }

    private void ClearDrafts()
    {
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
