using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Cordi.Services;
using Cordi.Services.Chatbox;
using Microsoft.Data.Sqlite;

namespace Cordi.Domain;

public sealed class CharacterRecord
{
    internal CharacterRecord(string name, string world)
    {
        Name = name;
        World = world;
    }

    public string Name { get; }
    public string World { get; }
    public string? LodestoneId { get; internal set; }
    public string? AvatarUrl { get; internal set; }
    public string? CustomAvatarUrl { get; internal set; }
    public long CheckedAt { get; internal set; }

    public string? Avatar => CustomAvatarUrl ?? AvatarUrl;

    public string FullName => $"{Name}@{World}";
}

public sealed class CharacterStore : IDisposable
{
    private const string FileName = "characters.db";
    private const string LegacyIdFile = "lodestone_ids.json";
    private const string LogSource = "Characters";
    private const int SchemaVersion = 1;

    private readonly ConcurrentDictionary<string, CharacterRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly CordiLogService _log;
    private readonly SqliteConnection? _connection;
    private bool _disposed;

    public CharacterStore(Configuration.Configuration config, CordiLogService log, string configDirectory)
    {
        _log = log;

        try
        {
            ChatboxDatabase.EnsureNativeLoaded();
            Directory.CreateDirectory(configDirectory);

            _connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(configDirectory, FileName),
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString());

            _connection.Open();
            Execute("PRAGMA journal_mode=WAL;");
            Execute("PRAGMA synchronous=NORMAL;");
            Execute("PRAGMA busy_timeout=4000;");
            Migrate(config, configDirectory);
            Load();
        }
        catch (Exception ex)
        {
            _log.Error(LogSource, "Failed to open the character store, character data will not be saved this session", ex);
            _connection?.Dispose();
            _connection = null;
        }
    }

    public IReadOnlyCollection<CharacterRecord> Records => _records.Values.ToArray();

    public CharacterRecord For(string name, string world) =>
        _records.GetOrAdd(Key(name, world), _ => new CharacterRecord(name, world));

    public bool TryGet(string name, string world, out CharacterRecord record) =>
        _records.TryGetValue(Key(name, world), out record!);

    public string? FindWorld(string name)
    {
        string? found = null;

        foreach (var record in _records.Values)
        {
            if (record.World.Length == 0 || !string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (record.LodestoneId == null && record.AvatarUrl == null && record.CustomAvatarUrl == null) continue;
            if (found != null && !string.Equals(found, record.World, StringComparison.OrdinalIgnoreCase)) return null;

            found = record.World;
        }

        return found;
    }

    public IEnumerable<CharacterRecord> CustomAvatars() =>
        _records.Values.Where(r => r.CustomAvatarUrl != null);

    public void SetCustomAvatar(string fullName, string? url)
    {
        var (name, world) = Split(fullName);
        var record = For(name, world);
        record.CustomAvatarUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        Save(record);
    }

    public void ResetAvatar(CharacterRecord record)
    {
        record.AvatarUrl = null;
        record.CheckedAt = 0;
        Save(record);
    }

    public void Save(CharacterRecord record)
    {
        lock (_gate)
        {
            if (_connection == null || _disposed) return;

            try
            {
                using var command = _connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO characters (name, world, lodestone_id, avatar_url, custom_avatar_url, checked_at)
                    VALUES ($name, $world, $id, $avatar, $custom, $checked)
                    ON CONFLICT (name, world) DO UPDATE SET
                        lodestone_id = excluded.lodestone_id,
                        avatar_url = excluded.avatar_url,
                        custom_avatar_url = excluded.custom_avatar_url,
                        checked_at = excluded.checked_at;
                    """;
                Bind(command, record);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                _log.Log(LogSource, CordiLogLevel.Warning, $"Failed to save {record.FullName}", ex);
            }
        }
    }

    public void ClearLookups()
    {
        foreach (var record in _records.Values)
        {
            record.LodestoneId = null;
            record.AvatarUrl = null;
            record.CheckedAt = 0;
        }

        lock (_gate)
        {
            if (_connection == null || _disposed) return;

            try
            {
                Execute("UPDATE characters SET lodestone_id = NULL, avatar_url = NULL, checked_at = 0;");
                Execute("DELETE FROM characters WHERE custom_avatar_url IS NULL;");
            }
            catch (Exception ex)
            {
                _log.Log(LogSource, CordiLogLevel.Warning, "Failed to clear the character lookups", ex);
            }
        }

        _log.Info(LogSource, "Cleared the Lodestone lookups, custom avatars kept");
    }

    private void Migrate(Configuration.Configuration config, string configDirectory)
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS characters (
                name              TEXT    NOT NULL COLLATE NOCASE,
                world             TEXT    NOT NULL COLLATE NOCASE,
                lodestone_id      TEXT,
                avatar_url        TEXT,
                custom_avatar_url TEXT,
                checked_at        INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (name, world)
            ) WITHOUT ROWID;
            """);

        using (var probe = _connection!.CreateCommand())
        {
            probe.CommandText = "PRAGMA user_version;";
            if (Convert.ToInt32(probe.ExecuteScalar()) >= SchemaVersion) return;
        }

        var merged = new Dictionary<string, CharacterRecord>(StringComparer.OrdinalIgnoreCase);
        var conflicts = 0;

        void AddId(string key, string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;

            var record = Merge(merged, key);
            if (record.LodestoneId == null)
            {
                record.LodestoneId = id.Trim();
                return;
            }

            if (record.LodestoneId == id.Trim()) return;

            conflicts++;
            _log.Warning(LogSource, $"Kept Lodestone id {record.LodestoneId} for {record.FullName}, ignored {id.Trim()}");
        }

        foreach (var pair in ReadLegacyIds(Path.Combine(configDirectory, LegacyIdFile))) AddId(pair.Key, pair.Value);
        foreach (var pair in config.Lodestone.CharacterIdCache) AddId(pair.Key, pair.Value);
        foreach (var entry in config.RememberMe.RememberedPlayers) AddId($"{entry.Name}@{entry.World}", entry.LodestoneId);

        foreach (var pair in config.Chat.CustomAvatars)
        {
            if (string.IsNullOrWhiteSpace(pair.Value)) continue;
            Merge(merged, pair.Key).CustomAvatarUrl = pair.Value.Trim();
        }

        using var transaction = _connection.BeginTransaction();
        using (var insert = _connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT OR IGNORE INTO characters (name, world, lodestone_id, avatar_url, custom_avatar_url, checked_at)
                VALUES ($name, $world, $id, $avatar, $custom, $checked);
                """;

            foreach (var record in merged.Values)
            {
                insert.Parameters.Clear();
                Bind(insert, record);
                insert.ExecuteNonQuery();
            }
        }

        using (var version = _connection.CreateCommand())
        {
            version.Transaction = transaction;
            version.CommandText = $"PRAGMA user_version = {SchemaVersion};";
            version.ExecuteNonQuery();
        }

        transaction.Commit();

        _log.Info(LogSource,
            $"Migrated {merged.Count} characters into {FileName} " +
            $"({merged.Values.Count(r => r.LodestoneId != null)} Lodestone ids, " +
            $"{merged.Values.Count(r => r.CustomAvatarUrl != null)} custom avatars, {conflicts} conflicts)");
    }

    private IEnumerable<KeyValuePair<string, string>> ReadLegacyIds(string path)
    {
        if (!File.Exists(path)) return Array.Empty<KeyValuePair<string, string>>();

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (!document.RootElement.TryGetProperty("Ids", out var ids) || ids.ValueKind != JsonValueKind.Object)
                return Array.Empty<KeyValuePair<string, string>>();

            return ids.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.String)
                .Select(p => new KeyValuePair<string, string>(p.Name, p.Value.GetString()!))
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Log(LogSource, CordiLogLevel.Warning, $"Could not read {LegacyIdFile}, its ids were not migrated", ex);
            return Array.Empty<KeyValuePair<string, string>>();
        }
    }

    private void Load()
    {
        using var command = _connection!.CreateCommand();
        command.CommandText = "SELECT name, world, lodestone_id, avatar_url, custom_avatar_url, checked_at FROM characters;";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var record = new CharacterRecord(reader.GetString(0), reader.GetString(1))
            {
                LodestoneId = reader.IsDBNull(2) ? null : reader.GetString(2),
                AvatarUrl = reader.IsDBNull(3) ? null : reader.GetString(3),
                CustomAvatarUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                CheckedAt = reader.GetInt64(5),
            };

            _records[Key(record.Name, record.World)] = record;
        }

        _log.Info(LogSource, $"Loaded {_records.Count} characters");
    }

    private static (string Name, string World) Split(string fullName)
    {
        var at = fullName.IndexOf('@');
        return at < 0
            ? (fullName.Trim(), string.Empty)
            : (fullName[..at].Trim(), fullName[(at + 1)..].Trim());
    }

    private static CharacterRecord Merge(Dictionary<string, CharacterRecord> merged, string key)
    {
        var (name, world) = Split(key);
        var normalized = Key(name, world);

        if (!merged.TryGetValue(normalized, out var record))
            merged[normalized] = record = new CharacterRecord(name, world);

        return record;
    }

    private static void Bind(SqliteCommand command, CharacterRecord record)
    {
        command.Parameters.AddWithValue("$name", record.Name);
        command.Parameters.AddWithValue("$world", record.World);
        command.Parameters.AddWithValue("$id", (object?)record.LodestoneId ?? DBNull.Value);
        command.Parameters.AddWithValue("$avatar", (object?)record.AvatarUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$custom", (object?)record.CustomAvatarUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$checked", record.CheckedAt);
    }

    private void Execute(string sql)
    {
        using var command = _connection!.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string Key(string name, string world) => $"{name}@{world}";

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_connection != null) Execute("PRAGMA wal_checkpoint(TRUNCATE);");
            }
            catch (Exception ex)
            {
                _log.Log(LogSource, CordiLogLevel.Warning, "Failed to checkpoint the character store", ex);
            }

            _connection?.Dispose();
        }
    }
}
