using System;
using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;

namespace Cordi.Services.Activity;

public sealed class RichPresenceReader
{
    private const uint AfkStatusId = 17;
    private const uint DungeonContentType = 2;
    private const int FullPartySize = 8;
    private const int LightPartySize = 4;

    private readonly record struct Zone(uint TerritoryId, string Name, string LoadingImage, int PartyMax);

    private Zone _zone;
    private (string Character, uint WorldId, string Tag) _freeCompany;

    public unsafe RichPresenceSnapshot? Read()
    {
        if (Service.ObjectTable.LocalPlayer is not { } player) return null;

        var housing = HousingManager.Instance();
        var zone = ReadZone(housing != null && housing->IsInside()
            ? HousingManager.GetOriginalHouseTerritoryTypeId()
            : Service.ClientState.TerritoryType);
        var partySize = ReadPartySize();
        var job = player.ClassJob.Value;
        var world = player.CurrentWorld.Value;
        var status = player.OnlineStatus;
        var uiState = UIState.Instance();

        return new RichPresenceSnapshot
        {
            Character = player.Name.TextValue,
            FreeCompany = ReadFreeCompany(player),
            World = world.Name.ExtractText(),
            HomeWorld = player.HomeWorld.Value.Name.ExtractText(),
            DataCenter = world.DataCenter.Value.Name.ExtractText(),
            Job = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(job.Name.ExtractText()),
            JobShort = job.Abbreviation.ExtractText(),
            JobId = player.ClassJob.RowId,
            JobIndex = job.JobIndex,
            Level = player.Level,
            Location = zone.Name,
            LoadingImage = zone.LoadingImage,
            Ward = housing == null ? 0 : housing->GetCurrentWard() + 1,
            Instance = uiState == null ? 0 : (int)uiState->PublicInstance.InstanceId,
            Status = status.ValueNullable?.Name.ExtractText() ?? "",
            Afk = status.RowId == AfkStatusId,
            InCutscene = Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]
                || Service.Condition[ConditionFlag.WatchingCutscene]
                || Service.Condition[ConditionFlag.WatchingCutscene78],
            PartySize = partySize,
            PartyMax = Math.Max(partySize, zone.PartyMax),
        };
    }

    private Zone ReadZone(uint territoryId)
    {
        if (_zone.TerritoryId == territoryId && _zone.Name != null) return _zone;

        if (Service.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId) is not { } territory)
            return _zone = new Zone(territoryId, "", "", FullPartySize);

        var duty = territory.ContentFinderCondition.ValueNullable;
        var name = duty?.Name.ExtractText() is { Length: > 0 } dutyName
            ? char.ToUpperInvariant(dutyName[0]) + dutyName[1..]
            : territory.PlaceName.ValueNullable?.Name.ExtractText() ?? "";

        return _zone = new Zone(
            territoryId,
            name,
            territory.LoadingImage.ValueNullable?.FileName.ExtractText() ?? "",
            duty?.ContentType.RowId == DungeonContentType ? LightPartySize : FullPartySize);
    }

    private string ReadFreeCompany(IPlayerCharacter player)
    {
        var character = player.Name.TextValue;
        var worldId = player.HomeWorld.RowId;
        var tag = player.CompanyTag.TextValue;
        var tagIsVisible = !Service.Condition[ConditionFlag.BoundByDuty] && player.CurrentWorld.RowId == worldId;

        if (tag.Length > 0 || tagIsVisible || _freeCompany.Character != character || _freeCompany.WorldId != worldId)
            _freeCompany = (character, worldId, tag);

        return _freeCompany.Tag;
    }

    private static unsafe int ReadPartySize()
    {
        if (Service.PartyList.Length > 0) return Service.PartyList.Length;

        var crossRealm = InfoProxyCrossRealm.Instance();
        return crossRealm != null && crossRealm->IsInCrossRealmParty
            ? InfoProxyCrossRealm.GetGroupMemberCount(crossRealm->LocalPlayerGroupIndex)
            : 0;
    }
}
