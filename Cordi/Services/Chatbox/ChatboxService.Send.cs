using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Configuration;
using Cordi.Domain;
using Dalamud.Game.Text;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxService
{
    public bool CanSend(ChatboxChannelState? channel) =>
        channel != null
        && (IsConversationId(channel.Id)
            || HasExtraChat(channel.Config)
            || ResolveSendType(channel.Config) != XivChatType.None
            || IsTellChannel(channel));

    public XivChatType ResolveSendType(ChatboxChannelConfig config)
    {
        var allowed = config.SendGameChatTypes;

        if (allowed.Count == 1) return allowed[0];

        if (allowed.Count > 1)
        {
            var current = config.ActiveSendGameChatType;
            if (allowed.Contains(current) && IsSendTargetAvailable(current)) return current;

            foreach (var type in allowed)
            {
                if (IsSendTargetAvailable(type)) return type;
            }

            return allowed[0];
        }

        var fallback = Config.LastSendChatType;
        return IsSendTargetAvailable(fallback) ? fallback : XivChatType.None;
    }

    public bool IsSendTypePinned(ChatboxChannelConfig config) =>
        config.SendGameChatTypes.Count == 1;

    public void SetSendType(ChatboxChannelConfig config, XivChatType type)
    {
        if (config.SendGameChatTypes.Count > 1) config.ActiveSendGameChatType = type;
        else Config.LastSendChatType = type;

        _config.Save();
    }

    private static bool IsTellChannel(ChatboxChannelState channel) =>
        channel.Config.GameChatTypes.Any(ChatTypes.IsTell);

    private readonly object _outgoingGate = new();
    private Task _outgoingChain = Task.CompletedTask;
    private int _outgoingPending;

    public int OutgoingTranslationsPending => Volatile.Read(ref _outgoingPending);

    public void SendTranslated(string channelId, string text, string targetIso, ChatboxReplyRef? reply,
        IReadOnlyList<ChatboxUpload>? uploads)
    {
        Interlocked.Increment(ref _outgoingPending);

        lock (_outgoingGate)
        {
            _outgoingChain = _outgoingChain
                .ContinueWith(_ => TranslateThenSendAsync(channelId, text, targetIso, reply, uploads),
                    TaskScheduler.Default)
                .Unwrap();
        }
    }

    private async Task TranslateThenSendAsync(string channelId, string text, string targetIso,
        ChatboxReplyRef? reply, IReadOnlyList<ChatboxUpload>? uploads)
    {
        var final = text;

        try
        {
            var result = await Translator.TranslateTextAsync(text, targetIso).ConfigureAwait(false);
            if (result.Success && result.Text.Length > 0) final = result.Text;
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", "Failed to translate the outgoing message", ex);
        }
        finally
        {
            Interlocked.Decrement(ref _outgoingPending);
        }

        try
        {
            await Service.Framework.RunOnFrameworkThread(() => Send(channelId, final, reply, uploads)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", "Failed to send the translated message", ex);
        }
    }

    public void Send(string channelId, string text, ChatboxReplyRef? reply, IReadOnlyList<ChatboxUpload>? uploads = null)
    {
        if (_disposed) return;

        text = text?.Trim() ?? string.Empty;
        var hasUploads = uploads is { Count: > 0 };
        if (text.Length == 0 && !hasUploads) return;

        Emotes.RecordOwnTokens(text);

        var channel = GetChannel(channelId);
        if (channel == null) return;

        RememberSentTell(channel, text, reply);

        if (text.Length > 0 && text[0] == '/')
        {
            SendGameCommand(text);
            return;
        }

        if (!CanSend(channel)) return;

        var useReply = reply != null && Config.EnableReplies;

        if (hasUploads)
        {
            _ = SendUploadsAsync(channel, text, useReply ? reply : null, uploads!);
            return;
        }

        var reserve = useReply && !IsConversationId(channel.Id) ? FormatGameReply(reply!, string.Empty).Length : 0;

        foreach (var part in SplitForSending(_emoji.ToGame(text, Config.RelayEmotesAsUrls), reserve))
        {
            SendToGame(channel, part, useReply ? reply : null);
            useReply = false;
        }
    }

    private void SendGameCommand(string text)
    {
        var command = _emoji.ToGame(text, Config.RelayEmotesAsUrls);
        if (command.Length == 0) return;

        _ = _chat.SendCommandAsync(command);
    }

    private List<string> SplitForSending(string text, int firstReserve = 0)
    {
        var limit = ChatboxConfig.MaxMessageLength - firstReserve;

        if (text.Length <= limit) return new List<string> { text };

        if (!Config.SplitLongMessages)
            return new List<string> { text[..limit].TrimEnd() };

        var parts = new List<string>();
        var remaining = text;

        for (var max = limit; remaining.Length > max; max = ChatboxConfig.MaxMessageLength)
        {
            var take = remaining.LastIndexOfAny(new[] { ' ', '\n' }, max - 1);
            if (take < max / 2) take = max;

            var part = remaining[..take].Trim();
            if (part.Length != 0) parts.Add(part);

            remaining = remaining[take..].TrimStart();
        }

        var tail = remaining.Trim();
        if (tail.Length != 0) parts.Add(tail);

        return parts;
    }

    private void SendToGame(ChatboxChannelState channel, string text, ChatboxReplyRef? reply)
    {
        text = _emoji.ToGame(text, Config.RelayEmotesAsUrls);
        if (text.Length == 0) return;

        var body = reply != null ? FormatGameReply(reply, text) : text;

        if (IsConversationId(channel.Id))
        {
            var recipient = ConversationTargetFor(channel);
            if (string.IsNullOrEmpty(recipient))
            {
                PostSystemMessage(channel.Id, "This conversation has no recipient.");
                return;
            }

            _ = _chat.SendTellAsync(recipient, text);
            return;
        }

        if (HasExtraChat(channel.Config))
        {
            SendToExtraChat(channel, body);
            return;
        }

        if (reply != null && IsTellChannel(channel) && !IsSendTypePinned(channel.Config))
        {
            var target = ResolveTellTarget(channel, reply);
            if (string.IsNullOrEmpty(target))
            {
                PostSystemMessage(channel.Id, "Reply to a tell to choose a recipient.");
                return;
            }

            _ = _chat.SendTellAsync(target!, text);
            return;
        }

        var type = ResolveSendType(channel.Config);
        if (type == XivChatType.None)
        {
            PostSystemMessage(channel.Id, "Pick a chat channel next to the input field first.");
            return;
        }

        _ = _chat.SendAsync(type, body);
    }

    private string? ResolveTellTarget(ChatboxChannelState channel, ChatboxReplyRef? reply)
    {
        if (reply == null) return null;

        var source = reply.Seq != 0 ? channel.FindBySeq(reply.Seq) : null;

        if (source != null && source.GameChatType == XivChatType.TellOutgoing)
            return source.TellTarget.Length > 0 ? source.TellTarget : null;

        if (source != null && !string.IsNullOrEmpty(source.AuthorName))
        {
            return string.IsNullOrEmpty(source.AuthorWorld)
                ? source.AuthorName
                : $"{source.AuthorName}@{source.AuthorWorld}";
        }

        return string.IsNullOrEmpty(reply.AuthorName) ? null : reply.AuthorName;
    }

    private string FormatGameReply(ChatboxReplyRef reply, string text)
    {
        var format = string.IsNullOrWhiteSpace(Config.GameReplyFormat)
            ? "@{name} {message}"
            : Config.GameReplyFormat;

        return format
            .Replace("{name}", reply.AuthorName)
            .Replace("{excerpt}", reply.Excerpt)
            .Replace("{message}", text);
    }

}
