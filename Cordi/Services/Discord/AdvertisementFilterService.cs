using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Cordi.Domain;
using Cordi.Services.Discord.Webhooks;

namespace Cordi.Services.Discord;

public class AdvertisementFilterService
{
    private const string LogSource = "AdFilter";
    private readonly Configuration.Configuration _config;
    private readonly CordiLogService Log;
    private readonly DiscordWebhookService _webhooks;

    private readonly ConcurrentDictionary<string, List<(string Content, DateTime Timestamp, ulong MessageId, ulong ChannelId)>> _messageBuffer = new();
    private readonly ConcurrentDictionary<string, DateTime> _penaltyBox = new();
    private readonly ConcurrentDictionary<string, List<(string Content, DateTime Timestamp)>> _previewBuffer = new();

    private const int PreviewWindowSeconds = 5;
    private const int BufferSenderCap = 256;

    public AdvertisementFilterService(Configuration.Configuration config, CordiLogService log, DiscordWebhookService webhooks)
    {
        _config = config;
        Log = log;
        _webhooks = webhooks;
    }

    public bool IsAdvertisementOrPenalized(Player sender, string sanitizedContent, bool channelFilterEnabled, ulong channelId)
    {
        if (!channelFilterEnabled) return false;

        string senderKey = sender.FullName;

        if (_penaltyBox.TryGetValue(senderKey, out var releaseTime))
        {
            if (DateTime.UtcNow < releaseTime)
            {
                Log.Warning(LogSource, $"Blocked penalized user {senderKey} (until {releaseTime:HH:mm:ss})");
                return true;
            }

            _penaltyBox.TryRemove(senderKey, out _);
        }

        var cleanupTime = DateTime.UtcNow.AddSeconds(-5);
        var userMessages = _messageBuffer.GetOrAdd(senderKey, _ => new List<(string Content, DateTime Timestamp, ulong MessageId, ulong ChannelId)>());

        string combinedMessage;

        lock (userMessages)
        {
            userMessages.RemoveAll(x => x.Timestamp < cleanupTime);

            var recentContent = userMessages.Select(x => x.Content).ToList();
            recentContent.Add(sanitizedContent);
            combinedMessage = string.Join(" ", recentContent);
        }

        Sweep(_messageBuffer, cleanupTime, x => x.Timestamp);

        var isAd = Score(sanitizedContent) || (combinedMessage != sanitizedContent && Score(combinedMessage));
        if (!isAd) return false;

        Log.Warning(LogSource, $"Blocked ad from {senderKey}: {sanitizedContent.Substring(0, Math.Min(80, sanitizedContent.Length))}");

        _penaltyBox[senderKey] = DateTime.UtcNow.AddSeconds(10);

        lock (userMessages)
        {
            foreach (var (_, _, msgId, msgChannel) in userMessages)
            {
                if (msgId == 0) continue;

                Log.FireAndForget(_webhooks.DeleteMessageAsync(msgChannel, msgId), LogSource,
                    $"Failed to delete message {msgId} from {senderKey}");
                Log.Info(LogSource, $"Retroactively deleted message {msgId} from {senderKey}");
            }

            userMessages.Clear();
        }

        return true;
    }

    public bool IsAdvertisementPreview(Player sender, string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;

        var senderKey = sender.FullName;
        var cleanupTime = DateTime.UtcNow.AddSeconds(-PreviewWindowSeconds);
        var recent = _previewBuffer.GetOrAdd(senderKey, _ => new List<(string Content, DateTime Timestamp)>());

        string combined;
        lock (recent)
        {
            recent.RemoveAll(x => x.Timestamp < cleanupTime);
            var parts = recent.Select(x => x.Content).ToList();
            parts.Add(content);
            combined = string.Join(" ", parts);
            recent.Add((content, DateTime.UtcNow));
        }

        Sweep(_previewBuffer, cleanupTime, x => x.Timestamp);

        if (Score(content)) return true;

        return combined != content && Score(combined);
    }

    private static void Sweep<T>(ConcurrentDictionary<string, List<T>> buffer, DateTime cleanupTime, Func<T, DateTime> timestamp)
    {
        if (buffer.Count <= BufferSenderCap) return;

        foreach (var pair in buffer)
        {
            bool stale;
            lock (pair.Value)
            {
                pair.Value.RemoveAll(x => timestamp(x) < cleanupTime);
                stale = pair.Value.Count == 0;
            }

            if (stale) buffer.TryRemove(pair.Key, out _);
        }
    }

    private bool Score(string content) =>
        AdvertisementFilter.IsAdvertisement(content, _config.AdvertisementFilter);

    public FilterEvaluation Evaluate(string content) =>
        AdvertisementFilter.Evaluate(content, _config.AdvertisementFilter);

    public void AddMessageToBuffer(Player sender, string sanitizedContent, ulong sentMessageId, bool channelFilterEnabled, ulong channelId)
    {
        if (!channelFilterEnabled) return;

        var userMessages = _messageBuffer.GetOrAdd(sender.FullName, _ => new List<(string Content, DateTime Timestamp, ulong MessageId, ulong ChannelId)>());

        lock (userMessages)
        {
            userMessages.Add((sanitizedContent, DateTime.UtcNow, sentMessageId, channelId));
        }
    }
}
