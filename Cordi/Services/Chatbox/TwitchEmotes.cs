using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Configuration;
using Cordi.Core;
using Crovus.Factory;

namespace Cordi.Services.Chatbox;

public sealed class TwitchEmotes : IDisposable
{
    public const int MaxChannels = 10;

    private const string BttvKey = "bttv";
    private const string SevenTvKey = "7tv";
    private const string CacheFileName = "twitch-emotes.json";
    private const string SearchUrl = "https://7tv.io/v3/gql";
    private const string SearchQuery =
        "query($q: String!) { users(query: $q, limit: 20) { connections { id platform username } } }";
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(10);
    private static readonly Regex DiscordFormatting = new(@"[\\\[\]*_~|`<>]", RegexOptions.Compiled);
    private static readonly Regex ChannelName = new(@"^[A-Za-z0-9_]{1,25}\z", RegexOptions.Compiled);

    private sealed class CachedList
    {
        public DateTime FetchedAt { get; set; }
        public List<TwitchEmote> Emotes { get; set; } = new();
    }

    private sealed record Snapshot(IReadOnlyList<TwitchEmoteSet> Sets, Dictionary<string, TwitchEmote> ByName);

    private readonly HttpClient _http;
    private readonly string _cachePath;
    private readonly Func<TwitchEmoteConfig> _config;
    private readonly CordiLogService _log;
    private readonly CancellationTokenSource _cancel = new();
    private readonly CancellationToken _token;
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<string, CachedList> _lists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _retryAt = new(StringComparer.Ordinal);
    private volatile Snapshot _snapshot = new([], new Dictionary<string, TwitchEmote>(StringComparer.Ordinal));
    private int _version;
    private DateTime _nextCheck;

    public TwitchEmotes(string configDirectory, Func<TwitchEmoteConfig> config, CordiLogService log, HttpMessageHandler? handler = null)
    {
        _cachePath = Path.Combine(configDirectory, CacheFileName);
        _config = config;
        _log = log;
        _token = _cancel.Token;
        _http = new HttpClient(handler ?? ChatboxEmbedCache.PublicOnlyHandler(), handler == null)
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = MaxResponseBytes,
        };

