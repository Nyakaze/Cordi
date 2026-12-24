using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cordi.Core;
using Dalamud.Game.Text;

namespace Cordi.Services.Chatbox;

public sealed class XivimLogLine
{
    public DateTime Timestamp { get; init; }
    public string Author { get; init; } = string.Empty;
    public string World { get; init; } = string.Empty;
    public bool IsSystem { get; init; }
    public StringBuilder Text { get; } = new();

    public string Label => World.Length == 0 ? Author : $"{Author}@{World}";
}

public sealed partial class XivimLogImporter
{
    private const string PluginFolderName = "Messenger";
    private const string PluginConfigName = "DefaultConfig.json";
    private const string GroupWorld = "Eng";
    private const string SuperchannelWorld = "Super";
    private const string TimestampFormat = "yyyy.MM.dd HH:mm:ss zzz";
    private const long MaxLogBytes = 32L * 1024 * 1024;

    private readonly Configuration.Configuration _config;
    private readonly CordiLogService _log;

    public XivimLogImporter(Configuration.Configuration config, CordiLogService log)
    {
        _config = config;
        _log = log;
    }

    [GeneratedRegex(@"^\[(.+?)\] From (.+?)@(\p{L}+): (.*)$")]
    private static partial Regex MessageLine();

    [GeneratedRegex(@"^\[(.+?)\] System: (.*)$")]
    private static partial Regex SystemLine();

    public string DefaultFolder()
    {
        try
        {
            var own = CordiPlugin.PluginInterface.ConfigDirectory.Parent;
            if (own != null) return Path.Combine(own.FullName, PluginFolderName);
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", "Failed to resolve the XIVInstantMessenger log folder.", ex);
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "XIVLauncher",
            "pluginConfigs",
            PluginFolderName);
    }

    public string ResolveFolder()
    {
        var configured = _config.Chatbox.Conversations.XivimLogFolder?.Trim() ?? string.Empty;
        if (configured.Length > 0) return configured;

        return TryReadMessengerFolder(out var folder) && Directory.Exists(folder) ? folder : DefaultFolder();
    }

    private bool TryReadMessengerFolder(out string folder)
    {
        folder = string.Empty;

        var path = Path.Combine(DefaultFolder(), PluginConfigName);
        if (!File.Exists(path)) return true;

        try
        {
            using var stream = OpenShared(path);
            using var document = JsonDocument.Parse(stream);

            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("LogStorageFolder", out var value)
                && value.ValueKind == JsonValueKind.String)
                folder = value.GetString()!.Trim();

            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _log.Debug("Chatbox", $"Could not read the XIVInstantMessenger settings: {ex.GetType().Name}");
            return false;
        }
    }

    private static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private IReadOnlyList<string> SearchFolders(out int unreadable)
    {
        unreadable = TryReadMessengerFolder(out var messenger) ? 0 : 1;

        var fallback = DefaultFolder();
        var roots = new[] { _config.Chatbox.Conversations.XivimLogFolder?.Trim() ?? string.Empty, messenger, fallback }
            .Where(root => root.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                if (root != fallback) unreadable++;
                continue;
            }

            folders.Add(root);

            try
            {
                folders.AddRange(Directory.EnumerateDirectories(root));
            }
            catch (Exception ex)
            {
                unreadable++;
                _log.Error("Chatbox", $"Failed to enumerate the XIVInstantMessenger log folders: {ex.GetType().Name}");
            }
        }

        return folders;
    }

    public IReadOnlyList<string> FindLogFiles(out int unreadable)
    {
        var files = new List<string>();

        foreach (var folder in SearchFolders(out unreadable))
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(folder, "*.txt", SearchOption.TopDirectoryOnly).Where(IsTellLog));
            }
            catch (Exception ex)
            {
                unreadable++;
                _log.Error("Chatbox", $"Failed to list the XIVInstantMessenger logs: {ex.GetType().Name}");
            }
        }

        return files;
    }

    public static bool TrySplitFileName(string path, out string name, out string world)
    {
        name = string.Empty;
        world = string.Empty;

        var label = Path.GetFileNameWithoutExtension(path);
        var at = label.LastIndexOf('@');

        if (at <= 0 || at >= label.Length - 1) return false;

        name = label[..at].Trim();
        world = label[(at + 1)..].Trim();

        return name.Length > 0 && world.Length > 0;
    }

    internal static bool IsTellLog(string path) =>
        TrySplitFileName(path, out var name, out var world)
        && world is not (GroupWorld or SuperchannelWorld)
        && !Enum.TryParse<XivChatType>(name, out _);

    public IReadOnlyList<string> LocateLogs(string name, string world)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world)) return [];

        var fileName = $"{name.Trim()}@{world.Trim()}.txt";

        return SearchFolders(out _)
            .Select(folder => Path.Combine(folder, fileName))
            .Where(File.Exists)
            .ToList();
    }

    public bool TryRead(string path, out List<XivimLogLine> lines)
    {
        lines = new List<XivimLogLine>();

        try
        {
            if (new FileInfo(path).Length > MaxLogBytes)
            {
                _log.Warning("Chatbox", "Skipped an XIVInstantMessenger log that is too large to import.");
                return false;
            }

            using var stream = OpenShared(path);
            using var reader = new StreamReader(stream, Encoding.UTF8, true);

            string? raw;
            while ((raw = reader.ReadLine()) != null)
                Consume(raw, lines);

            return true;
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", $"Failed to read an XIVInstantMessenger log: {ex.GetType().Name}");
            return false;
        }
    }

    private static void Consume(string raw, List<XivimLogLine> result)
    {
        var line = raw.TrimEnd('\r');
        if (line.Length == 0) return;

        var message = MessageLine().Match(line);

        if (message.Success && TryParseTimestamp(message.Groups[1].Value, out var stamp))
        {
            var entry = new XivimLogLine
            {
                Timestamp = stamp,
                Author = message.Groups[2].Value.Trim(),
                World = message.Groups[3].Value.Trim(),
            };

            entry.Text.Append(message.Groups[4].Value);
            result.Add(entry);
            return;
        }

        var system = SystemLine().Match(line);

        if (system.Success && TryParseTimestamp(system.Groups[1].Value, out var systemStamp))
        {
            var entry = new XivimLogLine
            {
                Timestamp = systemStamp,
                Author = ChatboxMessage.SystemSender,
                IsSystem = true,
            };

            entry.Text.Append(system.Groups[2].Value);
            result.Add(entry);
            return;
        }

        if (result.Count == 0) return;

        result[^1].Text.Append('\n').Append(line);
    }

    private static bool TryParseTimestamp(string value, out DateTime timestamp)
    {
        if (DateTimeOffset.TryParseExact(
                value,
                TimestampFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            timestamp = parsed.LocalDateTime;
            return true;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
        {
            timestamp = parsed.LocalDateTime;
            return true;
        }

        timestamp = default;
        return false;
    }
}
