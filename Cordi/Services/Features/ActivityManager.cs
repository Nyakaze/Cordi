using System;
using System.Threading.Tasks;
using Cordi.Configuration;
using Cordi.Core;
using Cordi.Services.Activity;
using Crovus.Events;
using Crovus.Models;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;

namespace Cordi.Services
{
    public class ActivityManager : IDisposable
    {
        private const string LogSource = "Activity";
        private const double RefreshIntervalSeconds = 1.0;

        private readonly Configuration.Configuration _config;
        private readonly CordiLogService Log;
        private readonly Domain.LocalPlayerProvider _localPlayer;
        private readonly ActivityCycler _cycler = new();
        private readonly ActivityTitleBroadcaster _broadcaster;

        private volatile DiscordPresence? _cachedPresence;
        private volatile bool _hasPendingPresenceUpdate;
        private volatile bool _isIdle = true;
        private volatile bool _disposed;

        private bool _hasLoggedPresenceReceived;
        private string _lastLoggedTitle = string.Empty;
        private DateTime _lastRefreshTick = DateTime.MinValue;
        private ActivityCandidate? _lastCandidate;

        public DiscordPresence? CurrentPresence => _cachedPresence;

        public ActivityCandidate? CurrentCandidate => _lastCandidate;

        public string CurrentTitle => _broadcaster.LastTitle;

        public string ActivityTitle { get; private set; } = string.Empty;

        public int CurrentCycleIndex => _cycler.Index;

        public ActivityManager(
            Configuration.Configuration config,
            CordiLogService log,
            Domain.LocalPlayerProvider localPlayer,
            HonorificBridge honorific)
        {
            _config = config;
            Log = log;
            _localPlayer = localPlayer;
            _broadcaster = new ActivityTitleBroadcaster(honorific);
            _localPlayer.OnLogin += HandleLogin;

            Log.Info(LogSource, "Initialized and listening for presence updates.");
        }

        public void OnFrameworkUpdate(IFramework framework)
        {
            if (_disposed) return;

            if (_hasPendingPresenceUpdate)
            {
                _hasPendingPresenceUpdate = false;
                _lastRefreshTick = DateTime.Now;
                ProcessPresence(quiet: false);
                return;
            }

            if (_isIdle && !IsCustomAlwaysOn() && string.IsNullOrEmpty(_broadcaster.LastTitle)) return;

            if ((DateTime.Now - _lastRefreshTick).TotalSeconds < RefreshIntervalSeconds) return;

            _lastRefreshTick = DateTime.Now;
            ProcessPresence(quiet: true);
        }

        public Task OnPresenceUpdated(PresenceUpdatedEvent e)
        {
            if (!_hasLoggedPresenceReceived)
            {
                Log.Info(LogSource, $"First presence update for target user {e.UserId} ('{e.User.DisplayName}').");
                _hasLoggedPresenceReceived = true;
            }

            Log.Debug(LogSource, $"Presence update for target user {e.UserId}: Status={e.Status}, Activities={e.Activities.Count}");

            foreach (var activity in e.Activities)
                Log.Debug(LogSource, $"  -> Activity: Type={activity.Type}, Name='{activity.Name}'");

            _cachedPresence = e.Presence;
            _isIdle = false;
            _hasPendingPresenceUpdate = true;

            return Task.CompletedTask;
        }

        public bool PriorityTitleExpired => _broadcaster.PriorityExpired;

        public void PushPriorityTitle(IPlayerCharacter player, string title, EmoteTitleRule rule, TimeSpan hold)
        {
            _broadcaster.BroadcastPriority(player, title, rule.PrefixTitle, rule.Color, rule.Glow,
                rule.GradientColourSet, rule.GradientAnimationStyle, hold);

            Log.Debug(LogSource, $"Emote title \"{title}\" takes over for {hold.TotalSeconds:0.#}s.");
        }

