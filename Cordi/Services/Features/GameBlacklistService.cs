using System;
using System.Runtime.InteropServices;
using System.Text;
using Cordi.Packets.Handler.Chat;
using Dalamud.Hooking;
using Dalamud.Memory;

namespace Cordi.Services.Features;

public sealed unsafe class GameBlacklistService : IDisposable
{
    private const string ResolvePlaceholderSignature = "E8 ?? ?? ?? ?? 48 85 C0 0F 84 ?? ?? ?? ?? 48 8B D0 49 8D 4F";
    private const int NameBufferSize = 128;

    private delegate nint ResolvePlaceholderDelegate(nint module, byte* placeholder, byte a3, byte a4);

    private readonly ChatMessenger _chat;
    private readonly CordiLogService _log;
    private readonly string _placeholder = $"<{Guid.NewGuid():N}>";
    private readonly nint _nameBuffer = Marshal.AllocHGlobal(NameBufferSize);
    private readonly Hook<ResolvePlaceholderDelegate>? _hook;
    private string? _pendingName;

    public GameBlacklistService(ChatMessenger chat, CordiLogService log)
    {
        _chat = chat;
        _log = log;

        try
        {
            _hook = Service.GameInteropProvider.HookFromSignature<ResolvePlaceholderDelegate>(ResolvePlaceholderSignature, OnResolvePlaceholder);
            _hook.Enable();
        }
        catch (Exception ex)
        {
            _log.Warning("Blacklist", $"Could not hook the text command placeholder, adding to the game blacklist is unavailable: {ex.Message}");
        }
    }

    public bool Available => _hook != null;

    public bool Add(string name, string world)
    {
        if (_hook == null || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(world)) return false;

        var target = $"{name.Trim()}@{world.Trim()}";
        if (Encoding.UTF8.GetByteCount(target) >= NameBufferSize) return false;

        _pendingName = target;
        _chat.SendMessage($"/blist add {_placeholder}");
        _log.Info("Blacklist", $"Sent /blist add for {target}");
        return true;
    }

    private nint OnResolvePlaceholder(nint module, byte* placeholder, byte a3, byte a4)
    {
        try
        {
            if (_pendingName != null && MemoryHelper.ReadStringNullTerminated((nint)placeholder) == _placeholder)
            {
                MemoryHelper.WriteString(_nameBuffer, _pendingName);
                _pendingName = null;
                return _nameBuffer;
            }
        }
        catch (Exception ex)
        {
            _log.Warning("Blacklist", $"Placeholder lookup failed: {ex.Message}");
        }

        return _hook!.Original(module, placeholder, a3, a4);
    }

    public void Dispose()
    {
        _hook?.Dispose();
        Marshal.FreeHGlobal(_nameBuffer);
    }
}
