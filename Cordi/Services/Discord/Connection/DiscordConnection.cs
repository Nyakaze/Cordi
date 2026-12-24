using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Services;
using Crovus.Client;
using Crovus.Events;
using Crovus.Gateway;
using Crovus.Logs;
using Crovus.Models;

namespace Cordi.Services.Discord.Connection;

public sealed class DiscordConnection : IAsyncDisposable
{
    public const GatewayIntents RequiredIntents =
        GatewayIntents.Guilds |
        GatewayIntents.GuildMembers |
        GatewayIntents.GuildPresences |
        GatewayIntents.GuildMessages |
        GatewayIntents.GuildMessageReactions |
        GatewayIntents.GuildWebhooks |
        GatewayIntents.GuildExpressions |
        GatewayIntents.DirectMessages |
        GatewayIntents.DirectMessageReactions |
        GatewayIntents.MessageContent;

    private const string LogSource = "Discord";

    private readonly Configuration.Configuration _config;
    private readonly CordiLogService Log;
    private readonly DiscordSession _session = new();

    private readonly List<Func<CrovusClient, IDisposable>> _registrations = [];
    private readonly List<IDisposable> _subscriptions = [];
    private readonly SemaphoreSlim _stopGate = new(1, 1);

    private CrovusClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _runner;
    private IDisposable? _readySubscription;
    private IDisposable? _logSubscription;
    private bool _disposed;

    public DiscordConnection(Configuration.Configuration config, CordiLogService log)
    {
        _config = config;
        Log = log;
    }

    public DiscordSession Session => _session;

    public bool IsBusy { get; private set; }

    private ICrovusContext? _substitute;

    public bool IsConnected => _substitute != null || _client is { IsConnected: true };

    public ICrovusContext? Context => _substitute ?? _client;

    internal void UseContext(ICrovusContext context) => _substitute = context;

    public PresenceTracker? Presences => _client?.Presences;

    public GatewayState? State => _client?.State;

    public string? LastFatalError { get; private set; }

    public event Func<ReadyEvent, Task>? Ready;

    public void Register<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : DiscordEvent
    {
        _registrations.Add(client => client.On(handler));

        if (_client is { } client)
            _subscriptions.Add(client.On(handler));
    }

    internal static CrovusClientOptions BuildOptions(string token) => new()
    {
        Token = token,
        Intents = RequiredIntents,
        ResolveEntities = true,
        SequentialDispatch = true,
        EnableRestLogging = false,
        MinimumLogLevel = LogLevel.Information,
    };

    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var token = _config.Discord.BotToken;

        LastFatalError = null;

        if (string.IsNullOrWhiteSpace(token))
        {
            Log.Error(LogSource, "Bot token is empty, cannot start");
            _config.Discord.BotStarted = false;
            _config.Save();
            return;
        }

        if (IsBusy) return;
        IsBusy = true;

        try
        {
            if (_client is not null)
            {
                Log.Info(LogSource, "Already started, restarting");
                await StopAsync();
            }

            var client = new CrovusClient(BuildOptions(token));

            _logSubscription = client.Diagnostics.SubscribeLogs(Forward);
            _readySubscription = client.On<ReadyEvent>(OnReadyAsync);

            foreach (var registration in _registrations)
                _subscriptions.Add(registration(client));

            _client = client;
            _cts = new CancellationTokenSource();
            _runner = Task.Run(() => RunAsync(client, _cts.Token));

            _config.Discord.BotStarted = true;
        }
        catch (Exception ex)
        {
            LastFatalError = Describe(ex);
            Log.Error(LogSource, $"Bot connection failed: {Describe(ex)}");
            _config.Discord.BotStarted = false;
            await TeardownAsync();
        }
        finally
        {
            IsBusy = false;
        }

        _config.Save();
    }

    public async Task ToggleAsync()
    {
        if (IsBusy) return;

        if (_client is null)
        {
            await StartAsync();
            return;
        }

        await StopAsync();
        _config.Save();
    }

    public async Task StopAsync()
    {
        await _stopGate.WaitAsync();
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _stopGate.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        if (_client is null) return;

        try
        {
            _cts?.Cancel();

            if (_runner is { } runner)
                await runner.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            Log.Warning(LogSource, "Gateway loop did not stop within 5s");
        }
        catch (Exception ex)
        {
            Log.Warning(LogSource, $"Stop failed: {Describe(ex)}");
        }

        await TeardownAsync();

        _config.Discord.BotStarted = false;
        Log.Info(LogSource, "Bot disconnected");
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await StopAsync();
    }

    private async Task RunAsync(CrovusClient client, CancellationToken ct)
    {
        try
        {
            await client.RunAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LastFatalError = Describe(ex);
            Log.Error(LogSource, $"Gateway loop faulted: {Describe(ex)}");
        }
    }

    private async Task OnReadyAsync(ReadyEvent e, CancellationToken ct)
    {
        _session.Apply(e);

        Log.Info(LogSource, $"Connected as {e.User.DisplayName}");

        if (Ready is { } handler)
            await handler(e);
    }

    private async Task TeardownAsync()
    {
        _readySubscription?.Dispose();
        _readySubscription = null;

        _logSubscription?.Dispose();
        _logSubscription = null;

        foreach (var subscription in _subscriptions)
            subscription.Dispose();

        _subscriptions.Clear();

        if (_client is { } client)
        {
            try { await client.DisposeAsync(); }
            catch (Exception ex) { Log.Warning(LogSource, $"Dispose failed: {Describe(ex)}"); }
        }

        _client = null;

        _cts?.Dispose();
        _cts = null;
        _runner = null;

        _session.Clear();
    }

    private void Forward(LogEntry entry)
    {
        var level = entry.Level switch
        {
            LogLevel.Trace or LogLevel.Debug => CordiLogLevel.Debug,
            LogLevel.Information => CordiLogLevel.Info,
            LogLevel.Warning => CordiLogLevel.Warning,
            _ => CordiLogLevel.Error,
        };

        Log.Log(LogSource, level, entry.Exception is { } ex
            ? $"{entry.Message} — {Describe(ex)}"
            : entry.Message);
    }

    private static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message}";
}
