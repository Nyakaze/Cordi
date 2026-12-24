using System;
using System.Text.RegularExpressions;
using Cordi.Configuration;

namespace Cordi.Services.Activity;

public sealed record RichPresenceSnapshot
{
    public string Character { get; init; } = "";
    public string FreeCompany { get; init; } = "";
    public string World { get; init; } = "";
    public string HomeWorld { get; init; } = "";
    public string DataCenter { get; init; } = "";
    public string Job { get; init; } = "";
    public string JobShort { get; init; } = "";
    public string Location { get; init; } = "";
    public string Status { get; init; } = "";
    public string LoadingImage { get; init; } = "";
    public uint JobId { get; init; }
    public uint JobIndex { get; init; }
    public int Level { get; init; }
    public int Ward { get; init; }
    public int Instance { get; init; }
    public int PartySize { get; init; }
    public int PartyMax { get; init; }
    public bool Afk { get; init; }
    public bool InCutscene { get; init; }
    public DateTimeOffset Since { get; init; }
}

public sealed record RichPresence(
    string? Details,
    string? State,
    string LargeImage,
    string? LargeText,
    string? SmallImage,
    string? SmallText,
    DateTimeOffset? Start,
    int PartySize,
    int PartyMax);

public static partial class RichPresenceBuilder
{
    public const int MaxLineLength = 128;

    private const string DefaultImage = "default";
    private const string AssetUrl = "https://v2.xivapi.com/api/asset?path=";

    public static readonly string[] Placeholders =
    [
        "{character}", "{fc}", "{world}", "{homeworld}", "{dc}", "{job}", "{job_short}", "{level}",
        "{location}", "{ward}", "{instance}", "{status}", "{title}",
    ];

    public static RichPresence? Build(RichPresenceSnapshot game, RichPresenceConfig config, string title)
    {
        if (game.Afk && config.HideWhenAfk) return null;
        if (game.InCutscene && config.HideInCutscenes) return null;

        string? Line(string format) => Render(format, token => Resolve(token, game, config, title));

        var showParty = config.ShowParty && game.PartySize > 0;
        var jobIcon = config.ShowJobIcon ? JobIcon(game.JobId, game.JobIndex) : 0;

        return new RichPresence(
            Line(config.Details),
            Line(game.Afk && config.ShowAfk ? "{status}" : config.State),
            config.ShowLocation && game.LoadingImage.Length > 0
                ? $"{AssetUrl}ui/loadingimage/{game.LoadingImage}.tex&format=jpg"
                : DefaultImage,
            Line(config.LargeText),
            jobIcon > 0 ? $"{AssetUrl}ui/icon/062000/{jobIcon:D6}_hr1.tex&format=png" : null,
            jobIcon > 0 ? Line(config.SmallText) : null,
            config.ShowElapsed ? game.Since : null,
            showParty ? game.PartySize : 0,
            showParty ? game.PartyMax : 0);
    }

    public static string? GamePath(string? image) =>
        image != null && image.StartsWith(AssetUrl, StringComparison.Ordinal)
            ? image[AssetUrl.Length..image.IndexOf('&')]
            : null;

    private static uint JobIcon(uint jobId, uint jobIndex) => jobId switch
    {
        _ when jobIndex > 0 => 62400 + jobIndex,
        >= 1 and <= 7 => 62300 + jobId,
        >= 8 and <= 18 => 62302 + jobId,
        26 => 62308,
        29 => 62309,
        _ => 0,
    };

    private static string? Resolve(string token, RichPresenceSnapshot game, RichPresenceConfig config, string title) =>
        token switch
        {
            "{character}" => config.ShowName ? game.Character : "",
            "{fc}" => config.ShowName ? game.FreeCompany : "",
            "{world}" => config.ShowWorld ? game.World : "",
            "{homeworld}" => config.ShowWorld ? game.HomeWorld : "",
            "{dc}" => config.ShowWorld ? game.DataCenter : "",
            "{location}" => config.ShowLocation ? game.Location : "",
            "{ward}" => config.ShowLocation && game.Ward > 0 ? $"Ward {game.Ward}" : "",
            "{instance}" => config.ShowLocation && game.Instance > 0 ? $"{game.Instance}" : "",
            "{job}" => game.Job,
            "{job_short}" => game.JobShort,
            "{level}" => game.Level > 0 ? $"{game.Level}" : "",
            "{status}" => game.Status,
            "{title}" => title,
            _ => null,
        };

    private static string? Render(string? format, Func<string, string?> resolve)
    {
        var text = Token().Replace(format ?? "", match => resolve(match.Value) switch
        {
            null => match.Value,
            "" => "\0",
            var value => value,
        });

        text = EmptyBrackets().Replace(text, "\0");
        text = EmptySlot().Replace(text, slot => slot.Index == 0 || slot.Index + slot.Length == text.Length
            ? ""
            : JoinAround(slot));
        text = ActivityText.Truncate(ActivityText.CollapseWhitespace(text), MaxLineLength);

        return text.Length switch
        {
            0 => null,
            1 => text + "\u200B",
            _ => text,
        };
    }

    private static string JoinAround(Match slot)
    {
        var before = slot.Groups[1].Value;
        var after = slot.Groups[2].Value.Replace("\0", "");

        if (!string.IsNullOrWhiteSpace(before)) return before;
        return string.IsNullOrWhiteSpace(after) ? " " : after;
    }

    [GeneratedRegex(@"\{[a-z_]+\}")]
    private static partial Regex Token();

    [GeneratedRegex(@"[(\[«]\s*\0(?:\s|\0)*[)\]»]")]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"([\s\-–|·•,@:]*)\0([\s\-–|·•,@:\0]*)")]
    private static partial Regex EmptySlot();
}
