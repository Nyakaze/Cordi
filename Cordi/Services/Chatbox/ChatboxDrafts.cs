using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Configuration;

namespace Cordi.Services.Chatbox;

public sealed record ChatboxDraft<TUpload>(string Text, ChatboxReplyRef? Reply, IReadOnlyList<TUpload> Uploads)
{
    public bool IsEmpty => Text.Length == 0 && Reply == null && Uploads.Count == 0;
}

public sealed class ChatboxDrafts<TUpload>
{
    private readonly Dictionary<string, ChatboxDraft<TUpload>> _held = new(StringComparer.Ordinal);
    private readonly Func<ChatboxConfig> _config;
    private readonly Action _save;
    private readonly Func<string, string> _expand;

    public ChatboxDrafts(Func<ChatboxConfig> config, Action save, Func<string, string> expand)
    {
        _config = config;
        _save = save;
        _expand = expand;
    }

    public string? ChannelId { get; private set; }

    public ChatboxDraft<TUpload>? Switch(string channelId, ChatboxDraft<TUpload> current)
    {
        var previous = ChannelId;
        ChannelId = channelId;

        if (!_config().KeepDraftPerChannel) return null;

        var next = current;

        if (previous != null)
        {
            Persist(previous, current.Text);
            if (!current.IsEmpty) _held[previous] = current with { Uploads = current.Uploads.ToList() };

            next = new ChatboxDraft<TUpload>(string.Empty, null, []);
        }

        if (_held.Remove(channelId, out var held)) return held;

        if (next.Text.Length == 0 && _config().Drafts.TryGetValue(channelId, out var saved))
            return next with { Text = saved };

        return next;
    }

    public void Persist(string channelId, string text)
    {
        var drafts = _config().Drafts;
        var expanded = _expand(text).Trim();

        var changed = expanded.Length == 0
            ? drafts.Remove(channelId)
            : !drafts.TryGetValue(channelId, out var stored) || !string.Equals(stored, expanded, StringComparison.Ordinal);

        if (expanded.Length > 0) drafts[channelId] = expanded;

        if (changed) _save();
    }

    public IReadOnlyList<TUpload> Clear()
    {
        var uploads = _held.Values.SelectMany(draft => draft.Uploads).ToList();
        _held.Clear();
        return uploads;
    }
}
