using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Domain;
using Cordi.Services;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Cordi.Configuration;

namespace Cordi.Services.Features;

public class PartyService
{
    private readonly Configuration.Configuration _config;
    private readonly CordiLogService Log;
    private readonly TomestoneService _tomestone;
    private readonly RememberMeService _rememberMe;
    private readonly NotificationManager notificationService;
    private readonly PartyDiscordNotifier _discordNotifier;
    private readonly HashSet<ulong> currentPartyMembers = new();
    public const double TickIntervalSeconds = 0.5;

    public record PartyMemberInfo(string Name, string World, uint JobId)
    {
        public int? ItemLevel { get; set; }
        public RaidActivity? RaidActivity { get; set; }
        public DateTime? LastUpdated { get; set; }
    }
    private List<PartyMemberInfo> _partyMembers = new();
    public IReadOnlyList<PartyMemberInfo> PartyMembers => _partyMembers;

    private const string LogSource = "Party";

    public PartyService(
        Configuration.Configuration config,
        CordiLogService log,
        TomestoneService tomestone,
        RememberMeService rememberMe,
        NotificationManager notificationService,
        PartyDiscordNotifier discordNotifier)
    {
        _config = config;
        Log = log;
        _tomestone = tomestone;
        _rememberMe = rememberMe;
        this.notificationService = notificationService;
        _discordNotifier = discordNotifier;
    }

    public void OnFrameworkUpdate(IFramework framework)
    {
        if (!_config.Party.Enabled || Service.ObjectTable.LocalPlayer == null)
        {
            ForgetParty();
            return;
        }

        if (Service.Condition[ConditionFlag.BetweenAreas])
            return;

        var partyList = Service.PartyList;

        var newMembers = new HashSet<ulong>();
        var memberData = new Dictionary<ulong, (string Name, string World, uint JobId)>();

        if (partyList.Length > 0 && !partyList.IsAlliance)
        {
            for (int i = 0; i < partyList.Length; i++)
            {
                var member = partyList[i];
                ulong id = member.ContentId != 0 ? (ulong)member.ContentId : (ulong)member.ObjectId;
                newMembers.Add(id);

                var wName = "Unknown";
                if (member.World.RowId != 0) wName = member.World.Value.Name.ToString();
                memberData[id] = (member.Name.ToString(), wName, member.ClassJob.RowId);
            }
        }

        unsafe
        {
            var crossRealm = InfoProxyCrossRealm.Instance();
            if (crossRealm != null)
            {
                for (uint i = 0; i < 8; i++)
                {
                    var member = InfoProxyCrossRealm.GetGroupMember(i);
                    if (member == null) continue;

                    var id = (ulong)member->ContentId;
                    if (id == 0) continue;

                    newMembers.Add(id);

                    var nameBytes = new List<byte>();
                    for (int k = 0; k < 30; k++)
                    {
                        var b = member->Name[k];
                        if (b == 0) break;
                        nameBytes.Add(b);
                    }
                    var name = System.Text.Encoding.UTF8.GetString(nameBytes.ToArray());

                    var worldSheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>();
                    var worldRow = worldSheet?.GetRow((uint)member->HomeWorld);
                    var worldName = worldRow != null ? worldRow.Value.Name.ToString() : "Unknown";

                    memberData[id] = (name, worldName, member->ClassJobId);
                }
            }
        }


        if (_config.Party.ExcludeAlliance && partyList.IsAlliance)
        {
            ForgetParty();
            return;
        }

        ApplyMembers(newMembers, memberData);
    }

    private bool _seeded;

    private void ForgetParty()
    {
        _seeded = false;
        if (currentPartyMembers.Count > 0) currentPartyMembers.Clear();
        if (_partyMembers.Count > 0) _partyMembers.Clear();
    }

