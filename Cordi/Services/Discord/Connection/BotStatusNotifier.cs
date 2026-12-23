using System;
using Cordi.Configuration;
using Crovus.Gateway;

namespace Cordi.Services.Discord.Connection;

public sealed class BotStatusNotifier
{
    private const string Title = "Discord bot";
    private static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(10);

    private readonly NotificationManager _notifications;
    private readonly DiscordConnection _connection;
    private readonly Configuration.Configuration _config;

    private bool _connectedOnce;
    private bool _lostShown;
    private DateTime? _downSince;
    private string? _lastFatal;

    public BotStatusNotifier(NotificationManager notifications, DiscordConnection connection, Configuration.Configuration config)
    {
        _notifications = notifications;
        _connection = connection;
        _config = config;
    }

    public void Update() =>
        Tick(_connection.State, _config.Discord.BotStarted, _connection.LastFatalError, DateTime.UtcNow);

    public void Tick(GatewayState? state, bool started, string? fatalError, DateTime now)
    {
        if (fatalError != null && fatalError != _lastFatal)
            _notifications.Add(PopupKind.BotCannotConnect, Title, $"Can't connect: {fatalError}", CordiNotificationType.Error);
        _lastFatal = fatalError;

        if (!started)
        {
            _connectedOnce = false;
            _lostShown = false;
            _downSince = null;
            return;
        }

        if (state == GatewayState.Ready)
        {
            if (!_connectedOnce || _lostShown)
                _notifications.Add(PopupKind.BotConnected, Title, "Connected", CordiNotificationType.Success);

            _connectedOnce = true;
            _lostShown = false;
            _downSince = null;
            return;
        }

        if (!_connectedOnce || _lostShown) return;

        _downSince ??= now;
        if (now - _downSince < LostAfter) return;

        _notifications.Add(PopupKind.BotConnectionLost, Title, "Connection lost — reconnecting…", CordiNotificationType.Warning);
        _lostShown = true;
    }
}
