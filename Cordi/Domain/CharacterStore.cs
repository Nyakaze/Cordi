using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Cordi.Configuration;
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
    public string? Notes { get; internal set; }
    public long RememberedAt { get; internal set; }
    public long PeepCount { get; internal set; }
    public long PeepLastSeen { get; internal set; }
    public long EmoteCount { get; internal set; }
    public long EmoteLastSeen { get; internal set; }
    public long TellCount { get; internal set; }
    public string? DiscordThreadId { get; internal set; }

    public string? Avatar => CustomAvatarUrl ?? AvatarUrl;

    public bool IsRemembered => RememberedAt != 0;

    public string FullName => $"{Name}@{World}";

    public string Label => World.Length == 0 ? Name : FullName;
}

public enum ActivityKind
{
    Peep = 0,
    Emote = 1,
}

public sealed record ActivityTally(DateTime Day, string Name, string World, string Emote, long Count);

public sealed class CharacterStore : IDisposable
{
    private const string FileName = "characters.db";
    private const string LegacyIdFile = "lodestone_ids.json";
    private const string ConfigBackupFile = "Config.before-characters.json";
    private const string LogSource = "Characters";
    private const int SchemaVersion = 2;

    private const string Columns =
        "name, world, lodestone_id, avatar_url, custom_avatar_url, checked_at, notes, remembered_at, " +
        "peep_count, peep_last_seen, emote_count, emote_last_seen, tell_count, discord_thread_id";

    private const string Values =
        "$name, $world, $id, $avatar, $custom, $checked, $notes, $remembered, " +
        "$peeps, $peepSeen, $emotes, $emoteSeen, $tells, $thread";