    internal void ApplyMembers(HashSet<ulong> newMembers, Dictionary<ulong, (string Name, string World, uint JobId)> memberData)
    {
        var announce = _seeded;
        _seeded = true;

        var joins = new List<(ulong Id, string Name, string World, uint JobId)>();
        foreach (var id in newMembers)
        {
            if (!currentPartyMembers.Contains(id))
            {
                if (memberData.TryGetValue(id, out var info))
                    joins.Add((id, info.Name, info.World, info.JobId));
            }
        }

        var leaves = new List<ulong>();
        foreach (var id in currentPartyMembers)
        {
            if (!newMembers.Contains(id))
                leaves.Add(id);
        }

        var currentList = _partyMembers;
        var newList = new List<PartyMemberInfo>();
        foreach (var id in newMembers)
        {
            if (memberData.TryGetValue(id, out var info))
            {
                var existing = currentList.FirstOrDefault(m => m.Name == info.Name && m.World == info.World);
                if (existing != null)
                {
                    if (existing.JobId != info.JobId)
                    {
                        var updated = existing with { JobId = info.JobId };
                        updated.ItemLevel = null;
                        updated.RaidActivity = null;
                        updated.LastUpdated = null;
                        newList.Add(updated);
                        _ = EnsureMemberDataFetchedAsync(updated);
                    }
                    else
                    {
                        newList.Add(existing);
                        if (existing.ItemLevel == null) _ = EnsureMemberDataFetchedAsync(existing);
                    }
                }
                else
                {
                    var @new = new PartyMemberInfo(info.Name, info.World, info.JobId);
                    newList.Add(@new);
                    _ = EnsureMemberDataFetchedAsync(@new);
                }
            }
        }
        _partyMembers = newList;

        if (announce)
        {
            foreach (var join in joins)
                Log.FireAndForget(NotifyJoin(join.Name, join.World, join.JobId, newMembers.Count), LogSource, $"Join notice for {join.Name} failed");

            foreach (var id in leaves)
                Log.FireAndForget(NotifyLeave(id, newMembers.Count), LogSource, "Leave notice failed");

            if (currentPartyMembers.Count < 8 && newMembers.Count == 8)
            {
                Log.Info(LogSource, "Party is full (8/8)");
                notificationService.Add(PopupKind.PartyFull, "Party", "The party is full (8/8)", CordiNotificationType.Success);
                if (_config.Party.NotifyFull)
                    Log.FireAndForget(SendDiscordNotificationAsync("Party Full", "The party is now full (8/8)!", 0x7289DA), LogSource, "Party full notice failed");

                if (_config.Party.AutoSendSummary)
                    Log.FireAndForget(SendPartySummary(), LogSource, "Party summary failed");
            }
        }

        foreach (var id in leaves) memberCache.Remove(id);

        currentPartyMembers.Clear();
        foreach (var id in newMembers) currentPartyMembers.Add(id);
        UpdateNameCache(memberData);
    }

    private Dictionary<ulong, (string Name, string World)> memberCache = new();

    private void UpdateNameCache(Dictionary<ulong, (string Name, string World, uint JobId)> currentData)
    {
        foreach (var kvp in currentData)
        {
            if (!memberCache.ContainsKey(kvp.Key))
            {
                memberCache[kvp.Key] = (kvp.Value.Name, kvp.Value.World);
            }
        }
    }

    private static bool IsLocalPlayer(string name, string world)
    {
        var localPlayer = Service.ObjectTable.LocalPlayer;
        return localPlayer?.Name?.TextValue is { } ownName
               && name == ownName
               && (world == "Unknown" || world == localPlayer.HomeWorld.Value.Name.ToString());
    }

