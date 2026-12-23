using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Domain;
using Crovus.Models;
using Cordi.Configuration;

namespace Cordi.Services.Discord;

public class DiscordMessageRouter
{
    private const string LogSource = "Relay";
    private const string RelayFailedTitle = "Discord reply not sent";
    private const int MaxRelayLength = 400;
    private const int MaxRehostBytes = 10 * 1024 * 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly Configuration.Configuration _config;
    private readonly CordiLogService Log;
    private readonly Emojis.EmojiTranslator _emoji;
    private readonly Packets.Handler.Chat.ChatMessenger _chat;
    private readonly Lazy<Chatbox.ChatboxService> _chatbox;
    private readonly Send.DiscordSender _sender;
    private readonly LocalPlayerProvider _localPlayer;
    private readonly CharacterStore _characters;
    private readonly NotificationManager _notifications;

    public DiscordMessageRouter(
        Configuration.Configuration config,
        CordiLogService log,
        Emojis.EmojiTranslator emoji,
        Packets.Handler.Chat.ChatMessenger chat,
        Lazy<Chatbox.ChatboxService> chatbox,
        Send.DiscordSender sender,
        LocalPlayerProvider localPlayer,
        CharacterStore characters,
        NotificationManager notifications)
    {
        _config = config;
        Log = log;
        _emoji = emoji;
        _chat = chat;
        _chatbox = chatbox;
        _sender = sender;
        _localPlayer = localPlayer;
        _characters = characters;
        _notifications = notifications;
    }

    private string ParseForGame(DiscordMessage message, bool translateEmoji)
    {
        var content = message.Content;
        _chatbox.Value.RegisterEmotes(content);

        return translateEmoji
            ? _emoji.ToGame(content, _config.Chatbox.RelayEmotesAsUrls)
            : content ?? string.Empty;
    }

    private async Task<IReadOnlyList<string>?> RehostAsync(DiscordMessage message, ulong channelId, string content)
    {
        var attachments = message.Attachments;
        if (attachments == null || attachments.Count == 0) return null;
        if (_localPlayer.Current is not { } sender) return null;

        if (attachments.Sum(attachment => (long)attachment.Size) > MaxRehostBytes)
        {
            Log.Warning(LogSource, $"Attachments of message {message.Id} are too large to re-upload, relaying the original links.");
            return null;
        }

        try
        {
            var files = new List<DiscordFile>(attachments.Count);

            foreach (var attachment in attachments)
            {
                var bytes = await Http.GetByteArrayAsync(attachment.Url);
                files.Add(DiscordFile.FromBytes(attachment.FileName, bytes, attachment.Description, attachment.ContentType));
            }

            var links = await _sender.SendFiles(channelId, content, sender, files);
            if (links.Count != files.Count) return null;

            for (var i = 0; i < links.Count; i++)
                _chatbox.Value.ImageCache.Seed(links[i], files[i].Content.ToArray());

            return links;
        }
        catch (Exception ex)
        {
            Log.Warning(LogSource, $"Could not re-upload the attachments of message {message.Id}: {ex.Message}");
            return null;
        }
    }

    private static string AppendLinks(string content, IEnumerable<string> links)
    {
        var builder = new StringBuilder(content.TrimEnd());

        foreach (var url in links)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;

            var extra = builder.Length > 0 ? url.Length + 1 : url.Length;
            if (builder.Length + extra > MaxRelayLength) break;

            if (builder.Length > 0) builder.Append(' ');
            builder.Append(url);
        }

        return builder.ToString();
    }

    public Task<bool> RouteExtraChatMessage(DiscordMessage message, ulong channelId)
    {
        var extraChatMapping = _config.Chat.ExtraChatMappings.FirstOrDefault(x => x.Value.DiscordChannelId == channelId.ToString());

        if (string.IsNullOrEmpty(extraChatMapping.Key))
            return Task.FromResult(false);

        var label = extraChatMapping.Key;
        var connection = extraChatMapping.Value;

        if (connection.ExtraChatNumber <= 0)
        {
            Log.Warning(LogSource, $"ExtraChat mapping '{label}' has no channel number configured, message not sent.");
            return Task.FromResult(false);
        }

        return RelayAsync(message, channelId, true,
            content => _chat.SendCommandAsync($"/ecl{connection.ExtraChatNumber} {content}"),
            content => $"Forwarded to ExtraChat {connection.ExtraChatNumber} ({label}): {content}",
            () => $"Failed to forward message to ExtraChat {label}");
    }

    public Task<bool> RouteStandardMessage(DiscordMessage message, ulong channelId)
    {
        var mapping = _config.Chat.Mappings.FirstOrDefault(m => m.DiscordChannelId == channelId.ToString());
        if (mapping == null) return Task.FromResult(false);

        return RelayAsync(message, channelId, mapping.TranslateEmoji,
            content => _chat.SendAsync(mapping.GameChatType, content),
            content => $"Forwarded to {mapping.GameChatType}: {content}",
            () => $"Failed to forward message to {mapping.GameChatType}");
    }

    public Task<bool> RouteTellMessage(DiscordMessage message, ulong channelId)
    {
        var tellTarget = _characters.FindByThread(channelId.ToString())?.Label;
        if (string.IsNullOrEmpty(tellTarget)) return Task.FromResult(false);

        var mapping = _config.Chat.Mappings
            .FirstOrDefault(m => m.GameChatType == Dalamud.Game.Text.XivChatType.TellIncoming);

        return RelayAsync(message, channelId, mapping?.TranslateEmoji ?? true,
            content => _chat.SendTellAsync(tellTarget, content),
            content => $"Forwarded tell reply to {tellTarget}: {content}",
            () => $"Failed to forward tell reply to {tellTarget}");
    }

    private async Task<bool> RelayAsync(DiscordMessage message, ulong channelId, bool translateEmoji,
        Func<string, Task> send, Func<string, string> succeeded, Func<string> failed)
    {
        var text = ParseForGame(message, translateEmoji);
        var hasAttachments = message.Attachments is { Count: > 0 };
        var rehosted = await RehostAsync(message, channelId, text);

        var content = !hasAttachments
            ? text
            : AppendLinks(text, rehosted ?? message.Attachments.Select(attachment => attachment.Url));

        if (string.IsNullOrWhiteSpace(content)) return false;

        if (!Service.ClientState.IsLoggedIn)
        {
            Log.Warning(LogSource, $"{failed()}: not logged in");
            _notifications.Add(PopupKind.RelayFailed, RelayFailedTitle, $"{failed()}: not logged in", CordiNotificationType.Error);
            return false;
        }

        try
        {
            await send(content);
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, failed(), ex);
            _notifications.Add(PopupKind.RelayFailed, RelayFailedTitle, $"{failed()}: {ex.Message}", CordiNotificationType.Error);
            return false;
        }

        Log.Info(LogSource, succeeded(content));
        _notifications.Add(PopupKind.RelaySent, "Discord reply sent", succeeded(content), CordiNotificationType.Success);

        if (!hasAttachments || rehosted != null) await DeleteAsync(message);
        return true;
    }

    private async Task DeleteAsync(DiscordMessage message)
    {
        try
        {
            await message.RequireContext().Services.Messages.DeleteAsync(message);
        }
        catch (Exception ex)
        {
            Log.Debug(LogSource, $"Could not delete relayed message {message.Id}: {ex.Message}");
        }
    }
}
