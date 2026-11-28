using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Cordi.Services.Discord;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Crovus.Models;
using Crovus.Events;
using Dalamud.Bindings.ImGui;
using Cordi.Configuration;
using Cordi.Core;
using Cordi.Core.Caching;
using Cordi.Domain;
using Cordi.Extensions;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Cordi.Services.Features;
using Cordi.Services.Watchers;

using Cordi.Services;

namespace Cordi.Services.Features;

public class PeeperService : IDisposable
{
    private const string Reaction = "👀";

    private readonly Configuration.Configuration _config;
    private readonly CordiLogService Log;
    private readonly CharacterStore _characters;
    private readonly DiscordEmbedFactory _embeds;
    private readonly AudioService _audio;
    private readonly VisibilityService _visibility;
    private readonly GameBlacklistService _gameBlacklist;
    private readonly Lazy<UI.Windows.PeeperWindow> _window;
    private readonly Lazy<UI.Windows.CombinedWindow> _combined;

    private readonly PeeperRegistry _registry = new();
    private readonly WatcherNotifier<PeeperState> _notifier;
    private readonly TimeSpan _minAlertInterval = TimeSpan.FromSeconds(5);
    private readonly List<PeeperState> _simulatedPeepers = new();
    private readonly HashSet<ulong> currentPeepers = new();

    private const string LogSource = "Peeper";

    public const double TickIntervalSeconds = 0.25;

    private long _tick;
    private bool configChanged;
    private DateTime _lastSaveTime = DateTime.MinValue;
    private DateTime _lastSoundPlayTime = DateTime.MinValue;

    public PeeperService(
        Configuration.Configuration config,
        CordiLogService log,
        ICacheRegistry caches,
        Cordi.Services.Discord.Send.DiscordSender discord,
        DiscordEmbedFactory embeds,
        LodestoneService lodestone,
        AudioService audio,
        VisibilityService visibility,
        Lazy<UI.Windows.PeeperWindow> window,
        Lazy<UI.Windows.CombinedWindow> combined,
        CharacterStore characters,
        GameBlacklistService gameBlacklist)
    {
        _gameBlacklist = gameBlacklist;
        _config = config;
        Log = log;
        _characters = characters;
        _embeds = embeds;
        _audio = audio;
        _visibility = visibility;
        _window = window;
        _combined = combined;

        _notifier = new WatcherNotifier<PeeperState>(
            "peeper.messages",
            Reaction,
            () => _config.Peeper.DiscordChannelId,
            BuildPeeperEmbed,
            caches,
            discord,
            lodestone);

        Service.PluginInterface.UiBuilder.Draw += DrawTargetingDots;
    }

    public PeeperSnapshot Snapshot => _registry.Snapshot;

    public VisibilityService Visibility => _visibility;

    public void AddSimulatedPeeper(string name, string world)
    {
        var id = (ulong)name.GetHashCode();

        lock (_simulatedPeepers)
        {
            if (_simulatedPeepers.Any(x => x.GameObjectId == id)) return;

            _simulatedPeepers.Add(new PeeperState(Player.FromNameWorld(name, world, id)));
        }
    }

    public void RemoveSimulatedPeeper(string name)
    {
        var id = (ulong)name.GetHashCode();

        lock (_simulatedPeepers)
        {
            _simulatedPeepers.RemoveAll(x => x.GameObjectId == id);
        }
    }

    private bool IsSurfaceOpen()
        => _window.Value.IsOpen || (_config.CombinedWindow.Enabled && _combined.Value.IsOpen);

    public unsafe void OnFrameworkUpdate(IFramework framework)
    {
        if (!_config.Peeper.Enabled) return;

        var localPlayer = Service.ObjectTable.LocalPlayer;

        if (localPlayer == null || (!IsSurfaceOpen() && !_config.Peeper.DetectWhenClosed))
        {
            currentPeepers.Clear();
            foreach (var lost in _registry.TakeLost(currentPeepers))
                UpdatePeeperStateLoss(lost);
            return;
        }

        _tick++;
        currentPeepers.Clear();

        foreach (var obj in Service.ObjectTable)
        {
            if (obj is not IPlayerCharacter player) continue;

            if (player.GameObjectId == localPlayer.GameObjectId)
            {
                if (!_config.Peeper.IncludeSelf) continue;

                var target = Service.TargetManager.Target;
                if (target != null && target.GameObjectId == localPlayer.GameObjectId)
                {
                    currentPeepers.Add(player.GameObjectId);
                    UpdatePeeperState(player);
                }

                continue;
            }

            UpdatePeeperData(player, localPlayer);

            bool inCombat = (player.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) != 0;
            if (!_config.Peeper.LogCombat && inCombat) continue;

            bool isParty = (player.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.PartyMember) != 0;
            bool isAlliance = (player.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.AllianceMember) != 0;

            if (!_config.Peeper.LogParty && isParty) continue;
            if (!_config.Peeper.LogAlliance && isAlliance) continue;

            var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
            var targetId = character != null ? (ulong)character->TargetId : player.TargetObjectId;

            if (targetId == localPlayer.GameObjectId)
            {
                currentPeepers.Add(player.GameObjectId);
                UpdatePeeperState(player);
            }
        }

        lock (_simulatedPeepers)
        {
            foreach (var sim in _simulatedPeepers)
            {
                currentPeepers.Add(sim.GameObjectId);
                UpdatePeeperState(sim.Player);
            }
        }

        foreach (var lost in _registry.TakeLost(currentPeepers))
            UpdatePeeperStateLoss(lost);

        _registry.EndTick(_tick);

        if (configChanged && (DateTime.Now - _lastSaveTime).TotalSeconds > 10)
        {
            _config.Save();
            configChanged = false;
            _lastSaveTime = DateTime.Now;
        }
    }