    private async Task NotifyJoin(string name, string world, uint classJobId, int count)
    {
        try
        {
            var isSelf = IsLocalPlayer(name, world);
            if (!isSelf)
                notificationService.Add(PopupKind.PartyMember, "Party", $"{name}@{world} joined ({count}/8)");

            if (!_config.Party.NotifyJoin) return;

            if (!_config.Party.IncludeSelf && isSelf)
            {
                Log.Debug(LogSource, $"Skipping notification for self: {name}@{world}");
                return;
            }

            var classJobSheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>();
            var classJob = classJobSheet?.GetRow(classJobId);
            var classJobAbbr = classJob?.Abbreviation.ToString() ?? string.Empty;

            Log.Info(LogSource, $"Member joined: {name}@{world} [{classJobAbbr}] ({count}/8)");

            var message = $"**{name}@{world}** has joined the party. ({count}/8)";
            var msgId = await SendDiscordNotificationAsync("Party Join", message, 0x00FF00, Player.FromNameWorld(name, world));

            if (_config.Party.ShowGearLevel && msgId > 0)
            {
                var member = _partyMembers.FirstOrDefault(m => m.Name == name && m.World == world);
                int attempts = 0;
                while (attempts < 20 && member != null)
                {
                    bool hasILvl = member.ItemLevel != null;
                    bool needRaid = _config.Party.ShowSavageProgress;
                    bool hasRaid = member.RaidActivity != null;

                    if (hasILvl && (!needRaid || hasRaid)) break;

                    await Task.Delay(500);
                    attempts++;
                }

                if (member != null && member.ItemLevel != null)
                {
                    var updatedMessage = message + $"\nItem Level: [{classJobAbbr}] {member.ItemLevel}";

                    if (_config.Party.ShowSavageProgress)
                    {
                        updatedMessage += "\n\n**Savage Progress:**";

                        if (member.RaidActivity != null && member.RaidActivity.Encounters.Count > 0)
                        {
                            var raidLines = new List<string>();
                            foreach (var encounter in member.RaidActivity.Encounters.OrderByDescending(e => e.RaidName).Take(4))
                            {
                                var cleanName = encounter.RaidName;
                                if (encounter.ClearCount > 0)
                                    raidLines.Add($"{cleanName}: {encounter.ClearCount} clears");
                                else if (encounter.BestPercent.HasValue)
                                    raidLines.Add($"{cleanName}: {encounter.BestPercent.Value:F1}%");
                            }

                            if (raidLines.Count > 0)
                            {
                                updatedMessage += "\n• " + string.Join("\n• ", raidLines);
                            }
                            else
                            {
                                updatedMessage += "\n• No Raid Data";
                            }
                        }
                        else
                        {
                            updatedMessage += "\n• No Raid Data";
                        }
                    }

                    if (_config.RememberMe.Enabled)
                    {
                        var rememberedPlayer = _rememberMe.FindPlayer(name, world);
                        if (rememberedPlayer != null && !string.IsNullOrWhiteSpace(rememberedPlayer.Notes))
                        {
                            updatedMessage += $"\n\n**Note:** {rememberedPlayer.Notes}";
                        }
                    }

                    await UpdateDiscordNotificationAsync(msgId, "Party Join", updatedMessage, 0x00FF00, Player.FromNameWorld(name, world));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "Error in NotifyJoin", ex);
        }
    }

    private HashSet<string> _fetchingSet = new();

    private async Task EnsureMemberDataFetchedAsync(PartyMemberInfo member)
    {
        var key = $"{member.Name}@{member.World}@{member.JobId}";
        lock (_fetchingSet)
        {
            if (_fetchingSet.Contains(key)) return;
            _fetchingSet.Add(key);
        }

        try
        {
            var classJobSheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>();
            var classJob = classJobSheet?.GetRow(member.JobId);
            var classJobAbbr = classJob?.Abbreviation.ToString() ?? string.Empty;

            var memberPlayer = Player.FromNameWorld(member.Name, member.World);

            var gearInfo = await _tomestone.GetAverageItemLevelAsync(memberPlayer, classJobAbbr);
            member.ItemLevel = gearInfo.ItemLevel;
            member.LastUpdated = DateTime.Now;

            if (_config.Party.ShowSavageProgress)
            {
                member.RaidActivity = memberPlayer.LodestoneId != null
                    ? await _tomestone.GetRaidActivityAsync(memberPlayer)
                    : new RaidActivity(Array.Empty<RaidEncounter>());
            }

            if (_config.RememberMe.Enabled && memberPlayer.LodestoneId != null)
                _rememberMe.AddOrUpdatePlayer(member.Name, member.World);
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, $"Data fetch failed for {member.Name}@{member.World}", ex);
            member.ItemLevel ??= 0;
            member.RaidActivity ??= new RaidActivity(Array.Empty<RaidEncounter>());
        }
        finally
        {
            lock (_fetchingSet)
            {
                _fetchingSet.Remove(key);
            }
        }
    }

