using System;
using Cordi.Domain;
using Cordi.Services.Watchers;
using Dalamud.Game.ClientState.Objects.Types;

using Cordi.Services;

namespace Cordi.Services.Features;

public sealed class PeeperState : IWatcherAlert
{
    public PeeperState(Player player)
    {
        Player = player;
        GameObjectId = player.GameObjectId ?? 0;
    }

    public Player Player { get; }

    public readonly ulong GameObjectId;

    public string Name => Player.Name;

    public string World => Player.World;

    public string AvatarUrl => Player.AvatarUrl ?? LodestoneService.FallbackAvatar(Player);

    public ulong MessageId { get; set; }

    public DateTime StartTime;
    public DateTime LastSeen;
    public DateTime? EndTime;
    public string MyTargetName = "None";
    public bool IsLooking;
    public float Distance;
    public float DirectionAngle;
    public string? CurrentTargetName;
    public string? CurrentTargetWorld;
    public ulong CurrentTargetId;
    public bool IsPresent;
    public bool TargetedBack;

    internal long SeenTick;
    internal IGameObject? Resolved;

    public IGameObject? Live =>
        Resolved != null && Service.ObjectTable.SearchById(GameObjectId) is { } obj && obj.IsValid() ? obj : null;
}
