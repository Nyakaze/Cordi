using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Core;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Cordi.Configuration;

namespace Cordi.UI.Tabs;

public partial class ChatsTab : ConfigTabBase
{
    private bool extraChatExpanded = false;
    private (string Key, ExtraChatConnection Value)? extraChatAddState = null;
    private readonly Services.Features.ExtraChatService extraChatService;

    private sealed class AvatarEntry
    {
        public string Character = string.Empty;
        public string Url = string.Empty;
    }

    private ListPanel? avatarList;
    private readonly List<AvatarEntry> avatarEntries = new();
    private Dictionary<string, string> avatarSnapshot = new(StringComparer.OrdinalIgnoreCase);
    private long avatarsCheckedAt;

    public override string Label => "Chats";

    public ChatsTab(CordiPlugin plugin, UiTheme theme) : base(plugin, theme)
    {
        extraChatService = new Cordi.Services.Features.ExtraChatService(plugin.Config);
    }

    protected override IReadOnlyList<(string Label, Action Draw)> GetSubTabs()
    {
        var tabs = new List<(string Label, Action Draw)>
        {
            ("Channel Mappings", () => DrawChatMappingsPage(plugin.Channels.TextChannels, plugin.Channels.ForumChannels)),
            ("Custom Avatars", DrawCustomAvatars)
        };

        tabs.Add(("Advertisement Filter", () => DrawAdvertisementFilterPage(plugin.Config.AdvertisementFilter)));

        return tabs;
    }

    private static readonly ListColumn<AvatarEntry>[] AvatarColumns =
    [
        new()
        {
            Id = "character",
            Header = "Character",
            Hint = "Name@World",
            Weight = 0.4f,
            MaxLength = 64,
            GetText = entry => entry.Character,
            SetText = (entry, value) => entry.Character = value,
        },
        new()
        {
            Id = "url",
            Header = "Avatar URL",
            Hint = "https://...",
            MaxLength = 512,
            GetText = entry => entry.Url,
            SetText = (entry, value) => entry.Url = value,
        },
    ];

    private void DrawCustomAvatars()
    {
        RefreshAvatarEntries();

        (avatarList ??= new ListPanel(theme)).Draw(
            "custom-avatars",
            $"Custom Avatars: {avatarSnapshot.Count}",
            "Use your own picture for a character on Discord instead of their Lodestone portrait.",
            avatarEntries,
            AvatarColumns,
            () => new AvatarEntry(),
            ApplyAvatarEntries,
            addLabel: "Add Avatar",
            emptyText: "No custom avatars yet.",
            removeTooltip: "Remove avatar");
    }

    private void RefreshAvatarEntries()
    {
        var now = Environment.TickCount64;
        if (avatarsCheckedAt != 0 && now - avatarsCheckedAt < 1000) return;
        avatarsCheckedAt = now;

        var stored = plugin.Characters.CustomAvatars()
            .ToDictionary(r => r.FullName, r => r.CustomAvatarUrl!, StringComparer.OrdinalIgnoreCase);
        if (SameAvatars(stored, avatarSnapshot) && avatarEntries.Count >= stored.Count) return;

        avatarSnapshot = stored;
        avatarEntries.Clear();
        foreach (var (character, url) in stored)
            avatarEntries.Add(new AvatarEntry { Character = character, Url = url });
    }

    private void ApplyAvatarEntries()
    {
        var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in avatarEntries)
        {
            var character = entry.Character.Trim();
            var url = entry.Url.Trim();
            var at = character.IndexOf('@');
            if (at <= 0 || at == character.Length - 1 || url.Length == 0) continue;
            after[character] = url;
        }

        if (SameAvatars(after, avatarSnapshot)) return;

        plugin.Characters.ApplyCustomAvatars(avatarSnapshot, after);
        avatarSnapshot = after;
    }

    private static bool SameAvatars(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var url) && url == pair.Value);
}
