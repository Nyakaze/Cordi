using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Cordi.Services.Activity;

public sealed class DiscordIpcClient : IAsyncDisposable
{
    public const ulong ApplicationId = 1585451952916004998;

    private const string LogSource = "RichPresence";
    private const int PipeCount = 10;
    private const int ConnectTimeoutMs = 50;
    private const int HeaderSize = 8;
    private const int MaxFrameSize = 64 * 1024;

    private const int HandshakeOpcode = 0;
    private const int FrameOpcode = 1;
    private const int CloseOpcode = 2;
    private const int PingOpcode = 3;
    private const int PongOpcode = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly CordiLogService _log;
    private readonly string _pipeName;
    private readonly TimeSpan _retryDelay;
    private readonly string _partyId = Guid.NewGuid().ToString("N");
    private readonly object _gate = new();
    private readonly SemaphoreSlim _changed = new(0);
    private readonly SemaphoreSlim _writing = new(1);

    private CancellationTokenSource? _cts;
    private Task _run = Task.CompletedTask;
    private RichPresence? _presence;
    private bool _unsent;
    private string _lastReport = "";
    private volatile bool _isConnected;

    public DiscordIpcClient(CordiLogService log, string pipeName = "discord-ipc-", TimeSpan? retryDelay = null)
    {
        _log = log;
        _pipeName = pipeName;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(15);
    }

    public bool IsConnected => _isConnected;

    public void Start()
    {
        lock (_gate)
        {
            if (_cts != null) return;

            var cts = _cts = new CancellationTokenSource();
            var previous = _run;

            _run = Task.Run(async () =>
            {
                await previous;
                using (cts) await RunAsync(cts.Token);
            });
        }
    }

    public void Set(RichPresence? presence)
    {
        lock (_gate)
        {
            _presence = presence;
            _unsent = true;
        }

        _changed.Release();
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            _cts?.Cancel();
            _cts = null;
            return _run;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = await ConnectAsync(ct);

                if (pipe == null)
                    Report(CordiLogLevel.Info, "Can't reach Discord, waiting for it. It has to be running, and not as administrator.");
                else
                    await TalkAsync(pipe, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Report(CordiLogLevel.Warning, $"Lost the connection to Discord: {ex.Message}");
            }

            try
            {
                await Task.Delay(_retryDelay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<NamedPipeClientStream?> ConnectAsync(CancellationToken ct)
    {
        for (var index = 0; index < PipeCount; index++)
        {
            var pipe = new NamedPipeClientStream(".", $"{_pipeName}{index}", PipeDirection.InOut, PipeOptions.Asynchronous);

            try
            {
                await pipe.ConnectAsync(ConnectTimeoutMs, ct);
                return pipe;
            }
            catch (Exception ex)
            {
                await pipe.DisposeAsync();
                if (ex is not (TimeoutException or IOException or UnauthorizedAccessException)) throw;
            }
        }

        return null;
    }

    private async Task TalkAsync(Stream pipe, CancellationToken ct)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sending = Task.CompletedTask;

        try
        {
            await WriteAsync(pipe, HandshakeOpcode,
                JsonSerializer.SerializeToUtf8Bytes(new { v = 1, client_id = $"{ApplicationId}" }), ct);

            while (await ReadAsync(pipe, ct) is var (opcode, body))
            {
                switch (opcode)
                {
                    case PingOpcode:
                        await WriteAsync(pipe, PongOpcode, body, ct);
                        break;
                    case CloseOpcode:
                        Report(CordiLogLevel.Warning, $"Discord closed the connection: {Text(body, "message")}");
                        return;
                    case FrameOpcode when !_isConnected && Text(body, "evt") == "READY":
                        Report(CordiLogLevel.Info, "Connected to Discord.");
                        lock (_gate) _unsent = _presence != null;
                        _isConnected = true;
                        sending = SendAsync(pipe, connection.Token);
                        break;
                    case FrameOpcode when Text(body, "evt") == "ERROR":
                        Report(CordiLogLevel.Warning, $"Discord rejected the presence: {Text(body, "data", "message")}");
                        break;
                }
            }

            Report(CordiLogLevel.Info, "Discord was closed, waiting for it to start.");
        }
        finally
        {
            _isConnected = false;
            await connection.CancelAsync();

            try
            {
                await sending;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task SendAsync(Stream pipe, CancellationToken ct)
    {
        while (true)
        {
            RichPresence? presence;
            bool unsent;

            lock (_gate)
            {
                presence = _presence;
                unsent = _unsent;
                _unsent = false;
            }

            if (unsent) await WriteAsync(pipe, FrameOpcode, Command(presence), ct);

            await _changed.WaitAsync(ct);
        }
    }

    private byte[] Command(RichPresence? presence) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        cmd = "SET_ACTIVITY",
        args = new
        {
            pid = Environment.ProcessId,
            activity = presence == null ? null : new
            {
                details = presence.Details,
                state = presence.State,
                timestamps = presence.Start is { } start ? new { start = start.ToUnixTimeMilliseconds() } : null,
                assets = new
                {
                    large_image = presence.LargeImage,
                    large_text = presence.LargeText,
                    small_image = presence.SmallImage,
                    small_text = presence.SmallText,
                },
                party = presence.PartySize > 0
                    ? new { id = _partyId, size = new[] { presence.PartySize, presence.PartyMax } }
                    : null,
            },
        },
        nonce = Guid.NewGuid().ToString(),
    }, JsonOptions);

    private async Task WriteAsync(Stream pipe, int opcode, byte[] body, CancellationToken ct)
    {
        var frame = new byte[HeaderSize + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, HeaderSize);

        await _writing.WaitAsync(ct);

        try
        {
            await pipe.WriteAsync(frame, ct);
        }
        finally
        {
            _writing.Release();
        }
    }

    private static async Task<(int Opcode, byte[] Body)?> ReadAsync(Stream pipe, CancellationToken ct)
    {
        var header = new byte[HeaderSize];

        if (await pipe.ReadAtLeastAsync(header, HeaderSize, throwOnEndOfStream: false, ct) < HeaderSize) return null;

        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > MaxFrameSize) throw new InvalidDataException($"unexpected frame of {length} bytes");

        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, ct);

        return (BinaryPrimitives.ReadInt32LittleEndian(header), body);
    }

    private static string? Text(byte[] body, params string[] path)
    {
        using var document = JsonDocument.Parse(body);
        var element = document.RootElement;

        foreach (var name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return null;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private void Report(CordiLogLevel level, string message)
    {
        if (message == _lastReport) return;

        _lastReport = message;
        _log.Log(LogSource, level, message);
    }
}