        LoadCache();
        Rebuild();
    }

    public int Version => Volatile.Read(ref _version);

    public IReadOnlyList<TwitchEmoteSet> Sets => _snapshot.Sets;

    public bool TryGet(string name, [MaybeNullWhen(false)] out TwitchEmote emote) =>
        _snapshot.ByName.TryGetValue(name, out emote);

    public List<TwitchEmote> Search(string query, int limit, bool prefix) =>
        _snapshot.Sets
            .SelectMany(set => set.Emotes)
            .Where(emote => prefix
                ? emote.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)
                : emote.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .ToList();

    public IReadOnlyList<ContentSegment> Apply(IReadOnlyList<ContentSegment> segments)
    {
        var byName = _snapshot.ByName;
        if (byName.Count == 0) return segments;

        var lookup = byName.GetAlternateLookup<ReadOnlySpan<char>>();
        List<ContentSegment>? result = null;

        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var text = segment.Text;
            var copied = 0;

            if (segment.Kind == SegmentKind.Text && (segment.Style & ChatboxMarkdown.Monospace) == 0)
            {
                var start = 0;

                while (start < text.Length)
                {
                    if (char.IsWhiteSpace(text[start]))
                    {
                        start++;
                        continue;
                    }

                    var end = start + 1;
                    while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;

                    if (lookup.TryGetValue(text.AsSpan(start, end - start), out var emote)
                        && (start > 0 || !EndsInWord(segments, index - 1))
                        && (end < text.Length || !StartsWithWord(segments, index + 1)))
                    {
                        result ??= [.. segments.Take(index)];
                        if (start > copied) result.Add(Slice(segment, copied, start));

                        result.Add(new ContentSegment
                        {
                            Kind = SegmentKind.Emote,
                            Text = emote.Name,
                            ImageUrl = emote.Url,
                            Style = segment.Style,
                            Color = segment.Color,
                        });
                        copied = end;
                    }

                    start = end;
                }
            }

            if (result == null) continue;
            if (copied == 0) result.Add(segment);
            else if (copied < text.Length) result.Add(Slice(segment, copied, text.Length));
        }

        return result ?? segments;
    }

    public string LinkForDiscord(string text)
    {
        if (!_config().ShowOnDiscord) return text;

        var segments = Apply([ContentSegment.PlainText(text)]);
        var visible = segments.Where(segment => !string.IsNullOrWhiteSpace(segment.Text)).ToList();
        if (visible is [{ Kind: SegmentKind.Emote, ImageUrl: { } single }]) return single;

        var linked = string.Concat(segments.Select(segment => segment.Kind == SegmentKind.Emote
            ? $"[{DiscordFormatting.Replace(segment.Text, @"\$0")}]({segment.ImageUrl})"
            : segment.Text));

        return linked.Length <= DiscordLimits.MessageContent ? linked : text;
    }

    private static ContentSegment Slice(ContentSegment segment, int start, int end) => new()
    {
        Kind = SegmentKind.Text,
        Text = segment.Text[start..end],
        Style = segment.Style,
        Color = segment.Color,
    };

    private static bool EndsInWord(IReadOnlyList<ContentSegment> segments, int index) =>
        index >= 0 && segments[index] is { Kind: SegmentKind.Text, Text: { Length: > 0 } text } && !char.IsWhiteSpace(text[^1]);

    private static bool StartsWithWord(IReadOnlyList<ContentSegment> segments, int index) =>
        index < segments.Count && segments[index] is { Kind: SegmentKind.Text, Text: { Length: > 0 } text } && !char.IsWhiteSpace(text[0]);

    public void Rebuild()
    {
        lock (_gate)
        {
            var config = _config();
            var hidden = new HashSet<string>(config.TextNames, StringComparer.Ordinal);
            var byName = new Dictionary<string, TwitchEmote>(StringComparer.Ordinal);
            var sets = new List<TwitchEmoteSet>();

            void Add(string key, string label, params string[] lists)
            {
                var emotes = lists
                    .SelectMany(list => _lists.TryGetValue(list, out var cached) ? cached.Emotes : [])
                    .Where(emote => !hidden.Contains(emote.Name) && byName.TryAdd(emote.Name, emote))
                    .ToList();

                if (emotes.Count > 0) sets.Add(new TwitchEmoteSet(key, label, emotes));
            }

            if (config.Enabled)
            {
                foreach (var channel in config.Channels)
                    Add(channel.TwitchId, channel.Name, ChannelKey(SevenTvKey, channel), ChannelKey(BttvKey, channel));

                if (config.SevenTv) Add(SevenTvKey, "7TV", SevenTvKey);
                if (config.Bttv) Add(BttvKey, "BTTV", BttvKey);
            }

            _snapshot = new Snapshot(sets, byName);
            Interlocked.Increment(ref _version);
        }
    }

    public void RefreshIfDue()
    {
        var now = DateTime.UtcNow;
        if (now < _nextCheck) return;

        _nextCheck = now + CheckInterval;
        _ = RefreshAsync();
    }

    public Task RefreshAsync() => Task.Run(RefreshListsAsync);

    private async Task RefreshListsAsync()
    {
        try
        {
            await _refreshing.WaitAsync(_token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            var loaded = await Task.WhenAll(DueLists().Select(LoadListAsync)).ConfigureAwait(false);
            if (!loaded.Contains(true) || _token.IsCancellationRequested) return;

            Rebuild();
            SaveCache();
        }
        finally
        {
            _refreshing.Release();
        }
    }

    public async Task<string?> AddChannelAsync(string nameOrId)
    {
        var typed = nameOrId.Trim();
        if (!ChannelName.IsMatch(typed)) return "Enter a Twitch channel name or a numeric Twitch ID.";
        if (_config().Channels.Count >= MaxChannels) return LimitReached;

        TwitchEmoteChannel? channel;

        if (TwitchEmoteLists.IsTwitchId(typed))
        {
            channel = new TwitchEmoteChannel { Name = typed, TwitchId = typed };
        }
        else
        {
            try
            {
                channel = await FindChannelAsync(typed).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!_token.IsCancellationRequested)
                    _log.Log("TwitchEmotes", CordiLogLevel.Warning, "Channel lookup on 7TV failed.", ex);

                return "Could not reach 7TV. Try again later.";
            }

            if (channel == null) return "7TV doesn't know this channel. Enter its numeric Twitch ID instead.";
        }

        lock (_gate)
        {
            var config = _config();
            if (config.Channels.Exists(existing => existing.TwitchId == channel.TwitchId)) return "This channel is already added.";
            if (config.Channels.Count >= MaxChannels) return LimitReached;

            config.Channels = [.. config.Channels, channel];
        }

        await RefreshAsync().ConfigureAwait(false);
        return null;
    }

    public void RemoveChannel(TwitchEmoteChannel channel)
    {
        lock (_gate)
        {
            var config = _config();
            config.Channels = config.Channels.Where(existing => existing.TwitchId != channel.TwitchId).ToList();

            foreach (var source in new[] { BttvKey, SevenTvKey })
            {
                _lists.Remove(ChannelKey(source, channel));
                _retryAt.Remove(ChannelKey(source, channel));
            }
        }

        Rebuild();
        SaveCache();
    }

    internal void Store(string key, IReadOnlyList<TwitchEmote> emotes)
    {
        SetList(key, emotes);
        Rebuild();
    }

    private static string LimitReached => $"You can add up to {MaxChannels} channels.";

    private static string ChannelKey(string source, TwitchEmoteChannel channel) => $"{source}:{channel.TwitchId}";

    private void SetList(string key, IReadOnlyList<TwitchEmote> emotes)
    {
        lock (_gate) _lists[key] = new CachedList { FetchedAt = DateTime.UtcNow, Emotes = emotes.ToList() };
    }

    private List<string> DueLists()
    {
        var config = _config();
        var keys = new List<string>();
        if (!config.Enabled) return keys;

        if (config.SevenTv) keys.Add(SevenTvKey);
        if (config.Bttv) keys.Add(BttvKey);

        foreach (var channel in config.Channels.Where(channel => TwitchEmoteLists.IsTwitchId(channel.TwitchId)))
        {
            keys.Add(ChannelKey(SevenTvKey, channel));
            keys.Add(ChannelKey(BttvKey, channel));
        }

        var now = DateTime.UtcNow;

        lock (_gate)
        {
            return keys.Where(key =>
                (!_lists.TryGetValue(key, out var list) || now - list.FetchedAt > Lifetime)
                && (!_retryAt.TryGetValue(key, out var retryAt) || now >= retryAt)).ToList();
        }
    }

    private async Task<bool> LoadListAsync(string key)
    {
        try
        {
            SetList(key, await FetchListAsync(key).ConfigureAwait(false));
            return true;
        }
        catch (Exception ex)
        {
            if (_token.IsCancellationRequested) return false;

            lock (_gate) _retryAt[key] = DateTime.UtcNow + RetryDelay;
            _log.Log("TwitchEmotes", CordiLogLevel.Warning, $"Could not load the emote list {key}.", ex);
            return false;
        }
    }

    private async Task<List<TwitchEmote>> FetchListAsync(string key)
    {
        var separator = key.IndexOf(':');
        var id = separator < 0 ? string.Empty : key[(separator + 1)..];
        var bttv = key.StartsWith(BttvKey, StringComparison.Ordinal);

        var url = (bttv, id.Length > 0) switch
        {
            (true, false) => "https://api.betterttv.net/3/cached/emotes/global",
            (true, true) => $"https://api.betterttv.net/3/cached/users/twitch/{id}",
            (false, false) => "https://7tv.io/v3/emote-sets/global",
            (false, true) => $"https://7tv.io/v3/users/twitch/{id}",
        };

        using var response = await _http.GetAsync(url, _token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound && id.Length > 0) return [];

        using var document = await ReadJsonAsync(response).ConfigureAwait(false);
        var root = document.RootElement;

        return (bttv, id.Length > 0) switch
        {
            (true, false) => TwitchEmoteLists.ReadBttvGlobal(root),
            (true, true) => TwitchEmoteLists.ReadBttvUser(root),
            (false, false) => TwitchEmoteLists.ReadSevenTvSet(root),
            (false, true) => TwitchEmoteLists.ReadSevenTvUser(root),
        };
    }

    private async Task<TwitchEmoteChannel?> FindChannelAsync(string name)
    {
        var body = JsonSerializer.Serialize(new { query = SearchQuery, variables = new { q = name } });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync(SearchUrl, content, _token).ConfigureAwait(false);
        using var document = await ReadJsonAsync(response).ConfigureAwait(false);

        return TwitchEmoteLists.ReadSevenTvSearch(document.RootElement, name);
    }

    private async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(_token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: _token).ConfigureAwait(false);
    }

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;

            var cache = JsonSerializer.Deserialize<Dictionary<string, CachedList?>>(File.ReadAllText(_cachePath));
            if (cache == null) return;

            foreach (var (key, list) in cache)
            {
                if (list?.Emotes == null) continue;

                _lists[key] = new CachedList
                {
                    FetchedAt = list.FetchedAt,
                    Emotes = list.Emotes.Where(TwitchEmoteLists.IsUsable).Take(TwitchEmoteLists.MaxEmotes).ToList(),
                };
            }
        }
        catch (Exception ex)
        {
            _log.Log("TwitchEmotes", CordiLogLevel.Warning, "Could not read the saved emote lists, starting empty.", ex);
        }
    }

    private void SaveCache()
    {
        try
        {
            lock (_gate)
            {
                var temp = _cachePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(_lists));
                File.Move(temp, _cachePath, true);
            }
        }
        catch (Exception ex)
        {
            _log.Log("TwitchEmotes", CordiLogLevel.Warning, "Could not save the emote lists.", ex);
        }
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _http.Dispose();
    }
}