    private void UpdatePeeperState(IPlayerCharacter player)
    {
        _visibility.Unhide(player);

        if (_registry.TryGetActive(player.GameObjectId, out var state))
        {
            Refresh(state);
            return;
        }

        Track(Player.FromGameObject(player));
    }

    private void UpdatePeeperState(Player player)
    {
        if (_registry.TryGetActive(player.GameObjectId ?? 0, out var state))
        {
            Refresh(state);
            return;
        }

        Track(player);
    }

    private void Refresh(PeeperState state)
    {
        var now = DateTime.Now;
        state.LastSeen = now;

        if (state.IsLooking) return;

        state.IsLooking = true;
        state.StartTime = now;
        state.EndTime = null;
        state.TargetedBack = false;
        state.MyTargetName = GetLocalPlayerTargetName();

        Log.FireAndForget(
            SendAlert(state),
            LogSource,
            $"Failed to send the peeper alert for {state.Player.FullName}");
    }

    private void Track(Player player)
    {
        var now = DateTime.Now;
        var id = player.GameObjectId ?? 0;

        var previous = _registry.TakeFromHistory(id, player.Name, player.World);

        var skipNotifications = false;
        if (previous != null && _config.Peeper.SkipRepeatedNotifications)
        {
            var timeSinceLost = now - (previous.EndTime ?? DateTime.MinValue);
            if (timeSinceLost.TotalSeconds < _config.Peeper.RepeatedNotificationsCooldown)
            {
                skipNotifications = true;
                Log.Info(LogSource, $"Skipping notifications for {player.FullName} (cooldown: {timeSinceLost.TotalSeconds:F1}s < {_config.Peeper.RepeatedNotificationsCooldown}s)");
            }
        }

        var state = new PeeperState(player)
        {
            StartTime = now,
            LastSeen = now,
            IsLooking = true,
            TargetedBack = false,
        };

        if (previous != null && skipNotifications) state.MessageId = previous.MessageId;

        state.MyTargetName = GetLocalPlayerTargetName();

        _registry.Add(state);
        Log.Info(LogSource, $"Peeper detected: {player.FullName}");

        Log.FireAndForget(
            SendAlert(state, skipNotifications),
            LogSource,
            $"Failed to send the peeper alert for {player.FullName}");

        _config.Stats.IncrementPeepsTracked();
        _characters.RecordPeep(player.Name, player.World);
    }

    private void UpdatePeeperStateLoss(PeeperState state)
    {
        var duration = (DateTime.Now - state.StartTime).TotalSeconds;
        Log.Info(LogSource, $"Peeper left: {state.Player.FullName} (duration: {duration:F1}s)");

        state.IsLooking = false;
        state.EndTime = DateTime.Now;
        state.MyTargetName = GetLocalPlayerTargetName();

        _registry.Retire(state);

        Log.FireAndForget(
            _notifier.EditAsync(state),
            LogSource,
            $"Failed to update the peeper alert for {state.Player.FullName}");
    }

