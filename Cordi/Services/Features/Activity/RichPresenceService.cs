using System;
using System.Linq;

namespace Cordi.Services.Activity;

public enum RichPresenceStatus
{
    Off,
    OtherPlugin,
    LoggedOut,
    Connecting,
    Hidden,
    Connected,
}

public sealed class RichPresenceService
{
    private const string LogSource = "RichPresence";
    private const string OtherPluginName = "Dalamud.RichPresence";

    private static readonly TimeSpan ReadInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SendInterval = TimeSpan.FromSeconds(4);

    private readonly Configuration.Configuration _config;
    private readonly CordiLogService _log;
    private readonly ActivityManager _activity;
    private readonly DiscordIpcClient _client;

    private RichPresenceStatus _blocked = RichPresenceStatus.Off;
    private RichPresence? _sent;
    private RichPresence? _preview;
    private DateTime _lastTick = DateTime.MinValue;
    private DateTime _sentAt = DateTime.MinValue;
    private DateTime _previewAt = DateTime.MinValue;
    private DateTime? _loggedInAt;
    private bool _running;

    public RichPresenceService(Configuration.Configuration config, CordiLogService log, ActivityManager activity,
        DiscordIpcClient client)
    {
        _config = config;
        _log = log;
        _activity = activity;
        _client = client;
    }

    internal Func<RichPresenceSnapshot?> ReadGame { get; set; } = new RichPresenceReader().Read;

    public RichPresenceStatus Status =>
        !_running ? _blocked
        : _loggedInAt == null ? RichPresenceStatus.LoggedOut
        : !_client.IsConnected ? RichPresenceStatus.Connecting
        : _sent == null ? RichPresenceStatus.Hidden
        : RichPresenceStatus.Connected;

    public RichPresence? Preview
    {
        get
        {
            var now = DateTime.UtcNow;
            if (now - _previewAt < ReadInterval) return _preview;

            _previewAt = now;
            return _preview = ReadGame() is { } game ? Build(game, now) : null;
        }
    }

    public void Tick(DateTime now)
    {
        if (now - _lastTick < ReadInterval) return;
        _lastTick = now;

        _loggedInAt = Service.ClientState.IsLoggedIn ? _loggedInAt ?? now : null;

        if (!_config.ActivityConfig.RichPresence.Enabled)
            Stop(RichPresenceStatus.Off);
        else if (Service.PluginInterface.InstalledPlugins.Any(p => p.InternalName == OtherPluginName && p.IsLoaded))
            Stop(RichPresenceStatus.OtherPlugin);
        else
            Run(now);
    }

    private void Run(DateTime now)
    {
        _running = true;
        _client.Start();

        if (_loggedInAt == null)
            Send(null, now);
        else if (ReadGame() is { } game)
            Send(Build(game, now), now);
    }

    private RichPresence? Build(RichPresenceSnapshot game, DateTime now) => RichPresenceBuilder.Build(
        game with { Since = new DateTimeOffset(_loggedInAt ?? now) },
        _config.ActivityConfig.RichPresence,
        _activity.ActivityTitle);

    private void Send(RichPresence? presence, DateTime now)
    {
        if (presence == _sent || now - _sentAt < SendInterval) return;

        _sent = presence;
        _sentAt = now;
        _client.Set(presence);
    }

    private void Stop(RichPresenceStatus reason)
    {
        _blocked = reason;
        if (!_running) return;

        _running = false;
        _sent = null;
        _client.Set(null);
        _log.FireAndForget(_client.StopAsync(), LogSource, "Closing the connection to Discord failed");
    }
}