    private static readonly (string Name, string Definition)[] AddedColumns =
    {
        ("notes", "TEXT"),
        ("remembered_at", "INTEGER NOT NULL DEFAULT 0"),
        ("peep_count", "INTEGER NOT NULL DEFAULT 0"),
        ("peep_last_seen", "INTEGER NOT NULL DEFAULT 0"),
        ("emote_count", "INTEGER NOT NULL DEFAULT 0"),
        ("emote_last_seen", "INTEGER NOT NULL DEFAULT 0"),
        ("tell_count", "INTEGER NOT NULL DEFAULT 0"),
        ("discord_thread_id", "TEXT"),
    };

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
            ConfigOffload.Characters = true;
        }
        catch (Exception ex)
        {
            _log.Error(LogSource, "Failed to open the character store, character data will not be saved this session", ex);
            _connection?.Dispose();
            _connection = null;
        }
    }

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public IEnumerable<CharacterRecord> Records => _records.Select(pair => pair.Value);

    public CharacterRecord For(string name, string world) =>
        _records.GetOrAdd(Key(name, world), _ => new CharacterRecord(name, world));

    public bool TryGet(string name, string world, out CharacterRecord record) =>
        _records.TryGetValue(Key(name, world), out record!);

    public bool TryGet(string fullName, out CharacterRecord record)
    {
        var (name, world) = Split(fullName);
        return TryGet(name, world, out record);
    }

    public string? FindWorld(string name)
    {
        string? found = null;

        foreach (var record in Records)
        {
            if (record.World.Length == 0 || !string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (record.LodestoneId == null && record.AvatarUrl == null && record.CustomAvatarUrl == null) continue;
            if (found != null && !string.Equals(found, record.World, StringComparison.OrdinalIgnoreCase)) return null;

            found = record.World;
        }

        return found;
    }

    public IEnumerable<CharacterRecord> CustomAvatars() => Records.Where(r => r.CustomAvatarUrl != null);

    public IEnumerable<CharacterRecord> Threads() => Records.Where(r => r.DiscordThreadId != null);

    public CharacterRecord? FindByThread(string threadId) =>
        Records.FirstOrDefault(r => string.Equals(r.DiscordThreadId, threadId, StringComparison.Ordinal));

    public string? ThreadFor(string fullName) => TryGet(fullName, out var record) ? record.DiscordThreadId : null;

    public void SetThread(string fullName, string? threadId)
    {
        var value = string.IsNullOrWhiteSpace(threadId) ? null : threadId.Trim();
        if (Target(fullName, value != null) is { } record) Change(record, r => r.DiscordThreadId = value);
    }

    public void SetCustomAvatar(string fullName, string? url)
    {
        var value = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        if (Target(fullName, value != null) is { } record) Change(record, r => r.CustomAvatarUrl = value);
    }

    public void ApplyCustomAvatars(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        foreach (var key in before.Keys.Where(k => !after.ContainsKey(k)))
            SetCustomAvatar(key, null);

        foreach (var (key, url) in after)
        {
            if (!before.TryGetValue(key, out var old) || old != url)
                SetCustomAvatar(key, url);
        }
    }

    private CharacterRecord? Target(string fullName, bool create)
    {
        var (name, world) = Split(fullName);
        if (name.Length == 0) return null;
        if (create) return For(name, world);

        return TryGet(name, world, out var existing) ? existing : null;
    }

    public void ResetAvatar(CharacterRecord record) => Change(record, r =>
    {
        r.AvatarUrl = null;
        r.CheckedAt = 0;
    });

    public void RecordPeep(string name, string world)
    {
        if (name.Length == 0) return;

        Change(For(name, world), r =>
        {
            r.PeepCount++;
            r.PeepLastSeen = Now;
        });
        RecordActivity(ActivityKind.Peep, name, world, string.Empty);
    }

    public void RecordEmote(string name, string world, string emote = "")
    {
        if (name.Length == 0) return;

        Change(For(name, world), r =>
        {
            r.EmoteCount++;
            r.EmoteLastSeen = Now;
        });
        RecordActivity(ActivityKind.Emote, name, world, emote);
    }

    private void RecordActivity(ActivityKind kind, string name, string world, string emote)
    {
        lock (_gate)
        {
            if (_connection == null || _disposed) return;

            try
            {
                using var command = _connection.CreateCommand();
                command.CommandText =
                    "INSERT INTO activity (at, kind, name, world, emote) VALUES ($at, $kind, $name, $world, $emote);";
                command.Parameters.AddWithValue("$at", Now);
                command.Parameters.AddWithValue("$kind", (int)kind);
                command.Parameters.AddWithValue("$name", name);
                command.Parameters.AddWithValue("$world", world);
                command.Parameters.AddWithValue("$emote", emote);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                _log.Log(LogSource, CordiLogLevel.Warning, $"Failed to record the activity of {name}@{world}", ex);
            }
        }
    }

    public IReadOnlyList<ActivityTally> History(ActivityKind kind)
    {
        if (_connection == null || _disposed) return Array.Empty<ActivityTally>();

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _connection.DataSource,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT date(at / 1000, 'unixepoch', 'localtime') AS day, name, world, emote, COUNT(*)
            FROM activity WHERE kind = $kind GROUP BY day, name, world, emote;
            """;
        command.Parameters.AddWithValue("$kind", (int)kind);

        var tallies = new List<ActivityTally>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            tallies.Add(new ActivityTally(
                DateTime.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4)));
        }

        return tallies;
    }

    public void RecordTell(string fullName)
    {
        var (name, world) = Split(fullName);
        if (name.Length == 0) return;

        Change(For(name, world), r => r.TellCount++);
    }

    public void Change(CharacterRecord record, Action<CharacterRecord> change)
    {
        lock (record) change(record);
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
                command.CommandText = $"""
                    INSERT INTO characters ({Columns}) VALUES ({Values})
                    ON CONFLICT (name, world) DO UPDATE SET
                        lodestone_id = excluded.lodestone_id,
                        avatar_url = excluded.avatar_url,
                        custom_avatar_url = excluded.custom_avatar_url,
                        checked_at = excluded.checked_at,
                        notes = excluded.notes,
                        remembered_at = excluded.remembered_at,
                        peep_count = excluded.peep_count,
                        peep_last_seen = excluded.peep_last_seen,
                        emote_count = excluded.emote_count,
                        emote_last_seen = excluded.emote_last_seen,
                        tell_count = excluded.tell_count,
                        discord_thread_id = excluded.discord_thread_id;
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
        foreach (var record in Records)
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
            }
            catch (Exception ex)
            {
                _log.Log(LogSource, CordiLogLevel.Warning, "Failed to clear the character lookups", ex);
            }
        }

        _log.Info(LogSource, "Cleared the Lodestone lookups, everything else kept");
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

            CREATE TABLE IF NOT EXISTS activity (
                at    INTEGER NOT NULL,
                kind  INTEGER NOT NULL,
                name  TEXT    NOT NULL,
                world TEXT    NOT NULL,
                emote TEXT    NOT NULL
            );
            """);

        foreach (var (name, definition) in AddedColumns) AddColumnIfMissing(name, definition);

        int version;
        using (var probe = _connection!.CreateCommand())
        {
            probe.CommandText = "PRAGMA user_version;";
            version = Convert.ToInt32(probe.ExecuteScalar());
        }

        if (version < 1) MigrateLodestoneData(config, configDirectory);
        if (version < 2) MigratePlayerData(config, configDirectory);
    }

    private void MigrateLodestoneData(Configuration.Configuration config, string configDirectory)
    {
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

        using var transaction = _connection!.BeginTransaction();
        using (var insert = _connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = $"INSERT OR IGNORE INTO characters ({Columns}) VALUES ({Values});";

            foreach (var record in merged.Values)
            {
                insert.Parameters.Clear();
                Bind(insert, record);
                insert.ExecuteNonQuery();
            }
        }

        SetVersion(transaction, 1);
        transaction.Commit();

        _log.Info(LogSource,
            $"Migrated {merged.Count} characters into {FileName} " +
            $"({merged.Values.Count(r => r.LodestoneId != null)} Lodestone ids, " +
            $"{merged.Values.Count(r => r.CustomAvatarUrl != null)} custom avatars, {conflicts} conflicts)");
    }

    private void MigratePlayerData(Configuration.Configuration config, string configDirectory)
    {
        BackUpConfig(config, configDirectory);

        using var transaction = _connection!.BeginTransaction();

        var remembered = 0;
        foreach (var entry in config.RememberMe.RememberedPlayers)
        {
            if (string.IsNullOrWhiteSpace(entry.Name)) continue;

            Upsert(transaction, entry.Name, entry.World,
                "notes, remembered_at", "$a, $b",
                "notes = COALESCE(excluded.notes, notes), remembered_at = MAX(remembered_at, excluded.remembered_at)",
                string.IsNullOrWhiteSpace(entry.Notes) ? null : entry.Notes, Math.Max(1, ToUnix(entry.LastSeen)));
            remembered++;
        }

        Dictionary<string, PeeperStats> peeps, emotes;
        Dictionary<string, long> tells;
        lock (config.Stats)
        {
            peeps = new Dictionary<string, PeeperStats>(config.Stats.PeepStats);
            emotes = new Dictionary<string, PeeperStats>(config.Stats.EmoteStats);
            tells = new Dictionary<string, long>(config.Stats.TellStats);
        }

        foreach (var stats in peeps.Values)
        {
            if (string.IsNullOrWhiteSpace(stats.Name)) continue;

            Upsert(transaction, stats.Name, stats.World,
                "peep_count, peep_last_seen", "$a, $b",
                "peep_count = peep_count + excluded.peep_count, peep_last_seen = MAX(peep_last_seen, excluded.peep_last_seen)",
                stats.Count, ToUnix(stats.LastSeen));
        }

        foreach (var stats in emotes.Values)
        {
            if (string.IsNullOrWhiteSpace(stats.Name)) continue;

            Upsert(transaction, stats.Name, stats.World,
                "emote_count, emote_last_seen", "$a, $b",
                "emote_count = emote_count + excluded.emote_count, emote_last_seen = MAX(emote_last_seen, excluded.emote_last_seen)",
                stats.Count, ToUnix(stats.LastSeen));
        }

        foreach (var pair in tells)
        {
            var (name, world) = Split(pair.Key);
            if (name.Length == 0) continue;

            Upsert(transaction, name, world,
                "tell_count", "$a",
                "tell_count = tell_count + excluded.tell_count",
                pair.Value, null);
        }

        foreach (var pair in config.Chat.TellThreadMappings)
        {
            var (name, world) = Split(pair.Key);
            if (name.Length == 0 || string.IsNullOrWhiteSpace(pair.Value)) continue;

            Upsert(transaction, name, world,
                "discord_thread_id", "$a",
                "discord_thread_id = excluded.discord_thread_id",
                pair.Value.Trim(), null);
        }

        SetVersion(transaction, 2);
        transaction.Commit();

        _log.Info(LogSource,
            $"Moved player data out of the configuration into {FileName} ({remembered} remembered players, " +
            $"{peeps.Count} peeper stats, {emotes.Count} emote stats, {tells.Count} tell counts, " +
            $"{config.Chat.TellThreadMappings.Count} tell threads)");
    }

    private void BackUpConfig(Configuration.Configuration config, string configDirectory)
    {
        var backup = Path.Combine(configDirectory, ConfigBackupFile);

        try
        {
            if (File.Exists(config.ConfigFilePath) && !File.Exists(backup)) File.Copy(config.ConfigFilePath, backup);
        }
        catch (Exception ex)
        {
            _log.Log(LogSource, CordiLogLevel.Warning, $"Could not write {ConfigBackupFile}", ex);
        }
    }

    private void Upsert(SqliteTransaction transaction, string name, string world,
        string columns, string values, string update, object? a, object? b)
    {
        using var command = _connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"INSERT INTO characters (name, world, {columns}) VALUES ($name, $world, {values}) " +
            $"ON CONFLICT (name, world) DO UPDATE SET {update};";
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$world", (world ?? string.Empty).Trim());
        command.Parameters.AddWithValue("$a", a ?? DBNull.Value);
        if (values.Contains("$b")) command.Parameters.AddWithValue("$b", b ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    private void SetVersion(SqliteTransaction transaction, int version)
    {
        using var command = _connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA user_version = {version};";
        command.ExecuteNonQuery();
    }

    private void AddColumnIfMissing(string column, string definition)
    {
        using (var probe = _connection!.CreateCommand())
        {
            probe.CommandText = "SELECT COUNT(*) FROM pragma_table_info('characters') WHERE name = $column;";
            probe.Parameters.AddWithValue("$column", column);
            if (Convert.ToInt32(probe.ExecuteScalar()) > 0) return;
        }

        Execute($"ALTER TABLE characters ADD COLUMN {column} {definition};");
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
        command.CommandText = $"SELECT {Columns} FROM characters;";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var record = new CharacterRecord(reader.GetString(0), reader.GetString(1))
            {
                LodestoneId = reader.IsDBNull(2) ? null : reader.GetString(2),
                AvatarUrl = reader.IsDBNull(3) ? null : reader.GetString(3),
                CustomAvatarUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                CheckedAt = reader.GetInt64(5),
                Notes = reader.IsDBNull(6) ? null : reader.GetString(6),
                RememberedAt = reader.GetInt64(7),
                PeepCount = reader.GetInt64(8),
                PeepLastSeen = reader.GetInt64(9),
                EmoteCount = reader.GetInt64(10),
                EmoteLastSeen = reader.GetInt64(11),
                TellCount = reader.GetInt64(12),
                DiscordThreadId = reader.IsDBNull(13) ? null : reader.GetString(13),
            };

            _records[Key(record.Name, record.World)] = record;
        }

        _log.Info(LogSource, $"Loaded {_records.Count} characters");
    }

    private static long ToUnix(DateTime value)
    {
        if (value <= DateTime.MinValue.AddDays(2)) return 0;

        try
        {
            return new DateTimeOffset(value).ToUnixTimeMilliseconds();
        }
        catch (ArgumentOutOfRangeException)
        {
            return 0;
        }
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
        command.Parameters.AddWithValue("$notes", (object?)record.Notes ?? DBNull.Value);
        command.Parameters.AddWithValue("$remembered", record.RememberedAt);
        command.Parameters.AddWithValue("$peeps", record.PeepCount);
        command.Parameters.AddWithValue("$peepSeen", record.PeepLastSeen);
        command.Parameters.AddWithValue("$emotes", record.EmoteCount);
        command.Parameters.AddWithValue("$emoteSeen", record.EmoteLastSeen);
        command.Parameters.AddWithValue("$tells", record.TellCount);
        command.Parameters.AddWithValue("$thread", (object?)record.DiscordThreadId ?? DBNull.Value);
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