    private DiscordEmbed BuildPeeperEmbed(PeeperState state, string? lodestoneId)
    {
        var nameLink = !string.IsNullOrEmpty(lodestoneId)
            ? $"[{state.Player.FullName}](https://na.finalfantasyxiv.com/lodestone/character/{lodestoneId}/)"
            : state.Player.FullName;

        var color = state.IsLooking ? 0xE74C3C : 0x2ECC71;
        var title = state.IsLooking ? "Peeper Detected!" : "Peeper Left!";
        var description = state.IsLooking
            ? $"**{nameLink}** is looking at you!"
            : $"**{nameLink}** was looking at you.";

        var footerText = state.IsLooking
            ? $"Started looking at {state.StartTime:HH:mm:ss}"
            : $"Looked away at {DateTime.Now:HH:mm:ss} (Duration: {((state.EndTime ?? DateTime.Now) - state.StartTime).TotalSeconds:F1}s)";

        var embedBuilder = _embeds.CreateEmbedBuilder(
            title,
            description,
            color,
            state.AvatarUrl,
            footerText
        );

        if (state.IsLooking)
        {
            embedBuilder.AddField("Distance", $"{state.Distance:F1}m", true);
        }
        else
        {
            var duration = (state.EndTime ?? DateTime.Now) - state.StartTime;
            embedBuilder.AddField("Duration", $"{duration.TotalSeconds:F1}s", true);
        }

        embedBuilder.AddField("Your Target", state.MyTargetName, true);

        if (state.TargetedBack)
        {
            embedBuilder.AddField("Status", "You targeted them back!", false);
        }

        return embedBuilder.Build();
    }

    private async Task UpdateEmbedTargetedBack(PeeperState state)
    {
        if (state.MessageId == 0) return;

        state.TargetedBack = true;
        state.MyTargetName = await Service.Framework.RunOnFrameworkThread(GetLocalPlayerTargetName);

        await _notifier.EditAsync(state);
    }

    private async Task SendAlert(PeeperState state, bool skipNotifications = false)
    {
        var blacklistEntry = BlacklistEntries.Find(_config.Peeper.Blacklist, state.Name, state.World);

        if (_config.Peeper.SoundEnabled && !skipNotifications && (blacklistEntry == null || !blacklistEntry.DisableSound))
        {
            PlaySound();
        }

        if (!_config.Peeper.DiscordEnabled) return;
        if (blacklistEntry?.DisableDiscord == true) return;

        if (skipNotifications)
        {
            await _notifier.EditAsync(state);
            return;
        }

        if (_config.Peeper.DisableDiscordInCombat &&
            Service.ObjectTable.LocalPlayer != null &&
            (Service.ObjectTable.LocalPlayer.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) != 0)
            return;
        if (_config.Peeper.DisableDiscordInPvP && Service.ClientState.IsPvP)
            return;

        var hadMessage = state.MessageId != 0;

        await _notifier.PublishAsync(state);

        if (state.MessageId == 0) return;
        if (!hadMessage) configChanged = true;

        if (state.IsLooking) return;

        state.MyTargetName = await Service.Framework.RunOnFrameworkThread(GetLocalPlayerTargetName);

        await _notifier.EditAsync(state);
    }

    private void PlaySound()
    {
        if (!_config.Peeper.SoundEnabled) return;

        if (_config.Peeper.DisableSoundInCombat &&
            Service.ObjectTable.LocalPlayer != null &&
            (Service.ObjectTable.LocalPlayer.StatusFlags & Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) != 0)
            return;
        if (_config.Peeper.DisableSoundInPvP && Service.ClientState.IsPvP)
            return;
        if ((DateTime.Now - _lastSoundPlayTime) < _minAlertInterval) return;

        _audio.Play(_config.Peeper.SoundPath, _config.Peeper.SoundVolume);
        _lastSoundPlayTime = DateTime.Now;
    }

    public Task OnDiscordReactionAdded(ReactionAddedEvent e)
    {
        if (!_notifier.Matches(e)) return Task.CompletedTask;

        var peeper = _notifier.Messages.TryGet(e.MessageId, out var cachedPeeper)
            ? cachedPeeper
            : _registry.FindByMessageId(e.MessageId);

        if (peeper == null)
        {
            Log.Warning(LogSource, $"No peeper state found for message {e.MessageId} (cache size: {_notifier.Messages.Count})");
            return Task.CompletedTask;
        }

        return Service.Framework.RunOnFrameworkThread(() =>
        {
            var target = Reveal(peeper);

            if (target == null)
            {
                Log.Warning(LogSource, $"Target not found in object table: {peeper.Player.FullName}");
                return;
            }

            Service.TargetManager.Target = target;
            Log.Info(LogSource, $"Targeted via reaction: {target.Name} (ID: {target.GameObjectId:X})");

            Log.FireAndForget(
                UpdateEmbedTargetedBack(peeper),
                LogSource,
                $"Failed to update the peeper embed for {peeper.Player.FullName}");
        });
    }

