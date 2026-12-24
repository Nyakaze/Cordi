using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cordi.Domain;
using Cordi.Extensions;
using Cordi.Services.Chatbox;

namespace Cordi.Services;

public enum HeaderStat
{
    Messages,
    Peers,
    Emotes,
}

public sealed record StatRow(string Label, string Value);

public sealed record StatSection(string Title, IReadOnlyList<StatRow> Rows);

public sealed record HeaderStatsView(
    IReadOnlyList<StatRow> Tiles,
    IReadOnlyList<StatDay> Days,
    IReadOnlyList<StatSection> Sections,
    string EmptyHint);

public sealed class HeaderStatsService
{
    private const string LogSource = "Stats";
    private const string HistoryHint = "Fills up from now on";
    private const int ChartDays = 14;
    private const int TopCount = 5;

    private readonly Configuration.Configuration _config;
    private readonly CharacterStore _characters;
    private readonly LocalPlayerProvider _localPlayer;
    private readonly Lazy<ChatboxService> _chatbox;
    private readonly CordiLogService _log;
    private readonly ConcurrentDictionary<HeaderStat, HeaderStatsView> _views = new();
    private readonly ConcurrentDictionary<HeaderStat, byte> _loading = new();

    public HeaderStatsService(
        Configuration.Configuration config,
        CharacterStore characters,
        LocalPlayerProvider localPlayer,
        Lazy<ChatboxService> chatbox,
        CordiLogService log)
    {
        _config = config;
        _characters = characters;
        _localPlayer = localPlayer;
        _chatbox = chatbox;
        _log = log;
    }

    public HeaderStatsView? View(HeaderStat stat) => _views.GetValueOrDefault(stat);

    public async Task Open(HeaderStat stat)
    {
        if (!_loading.TryAdd(stat, 0)) return;

        try
        {
            var store = _chatbox.Value.Store;
            var channels = _chatbox.Value.ChannelNames();
            var current = _localPlayer.Current?.FullName;

            _views[stat] = await Task.Run(() => stat switch
            {
                HeaderStat.Messages => Messages(store, channels),
                HeaderStat.Peers => People(store, current, ActivityKind.Peep, r => r.PeepCount, r => r.PeepLastSeen,
                    _config.Stats.TotalPeepsTracked, "Looked at you most"),
                _ => People(store, current, ActivityKind.Emote, r => r.EmoteCount, r => r.EmoteLastSeen,
                    _config.Stats.TotalEmotesTracked, "Emoted at you most"),
            });
        }
        catch (Exception ex)
        {
            _log.Error(LogSource, $"Failed to load the {stat} stats", ex);
            _views[stat] = new HeaderStatsView([], [], [], "Could not load the stats, see Logs");
        }
        finally
        {
            _loading.TryRemove(stat, out _);
        }
    }

    private HeaderStatsView Messages(ChatboxMessageStore store, IReadOnlyDictionary<string, string> channels)
    {
        var stats = store.Stats(DateTime.Today, ChartDays, TopCount);

        return new HeaderStatsView(
            [
                new StatRow("Today", Number(stats.Days.LastOrDefault()?.Count ?? 0)),
                new StatRow("Last 7 days", Number(stats.Days.TakeLast(7).Sum(d => d.Count))),
                new StatRow("In ChatBox", Number(stats.Total)),
            ],
            stats.Total == 0 ? [] : stats.Days,
            new StatSection[]
            {
                new("Top channels", stats.TopChannels
                    .Select(c => new StatRow(channels.GetValueOrDefault(c.Label, "Deleted channel"), Number(c.Count)))
                    .ToList()),
                new("Most messages from", Rows(stats.TopPeople)),
                new("Discord", [new StatRow("Relayed, all time", Number(_config.Stats.TotalMessages))]),
            }.Where(s => s.Rows.Count > 0).ToList(),
            "No messages in ChatBox yet");
    }

    private HeaderStatsView People(ChatboxMessageStore store, string? current, ActivityKind kind,
        Func<CharacterRecord, long> count, Func<CharacterRecord, long> lastSeen, long total, string title)
    {
        var own = new HashSet<string>(store.OwnCharacters(), StringComparer.OrdinalIgnoreCase);
        if (current != null) own.Add(current);

        var counted = _characters.Records.Where(r => count(r) > 0).ToLookup(r => own.Contains(r.FullName));
        var others = counted[false].ToList();
        var ownTotal = counted[true].Sum(count);
        var today = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();
        var history = _characters.History(kind).Where(t => !own.Contains($"{t.Name}@{t.World}")).ToList();

        var sections = new List<StatSection>();

        if (kind == ActivityKind.Emote)
        {
            sections.Add(new StatSection("Top emotes", Rows(history
                .GroupBy(t => t.Emote)
                .Select(g => new StatCount(g.Key, g.Sum(t => t.Count)))
                .OrderByDescending(c => c.Count)
                .Take(TopCount))));
        }

        sections.Add(new StatSection(title, others
            .OrderByDescending(count)
            .Take(TopCount)
            .Select(r => new StatRow(r.Label, WithLastSeen(count(r), lastSeen(r))))
            .ToList()));

        if (ownTotal > 0)
            sections.Add(new StatSection("Included in the total", [new StatRow("Your own characters", Number(ownTotal))]));

        return new HeaderStatsView(
            [
                new StatRow("People today", Number(others.Count(r => lastSeen(r) >= today))),
                new StatRow("Players", Number(others.Count)),
                new StatRow("Total", Number(total)),
            ],
            history.Count == 0 ? [] : Chart(history),
            sections,
            HistoryHint);
    }

    private static List<StatDay> Chart(IReadOnlyCollection<ActivityTally> history)
    {
        var perDay = history.GroupBy(t => t.Day).ToDictionary(g => g.Key, g => g.Sum(t => t.Count));

        return Enumerable.Range(0, ChartDays)
            .Select(i => DateTime.Today.AddDays(i + 1 - ChartDays))
            .Select(day => new StatDay(day, perDay.GetValueOrDefault(day)))
            .ToList();
    }

    private static List<StatRow> Rows(IEnumerable<StatCount> counts) =>
        counts.Select(c => new StatRow(c.Label, Number(c.Count))).ToList();

    private static string WithLastSeen(long count, long lastSeen) => lastSeen <= 0
        ? Number(count)
        : $"{Number(count)}  {RelativeTime.Short(DateTimeOffset.FromUnixTimeMilliseconds(lastSeen).LocalDateTime, DateTime.Now)}";

    private static string Number(long value) => value.ToString("N0");
}
