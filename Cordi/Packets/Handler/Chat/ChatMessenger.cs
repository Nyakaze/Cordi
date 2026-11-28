using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Services.Chatbox;
using Dalamud.Game.Text;
using ECommons.Automation;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;

namespace Cordi.Packets.Handler.Chat;

public class ChatMessenger : IAsyncDisposable
{

    private readonly IChatGui _chat;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly ICommandManager _cmd;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(1.0);
    public const int MaxMessageLength = 450;

    public int MaxLength { get; init; } = MaxMessageLength;
    public int MaxPending { get; init; } = 50;

    private long _pending;
    private long _sent;
    private long _failed;
    private long _dropped;

    public long Pending => Interlocked.Read(ref _pending);
    public long Sent => Interlocked.Read(ref _sent);
    public long Failed => Interlocked.Read(ref _failed);
    public long Dropped => Interlocked.Read(ref _dropped);

    public event Action<XivChatType, string, Exception>? OnSendFailed;
    public event Action<XivChatType, string>? OnSendDropped;

    private DateTime _lastSendUtc = DateTime.MinValue;
    private readonly MethodInfo? _sendMessageMI;

    public ChatMessenger(IChatGui chatGui, IFramework framework, IClientState clientState, ICommandManager cmd)
    {
        _chat = chatGui;
        _framework = framework;
        _clientState = clientState;
        _cmd = cmd;

        _sendMessageMI = _chat.GetType().GetMethod("SendMessage", new[] { typeof(string) });
    }





    public virtual async Task SendAsync(XivChatType type, string message, string? tellTarget = null, bool echoLocally = false, CancellationToken ct = default)
    {
        if (Interlocked.Read(ref _pending) >= MaxPending)
        {
            Interlocked.Increment(ref _dropped);
            _chat.PrintError($"[Cordi] Dropped {type} send — pending backlog full ({MaxPending}).");
            OnSendDropped?.Invoke(type, message);
            return;
        }

        Interlocked.Increment(ref _pending);
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Decrement(ref _pending);
            throw;
        }

        try
        {
            if (!_clientState.IsLoggedIn)
            {
                _chat.PrintError("Not logged in — message not sent.", "Cordi");
                return;
            }

            var msg = Sanitize(message, MaxLength);
            string full;

            if (type == XivChatType.None)
            {
                if (msg.Length == 0) return;
                full = msg;
            }
            else
            {
                var cmd = Cordi.Domain.ChatTypes.SendCommand(type);

                if (cmd is null)
                {
                    _chat.PrintError($"{type} is not a sendable channel.", "Cordi");
                    return;
                }

                full = (type == XivChatType.TellOutgoing)
                    ? $"{cmd} {tellTarget} {msg}"
                    : $"{cmd} {msg}";
            }


            var now = DateTime.UtcNow;
            var wait = _lastSendUtc + MinInterval - now;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct).ConfigureAwait(false);


            var tcs = new TaskCompletionSource();
            await _framework.RunOnFrameworkThread(() =>
            {
                try
                {
                    if (ChatboxAutoTranslate.TryExpandTags(full, out var payload))
                        ECommons.Automation.Chat.SendMessageUnsafe(payload);
                    else
                        ECommons.Automation.Chat.SendMessage(full);

                    tcs.SetResult();
                }
                catch (Exception ex)
                {

                    _chat.PrintError($"[Chat] Send failed: {ex.Message}");
                    tcs.SetException(ex);
                }
            });
            try
            {
                await tcs.Task.ConfigureAwait(false);
                Interlocked.Increment(ref _sent);
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _failed);
                OnSendFailed?.Invoke(type, message, ex);
                throw;
            }

            _lastSendUtc = DateTime.UtcNow;
            if (echoLocally) _chat.Print($"[→ {type}] {msg}");
        }
        finally
        {
            _gate.Release();
            Interlocked.Decrement(ref _pending);
        }
    }

    public virtual Task SendTellAsync(string targetNameWorld, string message, bool echoLocally = false, CancellationToken ct = default)
        => SendAsync(XivChatType.TellOutgoing, message, targetNameWorld, echoLocally, ct);

    public virtual Task SendCommandAsync(string command, CancellationToken ct = default)
        => SendAsync(XivChatType.None, command, ct: ct);

    public virtual void SendMessage(string message)
    {
        ECommons.Automation.Chat.SendMessage(message);
    }

    public ValueTask DisposeAsync()
    {
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }


    private static string Sanitize(string s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        s = StripUnsendable(s.Replace('\r', ' ').Replace('\n', ' ')).Trim();
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        if (s.Length <= max) return s;
        const string ell = "…";
        return s[..Math.Max(0, max - ell.Length)] + ell;
    }

    private static string StripUnsendable(string s)
    {
        var builder = new StringBuilder(s.Length);

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];

            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c) || char.IsControl(c)) continue;

            builder.Append(c);
        }

        return builder.ToString();
    }
}