    private unsafe void UpdatePeeperData(IPlayerCharacter player, IPlayerCharacter localPlayer)
    {
        var state = _registry.FindTracked(player);

        if (state == null) return;

        state.SeenTick = _tick;
        state.Resolved = player;

        state.Distance = Vector3.Distance(localPlayer.Position, player.Position);

        var dx = player.Position.X - localPlayer.Position.X;
        var dz = player.Position.Z - localPlayer.Position.Z;
        var camRot = GetCameraRotation();
        var worldAngle = MathF.Atan2(dx, dz);
        var relative = worldAngle - (camRot + MathF.PI);
        while (relative > MathF.PI) relative -= 2 * MathF.PI;
        while (relative < -MathF.PI) relative += 2 * MathF.PI;
        state.DirectionAngle = -relative;

        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        var targetId = character != null ? (ulong)character->TargetId : player.TargetObjectId;

        if (targetId != 0)
        {
            var targetObject = Service.ObjectTable.SearchById(targetId);

            state.CurrentTargetId = targetId;
            state.CurrentTargetName = targetObject?.Name.TextValue;
            state.CurrentTargetWorld = targetObject is IPlayerCharacter targetPlayer
                ? targetPlayer.HomeWorld.Value.Name.ExtractText()
                : null;
        }
        else
        {
            state.CurrentTargetId = 0;
            state.CurrentTargetName = null;
            state.CurrentTargetWorld = null;
        }
    }

    private static unsafe float GetCameraRotation()
    {
        var cm = CameraManager.Instance();
        if (cm != null && cm->Camera != null)
            return cm->Camera->DirH;
        return 0f;
    }

    private string GetLocalPlayerTargetName()
    {
        var target = Service.TargetManager.Target;
        if (target == null) return "None";

        if (target is IPlayerCharacter pc)
        {
            return $"{pc.Name}@{pc.HomeWorld.Value.Name}";
        }

        return target.Name.ToString();
    }

    public IGameObject? Find(PeeperState peeper) =>
        peeper.Live
        ?? Service.ObjectTable.SearchById(peeper.GameObjectId)
        ?? Service.ObjectTable.FindPlayerByName(peeper.Name, peeper.World);

    public IGameObject? Reveal(PeeperState peeper) => Unhide(Find(peeper));

    public IGameObject? RevealTarget(PeeperState peeper) =>
        peeper.CurrentTargetId == 0 ? null : Unhide(Service.ObjectTable.SearchById(peeper.CurrentTargetId));

    private IGameObject? Unhide(IGameObject? obj)
    {
        if (obj is IPlayerCharacter pc) _visibility.Unhide(pc);
        return obj;
    }

    public bool Target(PeeperState peeper, bool focus = false) => SetTarget(Reveal(peeper), focus);

    public bool TargetPeepersTarget(PeeperState peeper, bool focus = false) => SetTarget(RevealTarget(peeper), focus);

    private static bool SetTarget(IGameObject? obj, bool focus)
    {
        if (obj == null) return false;

        if (focus) Service.TargetManager.FocusTarget = obj;
        else Service.TargetManager.Target = obj;

        return true;
    }

    public bool IsBlacklisted(PeeperState peeper) =>
        BlacklistEntries.Find(_config.Peeper.Blacklist, peeper.Name, peeper.World) != null;

    public void Blacklist(PeeperState peeper)
    {
        if (IsBlacklisted(peeper)) return;

        _config.Peeper.Blacklist.Add(new PeeperBlacklistEntry
        {
            Name = peeper.Name,
            World = peeper.World,
            DisableSound = true,
            DisableDiscord = true,
        });
        _config.Save();
        _gameBlacklist.Add(peeper.Name, peeper.World);
    }

    public Task<bool> TargetPlayer(string name, string? world = null)
        => Service.Framework.RunOnFrameworkThread(() =>
        {
            try
            {
                var target = Service.ObjectTable.FindPlayerByName(name, world);

                if (target == null)
                {
                    Log.Warning(LogSource, $"Could not find {name}{(string.IsNullOrEmpty(world) ? "" : "@" + world)}");
                    return false;
                }

                _visibility.Unhide(target);
                Service.TargetManager.Target = target;
                Log.Info(LogSource, $"Targeted: {target.Name}");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(LogSource, "Error while targeting player", ex);
                return false;
            }
        });

    private unsafe void DrawTargetingDots()
    {
        var config = _config.Peeper;
        if (!config.ShowTargetingDot || !config.Enabled) return;

        var active = _registry.Snapshot.Active;
        if (active.Count == 0) return;

        var drawList = ImGui.GetForegroundDrawList();
        var dotColor = ImGui.GetColorU32(config.TargetingDotColor);
        var radius = config.TargetingDotSize;
        var yOffset = config.TargetingDotYOffset;

        foreach (var peeper in active)
        {
            if (peeper.Live is not { } obj) continue;

            var worldPos = obj.Position;
            var gameObj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)obj.Address;
            worldPos.Y += gameObj->NameplateOffset.Y + yOffset;

            if (!Service.GameGui.WorldToScreen(worldPos, out var screenPos)) continue;

            drawList.AddCircleFilled(screenPos, radius, dotColor);
        }
    }

    public void Dispose()
    {
        if (configChanged)
        {
            _config.Save();
        }

        Service.PluginInterface.UiBuilder.Draw -= DrawTargetingDots;
    }
}
