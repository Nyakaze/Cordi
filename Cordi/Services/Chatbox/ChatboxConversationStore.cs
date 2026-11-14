using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Configuration;
using Cordi.Core;
using Microsoft.Data.Sqlite;

namespace Cordi.Services.Chatbox;

public sealed class ChatboxConversationStore
{
    private const string MovedKey = "conversations_moved";

    private readonly ChatboxDatabase _database;
    private readonly Dictionary<string, Row> _written = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private readonly record struct Row(
        string Name, string World, bool Open, bool Pinned, long LastActivity, bool XivimImported,
        float X, float Y, float Width, float Height);

    public ChatboxConversationStore(ChatboxDatabase database)
    {
        _database = database;
        _database.Write(connection => ChatboxDatabase.Execute(connection, """
            CREATE TABLE IF NOT EXISTS conversations (
                id             TEXT    PRIMARY KEY,
                name           TEXT    NOT NULL,
                world          TEXT    NOT NULL,
                open           INTEGER NOT NULL,
                pinned         INTEGER NOT NULL,
                last_activity  INTEGER NOT NULL,
                xivim_imported INTEGER NOT NULL,
                window_x       REAL    NOT NULL,
                window_y       REAL    NOT NULL,
                window_width   REAL    NOT NULL,
                window_height  REAL    NOT NULL
            );
            """), "create conversations");
    }

    public void Attach(ConversationSettings settings)
    {
        if (IsMoved())
        {
            var loaded = Load();
            settings.Items.Clear();
            settings.Items.AddRange(loaded);
            lock (_gate)
            {
                foreach (var entry in loaded) _written[entry.Id] = Snapshot(entry);
            }
        }
        else if (!Sync(settings.Items, markMoved: true))
        {
            return;
        }

        ConfigOffload.Conversations = true;
    }

    public bool Sync(IReadOnlyList<ConversationConfig> items, bool markMoved = false)
    {
        try
        {
            var current = items.ToArray();

            lock (_gate)
            {
                var changed = new List<(string Id, Row Row)>();
                var seen = new HashSet<string>(StringComparer.Ordinal);

                foreach (var entry in current)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.Id) || !seen.Add(entry.Id)) continue;

                    var row = Snapshot(entry);
                    if (_written.TryGetValue(entry.Id, out var old) && old == row) continue;

                    changed.Add((entry.Id, row));
                }

                var removed = _written.Keys.Where(id => !seen.Contains(id)).ToList();
                if (changed.Count == 0 && removed.Count == 0 && !markMoved) return true;

                var saved = false;
                _database.Transact(connection =>
                {
                    foreach (var (id, row) in changed) Upsert(connection, id, row);
                    foreach (var id in removed) Delete(connection, id);
                    if (markMoved) MarkMoved(connection);
                    saved = true;
                }, "save conversations");

                if (!saved) return false;

                foreach (var (id, row) in changed) _written[id] = row;
                foreach (var id in removed) _written.Remove(id);
                return true;
            }
        }
        catch (Exception ex)
        {
            CordiPlugin.Plugin.LogService.Error("Chatbox", "Failed to save the conversations", ex);
            return false;
        }
    }

    private bool IsMoved() => _database.Read(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", MovedKey);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }, false, "conversations moved");

    private List<ConversationConfig> Load() => _database.Read(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, world, open, pinned, last_activity, xivim_imported,
                   window_x, window_y, window_width, window_height
            FROM conversations;
            """;

        var result = new List<ConversationConfig>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new ConversationConfig
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                World = reader.GetString(2),
                Open = reader.GetInt64(3) != 0,
                Pinned = reader.GetInt64(4) != 0,
                LastActivityTicks = reader.GetInt64(5),
                XivimImported = reader.GetInt64(6) != 0,
                WindowX = (float)reader.GetDouble(7),
                WindowY = (float)reader.GetDouble(8),
                WindowWidth = (float)reader.GetDouble(9),
                WindowHeight = (float)reader.GetDouble(10),
            });
        }

        return result;
    }, new List<ConversationConfig>(), "load conversations");

    private static Row Snapshot(ConversationConfig entry) => new(
        entry.Name ?? string.Empty, entry.World ?? string.Empty, entry.Open, entry.Pinned, entry.LastActivityTicks,
        entry.XivimImported, entry.WindowX, entry.WindowY, entry.WindowWidth, entry.WindowHeight);

    private static void Upsert(SqliteConnection connection, string id, Row row)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO conversations (id, name, world, open, pinned, last_activity, xivim_imported,
                                       window_x, window_y, window_width, window_height)
            VALUES ($id, $name, $world, $open, $pinned, $activity, $xivim, $x, $y, $w, $h)
            ON CONFLICT (id) DO UPDATE SET
                name = excluded.name, world = excluded.world, open = excluded.open, pinned = excluded.pinned,
                last_activity = excluded.last_activity, xivim_imported = excluded.xivim_imported,
                window_x = excluded.window_x, window_y = excluded.window_y,
                window_width = excluded.window_width, window_height = excluded.window_height;
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", row.Name);
        command.Parameters.AddWithValue("$world", row.World);
        command.Parameters.AddWithValue("$open", row.Open ? 1 : 0);
        command.Parameters.AddWithValue("$pinned", row.Pinned ? 1 : 0);
        command.Parameters.AddWithValue("$activity", row.LastActivity);
        command.Parameters.AddWithValue("$xivim", row.XivimImported ? 1 : 0);
        command.Parameters.AddWithValue("$x", (double)row.X);
        command.Parameters.AddWithValue("$y", (double)row.Y);
        command.Parameters.AddWithValue("$w", (double)row.Width);
        command.Parameters.AddWithValue("$h", (double)row.Height);
        command.ExecuteNonQuery();
    }

    private static void Delete(SqliteConnection connection, string id)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM conversations WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static void MarkMoved(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO meta (key, value) VALUES ($key, '1');";
        command.Parameters.AddWithValue("$key", MovedKey);
        command.ExecuteNonQuery();
    }
}
