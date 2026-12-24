using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Cordi.Configuration;
using Dalamud.Game.Text;

namespace Cordi.Services.Chatbox;

public enum XivimImportOutcome
{
    Done,
    UnreadableLogs,
    BackupFailed,
    SaveFailed,
}

public sealed record XivimImportResult(XivimImportOutcome Outcome, int People = 0, int Messages = 0, int FailedLogs = 0)
{
    public bool Success => Outcome == XivimImportOutcome.Done;

    public string Summary => Outcome switch
    {
        XivimImportOutcome.BackupFailed => "The backup failed, so nothing was imported. Check your free disk space.",
        XivimImportOutcome.SaveFailed => "Saving failed, so nothing was imported. See the log for details.",
        XivimImportOutcome.UnreadableLogs => $"{Imported} {FailedLogs} log(s) or folder(s) could not be read.",
        _ => Imported,
    };

    private string Imported => Messages == 0
        ? "Nothing new to import."
        : $"Imported {Messages} message(s) across {People} conversation(s).";
}

public sealed record XivimImportProgress(int Read, int Total);

public sealed partial class ChatboxService
{
    public const string XivimBackupName = "chatbox.before-xivim.db";

    private readonly object _importGate = new();
    private Task<XivimImportResult>? _xivimImport;

    private sealed record XivimTarget(ConversationConfig Entry, ChatboxChannelConfig Channel, List<XivimLogLine> Lines);

    public XivimLogImporter XivimLogs { get; private set; } = null!;

    internal bool Disposed => _disposed;

    public XivimImportProgress? XivimProgress { get; private set; }

    public XivimImportResult? LastXivimImport { get; private set; }

    private void MaybeImportXivimHistory(ConversationConfig entry)
    {
        if (entry.XivimImported) return;
        if (!ConversationSettings.ImportXivimHistory) return;

        entry.XivimImported = true;
        var config = BuildConversationChannel(entry);

        _log.FireAndForget(Task.Run(() =>
        {
            var pending = StoreXivimHistory(entry, config);
            if (pending.Count == 0) return;

            _log.FireAndForget(
                Service.Framework.RunOnFrameworkThread(() => ApplyXivimHistory(entry, pending)),
                "Chatbox", "Failed to show imported history");
        }), "Chatbox", "XIVInstantMessenger import failed");
    }

    private List<ChatboxMessage> StoreXivimHistory(ConversationConfig entry, ChatboxChannelConfig config)
    {
        var lines = new List<XivimLogLine>();
        foreach (var path in XivimLogs.LocateLogs(entry.Name, entry.World))
        {
            XivimLogs.TryRead(path, out var read);
            lines.AddRange(read);
        }

        if (lines.Count == 0) return [];

        lock (_importGate)
        {
            var pending = NewXivimMessages(new XivimTarget(entry, config, lines));
            return InsertBeforeHistory(pending) ? pending : [];
        }
    }

    public Task<XivimImportResult> ImportAllXivimHistoryAsync()
    {
        if (_xivimImport is { IsCompleted: false } running) return running;

        XivimProgress = new XivimImportProgress(0, 0);
        return _xivimImport = Task.Run(RunXivimImport);
    }

    private async Task<XivimImportResult> RunXivimImport()
    {
        XivimImportResult result;

        try
        {
            result = await ImportAllXivimLogs().ConfigureAwait(false);
            _log.Info("Chatbox", $"XIVInstantMessenger import: {result.Summary}");
        }
        catch (Exception ex)
        {
            _log.Error("Chatbox", "The XIVInstantMessenger import failed.", ex);
            result = new XivimImportResult(XivimImportOutcome.SaveFailed);
        }

        LastXivimImport = result;
        XivimProgress = null;
        return result;
    }

    private async Task<XivimImportResult> ImportAllXivimLogs()
    {
        var people = ReadAllXivimLogs(out var failed);
        var targets = new List<XivimTarget>();

        await Service.Framework.RunOnFrameworkThread(() =>
        {
            foreach (var (id, person) in people)
            {
                var entry = FindConversation(id)
                    ?? new ConversationConfig { Id = id, Name = person.Name, World = person.World, Open = false };
                targets.Add(new XivimTarget(entry, BuildConversationChannel(entry), person.Lines));
            }
        }).ConfigureAwait(false);

        targets.RemoveAll(target => NewXivimMessages(target).Count == 0);

        var messages = 0;
        if (targets.Count > 0)
        {
            var backup = Path.Combine(Path.GetDirectoryName(Database.FilePath)!, XivimBackupName);
            if (!Database.Backup(backup)) return new XivimImportResult(XivimImportOutcome.BackupFailed, FailedLogs: failed);

            var listed = new List<ConversationConfig>();
            await Service.Framework.RunOnFrameworkThread(() => ListXivimConversations(targets, listed)).ConfigureAwait(false);

            if (!SaveXivimMessages(targets, out messages))
            {
                await Service.Framework.RunOnFrameworkThread(() => UnlistXivimConversations(listed)).ConfigureAwait(false);
                return new XivimImportResult(XivimImportOutcome.SaveFailed, FailedLogs: failed);
            }

            await Service.Framework.RunOnFrameworkThread(() => ShowXivimImport(targets)).ConfigureAwait(false);
        }

        return new XivimImportResult(
            failed > 0 ? XivimImportOutcome.UnreadableLogs : XivimImportOutcome.Done,
            targets.Count,
            messages,
            failed);
    }

