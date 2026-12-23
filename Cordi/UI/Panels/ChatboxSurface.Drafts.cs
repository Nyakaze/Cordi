using System;
using Cordi.Services.Chatbox;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private static readonly TimeSpan DraftSaveDelay = TimeSpan.FromSeconds(2);

    private ChatboxDrafts<PendingUpload>? _draftBook;
    private string _draftSeen = string.Empty;
    private string _draftSaved = string.Empty;
    private DateTime _draftChangedAt;

    private ChatboxDrafts<PendingUpload> Drafts =>
        _draftBook ??= new ChatboxDrafts<PendingUpload>(() => Config, () => _plugin.Config.RequestSave(), text => _fonts.Expand(text));

    private void SwitchDraft(string channelId)
    {
        if (string.Equals(Drafts.ChannelId, channelId, StringComparison.Ordinal))
        {
            PersistDraftWhenIdle();
            return;
        }

        if (Drafts.Switch(channelId, new ChatboxDraft<PendingUpload>(_input, _replyTarget, _uploads)) is not { } draft)
        {
            _replyTarget = null;
            return;
        }

        var uploads = ReferenceEquals(draft.Uploads, _uploads) ? null : draft.Uploads;
        _input = draft.Text;
        _replyTarget = draft.Reply;
        if (uploads != null)
        {
            _uploads.Clear();
            _uploads.AddRange(uploads);
        }

        _draftSeen = _draftSaved = _input;

        ResetHistory();
        _autocomplete.Reset();
        _pendingToken = null;
    }

    private void RestoreFailedTell(string channelId)
    {
        if (Chatbox.TakeFailedTell(channelId) is not { } failed || _input.Length > 0) return;

        _replyTarget = failed.Reply;

        if (!_inputWasActive)
        {
            _input = failed.Text;
            return;
        }

        _pendingToken = failed.Text;
        _pendingStart = 0;
        _pendingLength = 0;
    }

    private void PersistDraftWhenIdle()
    {
        if (!Config.KeepDraftPerChannel || Drafts.ChannelId == null) return;

        if (!string.Equals(_draftSeen, _input, StringComparison.Ordinal))
        {
            _draftSeen = _input;
            _draftChangedAt = DateTime.UtcNow;
            return;
        }

        if (string.Equals(_draftSaved, _input, StringComparison.Ordinal)) return;
        if (DateTime.UtcNow - _draftChangedAt < DraftSaveDelay) return;

        PersistDraft(Drafts.ChannelId, _input);
    }

    private void PersistDraft(string channelId, string text)
    {
        Drafts.Persist(channelId, text);
        _draftSaved = text;
    }

    private void ClearDrafts()
    {
        if (Config.KeepDraftPerChannel && Drafts.ChannelId != null) PersistDraft(Drafts.ChannelId, _input);

        foreach (var upload in Drafts.Clear())
        {
            upload.Removed = true;
            upload.Preview?.Dispose();
        }
    }
}
