using System;
using System.Collections.Generic;
using Cordi.Configuration;
using Dalamud.Game.Text;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxService
{
    public XivimLogImporter XivimLogs { get; private set; } = null!;

    public bool HasXivimHistory(string name, string world) => XivimLogs.HasLogFor(name, world);

    private void MaybeImportXivimHistory(ConversationConfig entry)
    {
        if (entry.XivimImported) return;
        if (!ConversationSettings.ImportXivimHistory) return;

        entry.XivimImported = true;
        var config = BuildConversationChannel(entry);

        _log.FireAndForget(System.Threading.Tasks.Task.Run(() =>
        {
            var pending = StoreXivimHistory(entry, config);
            if (pending.Count == 0) return;

            _log.FireAndForget(
                Service.Framework.RunOnFrameworkThread(() => ApplyXivimHistory(entry, pending)),
                "Chatbox", $"Failed to show imported history for {entry.Label}");
        }), "Chatbox", $"XIVInstantMessenger import failed for {entry.Label}");
    }

    public int ImportXivimHistory(ConversationConfig entry)
    {
        entry.XivimImported = true;

        var pending = StoreXivimHistory(entry, BuildConversationChannel(entry));
        if (pending.Count > 0) ApplyXivimHistory(entry, pending);
        return pending.Count;
    }

    private List<ChatboxMessage> StoreXivimHistory(ConversationConfig entry, ChatboxChannelConfig config)
    {
        var pending = new List<ChatboxMessage>();

        var path = XivimLogs.LocateLog(entry.Name, entry.World);
        if (path == null) return pending;

        var lines = XivimLogs.Read(path);
        if (lines.Count == 0) return pending;

        var known = Store.Fingerprints(entry.Id);
        foreach (var line in lines)
        {
            var message = BuildImportedMessage(entry, config, line);
            if (message == null) continue;
            if (!known.Add(ChatboxMessageStore.Fingerprint(message))) continue;

            pending.Add(message);
        }

        if (pending.Count == 0) return pending;

        var start = Math.Min(0L, Store.LowestSeq()) - pending.Count;

        for (var i = 0; i < pending.Count; i++)
            pending[i].Seq = start + i;

        Store.InsertHistory(pending);
        return pending;
    }

    private void ApplyXivimHistory(ConversationConfig entry, List<ChatboxMessage> pending)
    {
        var newest = pending[^1].Timestamp.ToUniversalTime().Ticks;
        if (newest > entry.LastActivityTicks) entry.LastActivityTicks = newest;

        RefreshImportedChannel(entry.Id);

        _log.Info(
            "Chatbox",
            $"Imported {pending.Count} message(s) for {entry.Label} from XIVInstantMessenger.");
    }

    public (int People, int Messages) ImportAllXivimHistory()
    {
        var people = 0;
        var messages = 0;

        foreach (var path in XivimLogs.FindLogFiles())
        {
            if (!XivimLogImporter.TrySplitFileName(path, out var name, out var world)) continue;

            var id = ConversationId(name, world);
            var entry = FindConversation(id);
            var created = entry == null;

            if (entry == null)
            {
                entry = new ConversationConfig { Id = id, Name = name, World = world, Open = false };
                ConversationSettings.Items.Add(entry);
            }

            entry.XivimImported = false;
            var imported = ImportXivimHistory(entry);

            if (imported == 0)
            {
                if (created) ConversationSettings.Items.Remove(entry);
                continue;
            }

            people++;
            messages += imported;
        }

        _config.Save();
        _conversationWindows.Value?.Sync();

        return (people, messages);
    }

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