    private async Task NotifyLeave(ulong id, int count)
    {
        try
        {
            string name = "Unknown";
            string world = "Unknown";
            if (memberCache.TryGetValue(id, out var info))
            {
                name = info.Name;
                world = info.World;
                memberCache.Remove(id);
            }

            var isSelf = IsLocalPlayer(name, world);
            if (!isSelf)
                notificationService.Add(PopupKind.PartyMember, "Party", $"{name}@{world} left ({count}/8)");

            if (!_config.Party.NotifyLeave) return;

            if (!_config.Party.IncludeSelf && isSelf)
            {
                Log.Debug(LogSource, $"Skipping leave notification for self: {name}@{world}");
                return;
            }

            var message = $"**{name}@{world}** has left the party. ({count}/8)";
            Log.Info(LogSource, $"Member left: {name}@{world} ({count}/8)");
            await SendDiscordNotificationAsync("Party Leave", message, 0xFFA500, Player.FromNameWorld(name, world));
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "Error in NotifyLeave", ex);
        }
    }

    public async Task SendPartySummary()
    {
        try
        {
            var members = _partyMembers.ToList();
            if (members.Count == 0) return;

            int attempts = 0;
            while (attempts < 10 && members.Any(m => m.ItemLevel == null))
            {
                await Task.Delay(500);
                attempts++;
                members = _partyMembers.ToList();
            }

            var classJobSheet = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>();

            members = _partyMembers.ToList();

            var fields = new List<(string Name, string Value)>(members.Count);

            foreach (var member in members)
            {
                var classJob = classJobSheet?.GetRow(member.JobId);
                var jobAbbr = classJob?.Abbreviation.ToString() ?? "??";

                var iLvlText = member.ItemLevel is > 0 ? member.ItemLevel.Value.ToString() : "??";

                var raidSummary = "No Raid Data";
                if (member.RaidActivity != null && member.RaidActivity.Encounters.Count > 0)
                {
                    var raidLines = new List<string>();
                    foreach (var encounter in member.RaidActivity.Encounters.OrderByDescending(e => e.RaidName).Take(2))
                    {
                        var cleanName = CleanRaidName(encounter.RaidName);
                        if (encounter.ClearCount > 0)
                            raidLines.Add($"{cleanName}: {encounter.ClearCount}");
                        else if (encounter.BestPercent.HasValue)
                            raidLines.Add($"{cleanName}: {encounter.BestPercent.Value:F0}%");
                    }
                    if (raidLines.Count > 0) raidSummary = string.Join("\n", raidLines);
                }

                fields.Add(($"`[{jobAbbr}]` {member.Name}", $"**iLvl:** {iLvlText}\n{raidSummary}"));
            }

            await _discordNotifier.SendSummaryAsync(
                $"Party Summary ({members.Count}/8)",
                members.Count == 8 ? "The party is now full! Here is a summary:" : "Current party summary:",
                0x7289DA,
                fields,
                "Party Full Summary");

            Log.Info(LogSource, "Sent party full summary to Discord.");
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "Failed to send the party summary", ex);
        }
    }

    private async Task<ulong> SendDiscordNotificationAsync(string title, string description, int color, Player? character = null)
    {
        return await _discordNotifier.SendNotificationAsync(title, description, color, character);
    }

    private async Task UpdateDiscordNotificationAsync(ulong msgId, string title, string description, int color, Player? character = null)
    {
        await _discordNotifier.UpdateNotificationAsync(msgId, title, description, color, character);
    }

    public void DebugTriggerLeave(string name, string world)
    {
        var id = (ulong)(name + world).GetHashCode();
        memberCache[id] = (name, world);
        Log.FireAndForget(NotifyLeave(id, Math.Max(0, currentPartyMembers.Count - 1)), LogSource, "Leave notice failed");
    }
    public void DebugTriggerFull() => _ = SendPartySummary();

    private string CleanRaidName(string name)
    {
        return PartyDiscordNotifier.CleanRaidName(name);
    }
}
