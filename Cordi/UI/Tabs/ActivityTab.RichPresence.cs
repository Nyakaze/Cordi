using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Services.Activity;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Tabs;

public partial class ActivityTab
{
    private const int PresenceFormatLength = 200;

    private const string PresencePlaceholderHelp =
        "Placeholders are swapped for what your character is doing right now.\n" +
        "Drag a chip into any box, or type it by hand.\n" +
        "Hidden values stay empty even when a line uses them.\n" +
        "{title} is your Cordi title, without emote titles.";

    private RichPresenceConfig PresenceConfig => Config.RichPresence;

    private void DrawRichPresencePage()
    {
        var status = plugin.RichPresence.Status;

        Layout.Draw(
            "Rich Presence",
            "What your own Discord profile shows while you play",
            innerWidth => DrawToggleRow(
                "presence-enabled",
                FontAwesomeIcon.IdBadge,
                PresenceColor(status),
                "Show on my Discord profile",
                DescribePresence(status),
                innerWidth,
                () => PresenceConfig.Enabled,
                value => PresenceConfig.Enabled = value));

        DrawPresencePreviewCard(status);
        DrawPresenceTextCard();
        DrawPresencePrivacyCard();
        DrawPresenceDetailsCard();
    }

    private Vector4 PresenceColor(RichPresenceStatus status) => status switch
    {
        RichPresenceStatus.Connected => UiTheme.TileGreen,
        RichPresenceStatus.Off => theme.MutedText,
        _ => UiTheme.TileAmber,
    };

    private static string DescribePresence(RichPresenceStatus status) => status switch
    {
        RichPresenceStatus.Off => "Your Discord profile is not changed",
        RichPresenceStatus.OtherPlugin => "Paused, the Discord Rich Presence plugin is running",
        RichPresenceStatus.LoggedOut => "Waiting for you to log in",
        RichPresenceStatus.Connecting => "Waiting for Discord, it has to be running and not as administrator",
        RichPresenceStatus.Hidden => "Connected, nothing is shown right now",
        _ => "Shown on your profile",
    };

    private void DrawPresencePreviewCard(RichPresenceStatus status)
    {
        var presence = plugin.RichPresence.Preview;

        Card.Draw(
            "presence-preview",
            innerWidth => DrawPresencePreview(presence, innerWidth, status == RichPresenceStatus.Connected),
            label: "Preview");
    }

    private void DrawPresencePreview(RichPresence? presence, float width, bool live)
    {
        var lines = PresenceLines(presence).ToList();
        float lineHeight = ImGui.GetTextLineHeight() + theme.Gap(0.4f);
        float textHeight = lineHeight * lines.Count;
        float artSize = presence == null ? 0f : theme.Scaled(UiTheme.PresenceArtSize);
        float height = MathF.Max(textHeight, artSize) + theme.PadY(1.4f);
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(width, height);

        theme.Surface(min, max, theme.RowBg, theme.Border);
        theme.AccentBar(
            new Vector2(min.X + theme.Scaled(3f), min.Y + theme.Radius()),
            new Vector2(min.X + theme.Scaled(6f), max.Y - theme.Radius()),
            live ? UiTheme.TileGreen : theme.Accent);

        var artMin = min + new Vector2(theme.PadX(1.4f), (height - artSize) * 0.5f);
        var badgeMin = artMin;

        if (presence != null)
            badgeMin = theme.BadgedThumbnail(
                artMin, artSize, PresenceTexture(presence.LargeImage), PresenceTexture(presence.SmallImage));

        float textX = artMin.X + (presence == null ? 0f : artSize + theme.PadX());
        float y = min.Y + (height - textHeight) * 0.5f;

        foreach (var (text, color) in lines)
        {
            ImGui.SetCursorScreenPos(new Vector2(textX, y));
            using (ImRaii.PushColor(ImGuiCol.Text, color))
                theme.FittedText(text, max.X - theme.PadX(0.7f) - textX);
            y += lineHeight;
        }

        ImGui.SetCursorScreenPos(min);
        ImGui.Dummy(new Vector2(width, height));

        if (presence == null || !ImGui.IsItemHovered()) return;

        var artMax = artMin + new Vector2(artSize, artSize);
        var overBadge = presence.SmallImage != null && ImGui.IsMouseHoveringRect(badgeMin, artMax);
        var tooltip = overBadge ? presence.SmallText
            : ImGui.IsMouseHoveringRect(artMin, artMax) ? presence.LargeText
            : null;

        if (tooltip != null) theme.Tooltip(tooltip);
    }

    private static IDalamudTextureWrap? PresenceTexture(string? image) =>
        RichPresenceBuilder.GamePath(image) is { } path
            ? Service.TextureProvider.GetFromGame(path).GetWrapOrDefault()
            : null;

    private IEnumerable<(string Text, Vector4 Color)> PresenceLines(RichPresence? presence)
    {
        if (presence == null)
        {
            yield return (Service.ClientState.IsLoggedIn ? "Nothing is shown right now" : "Log in to see a preview", theme.FaintText);
            yield break;
        }

        yield return ("FINAL FANTASY XIV", theme.Text);

        if (presence.Details != null) yield return (presence.Details, theme.MutedText);

        var party = presence.PartySize > 0 ? $"({presence.PartySize} of {presence.PartyMax})" : "";
        var second = $"{presence.State} {party}".Trim();
        if (second.Length > 0) yield return (second, theme.MutedText);

        if (presence.Start is { } start)
            yield return ($"{DateTimeOffset.UtcNow - start:hh\\:mm\\:ss} elapsed", theme.MutedText);
    }