    private void ListXivimConversations(List<XivimTarget> targets, List<ConversationConfig> listed)
    {
        if (_disposed) return;

        foreach (var target in targets)
        {
            TouchImported(target.Entry, target.Lines.Max(line => line.Timestamp));
            if (FindConversation(target.Entry.Id) != null) continue;

            ConversationSettings.Items.Add(target.Entry);
            listed.Add(target.Entry);
        }

        _config.Save();
    }

    private void UnlistXivimConversations(List<ConversationConfig> listed)
    {
        if (_disposed) return;

        ConversationSettings.Items.RemoveAll(entry => listed.Contains(entry) && !entry.Open);
        _config.Save();
    }

    private bool SaveXivimMessages(List<XivimTarget> targets, out int count)
    {
        count = 0;

        try
        {
            lock (_importGate)
            {
                var messages = targets.SelectMany(NewXivimMessages).ToList();
                count = messages.Count;
                return InsertBeforeHistory(messages);
            }
        }
        catch (InvalidOperationException ex)
        {
            _log.Error("Chatbox", "The XIVInstantMessenger import could not be saved.", ex);
            return false;
        }
    }

    private Dictionary<string, (string Name, string World, List<XivimLogLine> Lines)> ReadAllXivimLogs(out int failed)
    {
        var people = new Dictionary<string, (string Name, string World, List<XivimLogLine> Lines)>(StringComparer.Ordinal);
        var files = XivimLogs.FindLogFiles(out failed);

        for (var i = 0; i < files.Count; i++)
        {
            XivimProgress = new XivimImportProgress(i, files.Count);
            if (!XivimLogImporter.TrySplitFileName(files[i], out var name, out var world)) continue;

            if (!XivimLogs.TryRead(files[i], out var lines))
            {
                failed++;
                continue;
            }

            if (lines.Count == 0) continue;

            var id = ConversationId(name, world);
            if (people.TryGetValue(id, out var person)) person.Lines.AddRange(lines);
            else people[id] = (name, world, lines);
        }

        XivimProgress = new XivimImportProgress(files.Count, files.Count);
        return people;
    }

    private List<ChatboxMessage> NewXivimMessages(XivimTarget target)
    {
        var known = Store.HistoryKeys(target.Entry.Id)
            ?? throw new InvalidOperationException("The stored history could not be read.");

        return target.Lines
            .OrderBy(line => line.Timestamp)
            .Select(line => BuildImportedMessage(target.Entry, target.Channel, line))
            .OfType<ChatboxMessage>()
            .Where(message => known.Add(ChatboxMessageStore.HistoryKey(message)))
            .ToList();
    }

    private bool InsertBeforeHistory(IEnumerable<ChatboxMessage> messages)
    {
        var batch = messages.OrderBy(message => message.Timestamp).ToList();
        var lowest = Store.LowestSeq() ?? throw new InvalidOperationException("The stored history could not be read.");
        var start = Math.Min(0L, lowest) - batch.Count;

        for (var i = 0; i < batch.Count; i++)
            batch[i].Seq = start + i;

        return Store.InsertHistory(batch);
    }

    private void ShowXivimImport(List<XivimTarget> targets)
    {
        if (_disposed) return;

        foreach (var target in targets)
        {
            if (FindConversation(target.Entry.Id) is { } entry) entry.XivimImported = true;
            RefreshImportedChannel(target.Entry.Id);
        }

        _config.RequestSave();
        _conversationWindows.Value?.Sync();
    }

    private void ApplyXivimHistory(ConversationConfig entry, List<ChatboxMessage> pending)
    {
        TouchImported(entry, pending[^1].Timestamp);
        RefreshImportedChannel(entry.Id);
    }

    private static void TouchImported(ConversationConfig entry, DateTime newest) =>
        entry.LastActivityTicks = Math.Max(entry.LastActivityTicks, newest.ToUniversalTime().Ticks);

    private ChatboxMessage? BuildImportedMessage(
        ConversationConfig entry,
        ChatboxChannelConfig config,
        XivimLogLine line)
    {
        var text = line.Text.ToString();
        if (text.Length == 0) return null;

        if (line.IsSystem)
        {
            return new ChatboxMessage
            {
                ChannelId = entry.Id,
                Origin = ChatboxOrigin.System,
                Timestamp = line.Timestamp,
                AuthorName = ChatboxMessage.SystemSender,
                RawContent = text,
            };
        }

        var incoming = string.Equals(line.Label, entry.Label, StringComparison.OrdinalIgnoreCase);
        var type = incoming ? XivChatType.TellIncoming : XivChatType.TellOutgoing;

        return new ChatboxMessage
        {
            ChannelId = entry.Id,
            Origin = ChatboxOrigin.Game,
            Timestamp = line.Timestamp,
            AuthorKey = line.Label,
            AuthorName = line.Author,
            AuthorWorld = line.World,
            GameChatType = type,
            RawContent = text,
            IsSelf = !incoming,
            TellTarget = incoming ? string.Empty : entry.Label,
            AuthorColor = ColorFor(config, type),
        };
    }

    private void RefreshImportedChannel(string id)
    {
        var state = GetChannel(id);
        if (state == null) return;

        if (state.Count == 0)
        {
            Hydrate(state);
            return;
        }

        state.HasMoreHistory = true;
    }
}