        public void ReleasePriorityTitle()
        {
            _broadcaster.ReleasePriority(_localPlayer.Character);

            if (_disposed) return;

            _lastLoggedTitle = string.Empty;
            _lastRefreshTick = DateTime.Now;

            ProcessPresence(quiet: true);
        }

        public void ForgetPresence()
        {
            if (_cachedPresence is null && _lastCandidate is null) return;

            Log.Debug(LogSource, "Dropping cached presence, the watched account changed.");

            _cachedPresence = null;
            _lastCandidate = null;
            _hasLoggedPresenceReceived = false;
            _hasPendingPresenceUpdate = true;
        }

        public void Dispose()
        {
            Log.Info(LogSource, "Disposing — unsubscribing from events.");

            _localPlayer.OnLogin -= HandleLogin;
            _disposed = true;
            _hasPendingPresenceUpdate = false;
            _isIdle = true;
        }

        private void HandleLogin(Domain.LocalPlayer player)
        {
            if (_config.ActivityConfig is not { } config) return;

            uint worldId = _localPlayer.Character?.HomeWorld.RowId ?? 0;

            if (!config.SyncCustomPreset(player.Name, worldId)) return;

            Log.Info(LogSource, $"Switched custom preset to \"{config.CustomPresets[config.ActiveCustomPreset].Name}\" for {player.Name}.");
            _config.Save();
            _hasPendingPresenceUpdate = true;
        }

        private void ProcessPresence(bool quiet)
        {
            var config = _config.ActivityConfig;

            if (config is null)
            {
                Log.Warning(LogSource, "ActivityConfig is null, clearing title.", mute: quiet);
                ClearTitle(quiet);
                return;
            }

            if (config.TargetUserId == 0 && !IsCustomAlwaysOn())
            {
                Log.Warning(LogSource, "TargetUserId is not set (0). No presence will be tracked.", mute: quiet);
                ClearTitle(quiet);
                return;
            }

            var detail = quiet ? null : Log;

            if (ActivitySelector.SelectBest(_cachedPresence, config, detail) is not { } best)
            {
                Log.Debug(LogSource, "No valid candidate found — clearing title.", mute: quiet);
                ClearTitle(quiet);
                return;
            }

            _lastCandidate = best;
            _cycler.Advance(best, detail);

            var title = ActivityTitleRenderer.Render(best.Activity, best.Config, _cycler.Index,
                config.Replacements, detail);

            if (title.Length > DiscordActivityConfig.MaxTitleLength)
            {
                Log.Debug(LogSource, $"Title truncated from {title.Length} to {DiscordActivityConfig.MaxTitleLength} chars.", mute: quiet);
                title = ActivityText.Truncate(title, DiscordActivityConfig.MaxTitleLength);
            }

            ActivityTitle = title;

            var player = _localPlayer.Character;

            if (player is null)
            {
                Log.Warning(LogSource, "No local player, cannot set the title. Is the player logged in?", mute: quiet);
                return;
            }

            if (title != _lastLoggedTitle)
            {
                _lastLoggedTitle = title;
                Log.Info(LogSource, $"Setting title: \"{title}\" (Prefix={config.PrefixTitle})");
            }

            try
            {
                _broadcaster.Broadcast(player, title, config, best.Config);
            }
            catch (Exception ex)
            {
                Log.Error(LogSource, "Failed to set title via HonorificBridge", ex);
            }
        }

        private void ClearTitle(bool quiet)
        {
            _isIdle = true;
            _lastCandidate = null;
            ActivityTitle = string.Empty;

            _cycler.Reset();
            _broadcaster.Clear(_localPlayer.Character);

            Log.Debug(LogSource, "Title cleared.", mute: quiet);
        }

        private bool IsCustomAlwaysOn()
        {
            var config = _config.ActivityConfig;

            if (config is null) return false;

            return config.EnabledTypes().Includes(ActivityType.Custom);
        }
    }
}
