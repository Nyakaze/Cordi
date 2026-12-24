using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.Text;
using Microsoft.Data.Sqlite;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxMessageStore
{
    private static readonly string WrittenByPeople =
        $"origin <> {(int)ChatboxOrigin.System} AND game_chat_type NOT IN (" +
        string.Join(", ", ChatboxSearchCategories.Default.SelectMany(ChatboxSearchCategories.TypesOf)) + ")";

    private static string Unique(string filter) =>
        "(SELECT DISTINCT author_key, author_name, author_world, timestamp / 1000 AS second, raw_content " +
        $"FROM messages WHERE {filter} AND {WrittenByPeople})";

    public ChatboxMessageStats Stats(DateTime today, int days, int top) => _database.ReadDetached(connection =>
    {
        var channels = Counts(connection,
            $"SELECT channel_id, COUNT(*) AS n FROM messages WHERE {WrittenByPeople} GROUP BY channel_id ORDER BY n DESC;");

        var total = Counts(connection, $"SELECT '', COUNT(*) FROM {Unique("1 = 1")};").Sum(c => c.Count);

        var people = Counts(connection,
            "SELECT author_name || '@' || author_world, COUNT(*) AS n FROM " +
            $"{Unique("is_self = 0 AND filtered_ad = 0 AND author_world <> ''")} " +
            $"GROUP BY author_name, author_world ORDER BY n DESC LIMIT {top};");

        var start = today.Date.AddDays(1 - days);
        var perDay = Counts(connection,
                "SELECT date(second, 'unixepoch', 'localtime') AS day, COUNT(*) FROM " +
                $"{Unique($"timestamp >= {ToUnixMs(start)}")} GROUP BY day;")
            .ToDictionary(d => d.Label, d => d.Count);

        return new ChatboxMessageStats(
            total,
            Enumerable.Range(0, days)
                .Select(i => start.AddDays(i))
                .Select(day => new StatDay(day, perDay.GetValueOrDefault(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))))
                .ToList(),
            channels.Take(top).ToList(),
            people);
    }, ChatboxMessageStats.Empty, "message stats");

    public IReadOnlyList<string> OwnCharacters() => _database.ReadDetached<IReadOnlyList<string>>(connection =>
        Counts(connection,
                "SELECT author_name || '@' || author_world, COUNT(*) FROM messages " +
                "WHERE is_self = 1 AND author_world <> '' " +
                $"AND (game_chat_type <> {(int)XivChatType.TellOutgoing} " +
                "OR (tell_target <> '' AND tell_target <> author_name || '@' || author_world)) " +
                "GROUP BY author_name, author_world;")
            .Select(o => o.Label)
            .ToList(), [], "own characters");

    private static List<StatCount> Counts(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var result = new List<StatCount>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) result.Add(new StatCount(reader.GetString(0), reader.GetInt64(1)));

        return result;
    }
}
