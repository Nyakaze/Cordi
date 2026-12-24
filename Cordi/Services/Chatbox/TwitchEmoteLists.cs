using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Cordi.Configuration;

namespace Cordi.Services.Chatbox;

public enum TwitchEmoteSource
{
    Bttv,
    SevenTv,
}

public sealed record TwitchEmote(TwitchEmoteSource Source, string Id, string Name, bool Animated)
{
    internal const string BttvImages = "https://cdn.betterttv.net/emote/";
    internal const string SevenTvImages = "https://cdn.7tv.app/emote/";

    [JsonIgnore]
    public string Url => $"{Folder}/2x.{(Animated ? "gif" : "png")}";

    [JsonIgnore]
    public string StillUrl => Source == TwitchEmoteSource.SevenTv && Animated ? $"{Folder}/2x_static.png" : $"{Folder}/2x.png";

    private string Folder => (Source == TwitchEmoteSource.Bttv ? BttvImages : SevenTvImages) + Id;
}

public sealed record TwitchEmoteSet(string Key, string Label, IReadOnlyList<TwitchEmote> Emotes);

public static class TwitchEmoteLists
{
    public const int MaxEmotes = 2000;

    private const int MaxNameLength = 64;

    private static readonly Regex EmoteId = new(@"^[A-Za-z0-9]{1,64}\z", RegexOptions.Compiled);
    private static readonly Regex TwitchId = new(@"^[0-9]{1,20}\z", RegexOptions.Compiled);

    public static bool IsTwitchId(string? id) => id != null && TwitchId.IsMatch(id);

    public static bool IsImageUrl(string? url) =>
        url != null
        && (url.StartsWith(TwitchEmote.BttvImages, StringComparison.Ordinal)
            || url.StartsWith(TwitchEmote.SevenTvImages, StringComparison.Ordinal));

    public static bool IsUsable(TwitchEmote? emote) =>
        emote is { Id: not null, Name: not null }
        && Enum.IsDefined(emote.Source)
        && EmoteId.IsMatch(emote.Id)
        && emote.Name.Length <= MaxNameLength
        && !emote.Name.Any(char.IsWhiteSpace)
        && emote.Name.Count(char.IsLetter) >= 2;

    public static List<TwitchEmote> ReadBttvGlobal(JsonElement root) => ReadBttv(List(root));

    public static List<TwitchEmote> ReadBttvUser(JsonElement root) =>
        ReadBttv(List(Member(root, "channelEmotes")).Concat(List(Member(root, "sharedEmotes"))));

    public static List<TwitchEmote> ReadSevenTvUser(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("emote_set", out var set)) throw UnexpectedShape();

        return ReadSevenTv(Items(Member(set, "emotes")));
    }

    public static List<TwitchEmote> ReadSevenTvSet(JsonElement root) => ReadSevenTv(List(Member(root, "emotes")));

    private static List<TwitchEmote> ReadSevenTv(IEnumerable<JsonElement> items) =>
        Usable(items
            .Where(item => IsTrue(Member(item, "data"), "listed"))
            .Select(item => new TwitchEmote(
                TwitchEmoteSource.SevenTv, Text(item, "id"), Text(item, "name"), IsTrue(Member(item, "data"), "animated"))));

    public static TwitchEmoteChannel? ReadSevenTvSearch(JsonElement root, string name)
    {
        foreach (var user in Items(Member(Member(root, "data"), "users")))
        {
            foreach (var connection in Items(Member(user, "connections")))
            {
                if (Text(connection, "platform") != "TWITCH") continue;

                var username = Text(connection, "username");
                if (!string.Equals(username, name, StringComparison.OrdinalIgnoreCase)) continue;

                var id = Text(connection, "id");
                if (IsTwitchId(id)) return new TwitchEmoteChannel { Name = username, TwitchId = id };
            }
        }

        return null;
    }

    private static List<TwitchEmote> ReadBttv(IEnumerable<JsonElement> items) =>
        Usable(items
            .Where(item => !IsTrue(item, "modifier"))
            .Select(item => new TwitchEmote(
                TwitchEmoteSource.Bttv, Text(item, "id"), Text(item, "code"), IsTrue(item, "animated"))));

    private static List<TwitchEmote> Usable(IEnumerable<TwitchEmote> emotes) =>
        emotes.Where(IsUsable).Take(MaxEmotes).ToList();

    private static JsonElement.ArrayEnumerator List(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : throw UnexpectedShape();

    private static JsonException UnexpectedShape() => new("The answer has no emote list.");

    private static IEnumerable<JsonElement> Items(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : [];

    private static JsonElement Member(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string Text(JsonElement element, string name)
    {
        var value = Member(element, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
    }

    private static bool IsTrue(JsonElement element, string name) => Member(element, name).ValueKind == JsonValueKind.True;
}
