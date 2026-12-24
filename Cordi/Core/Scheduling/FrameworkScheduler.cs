using System;
using System.Diagnostics;
using Cordi.Domain;
using Cordi.Services;
using Cordi.Services.Activity;
using Cordi.Services.Discord.Presence;
using Cordi.Services.Features;
using Dalamud.Plugin.Services;

namespace Cordi.Core.Scheduling;

public class FrameworkScheduler(
    CordiLogService log,
    CordiPlugin plugin,
    LocalPlayerProvider localPlayer,
    DiscordPresenceWatcher presence,
    ActivityManager activity,
    RichPresenceService richPresence,
    PartyService party,
    PeeperService peeper) : IDisposable
{
    private const string LogSource = "FrameworkScheduler";

    private readonly Stopwatch _partyClock = Stopwatch.StartNew();
    private readonly Stopwatch _peeperClock = Stopwatch.StartNew();
    private bool _bound;
    private bool _disposed;

    public void Bind()
    {
        if (_bound) return;
        Service.Framework.Update += OnUpdate;
        _bound = true;
    }

    private void OnUpdate(IFramework framework)
    {
        if (_disposed) return;

        Run("Activity", () =>
        {
            presence.Sync();
            activity.OnFrameworkUpdate(framework);
        });
        Run("LocalPlayer", () => localPlayer.Tick(framework));
        Run("RichPresence", () => richPresence.Tick(DateTime.UtcNow));

        if (Service.ClientState.IsLoggedIn)
        {
            if (Due(_partyClock, PartyService.TickIntervalSeconds)) Run("Party", () => party.OnFrameworkUpdate(framework));
            if (Due(_peeperClock, PeeperService.TickIntervalSeconds)) Run("Peeper", () => peeper.OnFrameworkUpdate(framework));
        }

        Run("Plugin", () => plugin.OnFrameworkUpdate(framework));
    }

    private static bool Due(Stopwatch clock, double intervalSeconds)
    {
        if (clock.Elapsed.TotalSeconds < intervalSeconds) return false;
        clock.Restart();
        return true;
    }

    private void Run(string name, Action tick)
    {
        try
        {
            tick();
        }
        catch (Exception ex)
        {
            log.Error(LogSource, $"{name} tick threw", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_bound) Service.Framework.Update -= OnUpdate;
    }
}
