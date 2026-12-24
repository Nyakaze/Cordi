using System;
using System.IO;
using System.Numerics;
using Cordi.Core;
using Dalamud;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;

namespace Cordi.Services.Chatbox;

public sealed class ChatboxFonts : IDisposable
{
    public const char PoolStart = (char)0xE900;
    public const int PoolSize = 64;

    private readonly IFontAtlas _atlas;
    private readonly IFontHandle _handle;
    private readonly IFontHandle _mono;
    private readonly IFontHandle _header1;
    private readonly IFontHandle _header2;
    private readonly IFontHandle _subtext;
    private readonly string?[] _tokens = new string?[PoolSize];
    private readonly string?[] _urls = new string?[PoolSize];

    private int _next;

    private readonly Func<float> _scale;
    private float _builtScale;
    private float _pendingScale;
    private DateTime _pendingSince;

    private static readonly TimeSpan RebuildDelay = TimeSpan.FromMilliseconds(300);

    public ChatboxFonts(Func<float> scale)
    {
        _scale = scale;
        _builtScale = ClampScale(scale());
        _pendingScale = _builtScale;

        _atlas = Service.PluginInterface.UiBuilder.CreateFontAtlas(
            FontAtlasAutoRebuildMode.Async,
            true,
            "Cordi.Chatbox");

        _handle = _atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            var sizePx = Service.PluginInterface.UiBuilder.FontDefaultSizePx * _builtScale;
            var font = tk.AddDalamudDefaultFont(sizePx);
            MergeRtlFont(tk, font, sizePx);
            var box = (int)MathF.Ceiling(sizePx * tk.Scale);
            if (box < 1) box = 1;

            for (var i = 0; i < PoolSize; i++)
            {
                tk.NewImAtlas.AddCustomRectFontGlyph(
                    font,
                    (ushort)(PoolStart + i),
                    box,
                    box,
                    box,
                    new Vector2(0, box * 0.1f));
            }
        }));

        _header1 = ScaledHandle(1.5f);
        _header2 = ScaledHandle(1.25f);
        _subtext = ScaledHandle(0.8f);

        _mono = _atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
            tk.AddDalamudAssetFont(DalamudAsset.InconsolataRegular, new SafeFontConfig
            {
                SizePx = Service.PluginInterface.UiBuilder.FontDefaultSizePx * _builtScale,
            })));
    }

    private IFontHandle ScaledHandle(float factor) =>
        _atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
        {
            var sizePx = Service.PluginInterface.UiBuilder.FontDefaultSizePx * _builtScale * factor;
            var font = tk.AddDalamudDefaultFont(sizePx);
            MergeRtlFont(tk, font, sizePx);
        }));

    public IDisposable? PushStyle(TextStyle style)
    {
        var handle = (style & ChatboxMarkdown.Monospace) != 0 ? _mono
            : (style & TextStyle.Header1) != 0 ? _header1
            : (style & TextStyle.Header2) != 0 ? _header2
            : (style & TextStyle.Subtext) != 0 ? _subtext
            : null;

        return handle is { Available: true } ? handle.Push() : null;
    }

    private static readonly string[] RtlFontFiles = { "segoeui.ttf", "tahoma.ttf", "arial.ttf" };

    public const float MinScale = 0.7f;
    public const float MaxScale = 2f;

    private static float ClampScale(float scale) => Math.Clamp(scale, MinScale, MaxScale);

    public void SyncScale()
    {
        var scale = ClampScale(_scale());

        if (scale != _pendingScale)
        {
            _pendingScale = scale;
            _pendingSince = DateTime.UtcNow;
            return;
        }

        if (scale == _builtScale || DateTime.UtcNow - _pendingSince < RebuildDelay) return;

        _builtScale = scale;
        _ = _atlas.BuildFontsAsync();
    }

    private static void MergeRtlFont(IFontAtlasBuildToolkitPreBuild tk, ImFontPtr font, float sizePx)
    {
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

        foreach (var file in RtlFontFiles)
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path)) continue;

            try
            {
                tk.AddFontFromFile(path, new SafeFontConfig
                {
                    SizePx = sizePx,
                    GlyphRanges = ChatboxRtlText.GlyphRanges,
                    MergeFont = font,
                });
                return;
            }
            catch (Exception ex)
            {
                CordiPlugin.Plugin.LogService.Warning("Chatbox", $"Could not load {file} for Arabic and Hebrew text: {ex.Message}");
            }
        }
    }

    public bool Available => _handle.Available;

    public IDisposable Push() => _handle.Push();

    public static bool IsSlot(char c) => c >= PoolStart && c < PoolStart + PoolSize;

    public char Reserve(string token, string? url)
    {
        for (var i = 0; i < PoolSize; i++)
        {
            if (!string.Equals(_tokens[i], token, StringComparison.Ordinal)) continue;

            _urls[i] = url;
            return (char)(PoolStart + i);
        }

        var slot = _next;
        _next = (_next + 1) % PoolSize;

        _tokens[slot] = token;
        _urls[slot] = url;

        return (char)(PoolStart + slot);
    }

    public bool TryResolve(char c, out string token, out string? url)
    {
        token = string.Empty;
        url = null;

        if (!IsSlot(c)) return false;

        var stored = _tokens[c - PoolStart];
        if (stored == null) return false;

        token = stored;
        url = _urls[c - PoolStart];

        return true;
    }

    public string Expand(string text) =>
        Expand(text, c => TryResolve(c, out var token, out var url) ? (token, url) : null);

    internal static string Expand(string text, Func<char, (string Token, string? Url)?> resolve)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;

        var builder = new System.Text.StringBuilder(text.Length + 16);

        var previous = ' ';
        var afterTwitch = false;

        foreach (var c in text)
        {
            var slot = resolve(c);
            var twitch = TwitchEmoteLists.IsImageUrl(slot?.Url);

            if ((twitch || afterTwitch) && !SeparatesWords(previous) && !SeparatesWords(c)) builder.Append(' ');

            if (slot is { } found) builder.Append(found.Token);
            else builder.Append(c);

            previous = c;
            afterTwitch = twitch;
        }

        return builder.ToString();
    }

    private static bool SeparatesWords(char c) => char.IsWhiteSpace(c) || c is '*' or '_' or '~' or '|' or '`';

    public void Dispose()
    {
        _mono.Dispose();
        _header1.Dispose();
        _header2.Dispose();
        _subtext.Dispose();
        _handle.Dispose();
        _atlas.Dispose();
    }
}
