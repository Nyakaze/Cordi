using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Cordi.Core;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;

namespace Cordi.Packets.Handler.Chat;

public readonly record struct TellRecord(
    string Name, string World, ushort WorldId, ulong ContentId, ulong AccountId, ushort Reason);

public partial class PartyFinderTells
{
    private const string LogSource = "PartyFinderTells";
    private const int ReasonOffset = 0xD2;
    private const ushort ReceivedFlag = 0x4000;
    private const ushort Inquiry = 1;
    private const ushort Answer = 2;

    private readonly Dictionary<string, TellRecord> _replies = new(StringComparer.OrdinalIgnoreCase);

    public bool Sending { get; private set; }

    [GeneratedRegex(@"^/t(?:ell)?\s+(?<target>[^@<>]+@\S+)\s+(?<message>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex TellCommand();

    public static bool TryParse(string command, out string target, out string message)
    {
        var match = TellCommand().Match(command);
        target = match.Groups["target"].Value;
        message = match.Groups["message"].Value;
        return match.Success;
    }

    public void Track()
    {
        try
        {
            foreach (var record in ReadHistory())
            {
                if ((record.Reason & ReceivedFlag) == 0) continue;

                var key = $"{record.Name}@{record.World}";
                var reason = MirrorReason(record.Reason);

                if (reason == 0 || record.ContentId == 0) _replies.Remove(key);
                else _replies[key] = record with { Reason = reason };
            }
        }
        catch (Exception ex)
        {
            CordiPlugin.Plugin?.LogService?.Error(LogSource, "Failed to read the tell history", ex);
        }
    }

    public void Clear() => _replies.Clear();

    public bool TrySend(string command, Action<string> send)
    {
        if (!TryParse(command, out var target, out var message) || message.StartsWith('/')) return false;

        Track();
        if (!_replies.TryGetValue(target, out var record)) return false;

        Sending = true;
        try
        {
            var sent = SendTo(record, () => send(message));
            CordiPlugin.Plugin?.LogService?.Debug(LogSource, $"Party Finder reply with reason {record.Reason}: {(sent ? "sent" : "refused")}");
            return sent;
        }
        finally
        {
            Sending = false;
        }
    }

    private static ushort MirrorReason(ushort stored) => (stored & 0xFF) switch
    {
        Inquiry => Answer,
        Answer => Inquiry,
        _ => 0,
    };

    protected virtual unsafe IReadOnlyList<TellRecord> ReadHistory()
    {
        var module = AcquaintanceModule.Instance();
        if (module == null) return [];

        var history = module->TellHistory;
        var count = Math.Min((int)module->NumTellHistoryEntries, history.Length);
        var records = new List<TellRecord>(count);

        for (var i = 0; i < count; i++)
        {
            fixed (AcquaintanceModule.Acquaintance* entry = &history[i])
            {
                records.Add(new TellRecord(
                    entry->Name.ToString(),
                    entry->WorldName.ToString(),
                    entry->WorldId,
                    entry->ContentId,
                    entry->AccountId,
                    *(ushort*)((byte*)entry + ReasonOffset)));
            }
        }

        return records;
    }

    protected virtual unsafe bool SendTo(TellRecord target, Action send)
    {
        var shell = RaptureShellModule.Instance();
        if (shell == null || RaptureShellModule.MemberFunctionPointers.SetContextTellTarget == null) return false;

        var channel = Utf8String.FromUtf8String(&shell->CurrentChannel);
        var tellName = Utf8String.FromUtf8String(&shell->TellName);
        var tellWorld = Utf8String.FromUtf8String(&shell->TellWorld);
        var chatType = shell->ChatType;
        var contentId = shell->ContentId;
        var accountId = shell->AccountId;
        var worldId = shell->TellWorldId;
        var reason = shell->TellReason;

        var name = Utf8String.FromString(target.Name);
        var world = Utf8String.FromString(target.World);

        try
        {
            if (!shell->SetContextTellTarget(
                    name, world, target.WorldId, target.AccountId, target.ContentId, target.Reason, false))
                return false;

            send();
            return true;
        }
        finally
        {
            shell->CurrentChannel.Copy(channel);
            shell->TellName.Copy(tellName);
            shell->TellWorld.Copy(tellWorld);
            shell->ChatType = chatType;
            shell->ContentId = contentId;
            shell->AccountId = accountId;
            shell->TellWorldId = worldId;
            shell->TellReason = reason;

            channel->Dtor(true);
            tellName->Dtor(true);
            tellWorld->Dtor(true);
            name->Dtor(true);
            world->Dtor(true);
        }
    }
}