    private void DrawPresenceTextCard()
    {
        Card.Draw(
            "presence-text",
            innerWidth =>
            {
                theme.PushInputScope();

                DrawPresenceInput("details", "Line 1", innerWidth, () => PresenceConfig.Details, value => PresenceConfig.Details = value);
                DrawPresenceInput("state", "Line 2", innerWidth, () => PresenceConfig.State, value => PresenceConfig.State = value);
                DrawPresenceInput("large", "Large image tooltip", innerWidth, () => PresenceConfig.LargeText, value => PresenceConfig.LargeText = value);
                DrawPresenceInput("small", "Small image tooltip", innerWidth, () => PresenceConfig.SmallText, value => PresenceConfig.SmallText = value);
                DrawPlaceholderChips("presence", RichPresenceBuilder.Placeholders, innerWidth);

                theme.PopInputScope();
            },
            label: "Text",
            drawTrailing: anchor => theme.HelpPill("presence-text-help", anchor, PresencePlaceholderHelp));
    }

    private void DrawPresenceInput(string id, string label, float width, Func<string> get, Action<string> set)
    {
        theme.ApplyFontScale(0.84f);
        using (ImRaii.PushColor(ImGuiCol.Text, theme.FaintText))
            ImGui.TextUnformatted(label);
        theme.ApplyFontScale();

        var origin = ImGui.GetCursorScreenPos();
        string value = get() ?? string.Empty;

        theme.TextInput($"##presence-{id}", origin, width, ref value, PresenceFormatLength, "Left out when empty");

        bool edited = ImGui.IsItemDeactivatedAfterEdit();
        bool dropped = AcceptPlaceholderDrop(ref value);

        set(value);

        if (edited || dropped)
            Save();

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, theme.Scaled(UiTheme.ControlHeight) + theme.Gap(0.6f)));
    }

    private void DrawPresencePrivacyCard()
    {
        Card.Draw(
            "presence-privacy",
            innerWidth =>
            {
                DrawPresenceToggle("name", FontAwesomeIcon.User, "Character name",
                    "Your name and free company tag can be shown", "Your name and free company tag stay hidden",
                    innerWidth, () => PresenceConfig.ShowName, value => PresenceConfig.ShowName = value);
                DrawPresenceToggle("world", FontAwesomeIcon.Globe, "World",
                    "Your worlds and data centre can be shown", "Your worlds and data centre stay hidden",
                    innerWidth, () => PresenceConfig.ShowWorld, value => PresenceConfig.ShowWorld = value);
                DrawPresenceToggle("location", FontAwesomeIcon.MapMarkerAlt, "Location",
                    "Your zone or duty, ward, instance and zone art can be shown", "Where you are stays hidden, including the zone art",
                    innerWidth, () => PresenceConfig.ShowLocation, value => PresenceConfig.ShowLocation = value);
            },
            label: "Privacy",
            drawTrailing: anchor => theme.HelpPill("presence-privacy-help", anchor,
                "Everyone who can see your Discord profile sees this.\n" +
                "Turned on, a value is shown where your text uses its placeholder."));
    }

    private void DrawPresenceDetailsCard()
    {
        Card.Draw(
            "presence-details",
            innerWidth =>
            {
                DrawPresenceToggle("party", FontAwesomeIcon.Users, "Party size",
                    "Shows how many are in your party", "Your party is not shown",
                    innerWidth, () => PresenceConfig.ShowParty, value => PresenceConfig.ShowParty = value);
                DrawPresenceToggle("elapsed", FontAwesomeIcon.Stopwatch, "Elapsed time",
                    "Counts from login, or from when Cordi was loaded", "No timer is shown",
                    innerWidth, () => PresenceConfig.ShowElapsed, value => PresenceConfig.ShowElapsed = value);
                DrawPresenceToggle("job", FontAwesomeIcon.Image, "Job icon",
                    "Your job is the small image", "No small image is shown",
                    innerWidth, () => PresenceConfig.ShowJobIcon, value => PresenceConfig.ShowJobIcon = value);
                DrawPresenceToggle("afk", FontAwesomeIcon.Moon, "Show AFK",
                    "Line 2 says when you are away", "Being away changes nothing",
                    innerWidth, () => PresenceConfig.ShowAfk, value => PresenceConfig.ShowAfk = value);
                DrawPresenceToggle("hide-afk", FontAwesomeIcon.EyeSlash, "Hide while AFK",
                    "Nothing is shown while you are away", "Stays on your profile while you are away",
                    innerWidth, () => PresenceConfig.HideWhenAfk, value => PresenceConfig.HideWhenAfk = value);
                DrawPresenceToggle("hide-cutscene", FontAwesomeIcon.Film, "Hide in cutscenes",
                    "Nothing is shown during cutscenes", "Stays on your profile during cutscenes",
                    innerWidth, () => PresenceConfig.HideInCutscenes, value => PresenceConfig.HideInCutscenes = value);
            },
            label: "Details");
    }

    private void DrawPresenceToggle(string id, FontAwesomeIcon icon, string title, string whenOn, string whenOff,
        float width, Func<bool> get, Action<bool> set) =>
        DrawToggleRow($"presence-{id}", icon, get() ? UiTheme.TileTeal : theme.MutedText, title,
            get() ? whenOn : whenOff, width, get, set);
}
