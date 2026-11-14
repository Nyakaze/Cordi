using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Interface.Utility;
using Dalamud.Bindings.ImGui;
using Cordi.Core;
using Cordi.UI.Themes;
using Cordi.Configuration;

namespace Cordi.UI.Tabs;

public partial class ChatsTab : ConfigTabBase
{
    private bool extraChatExpanded = false;
    private bool existingAvatarsExpanded = false;
    private (string Key, ExtraChatConnection Value)? extraChatAddState = null;
    private readonly Services.Features.ExtraChatService extraChatService;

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
            ("Custom Avatars", () => DrawExistingAvatarsCard(ref existingAvatarsExpanded))
        };

        tabs.Add(("Advertisement Filter", () => DrawAdvertisementFilterPage(plugin.Config.AdvertisementFilter)));

        return tabs;
    }

    private void DrawExistingAvatarsCard(ref bool enabled)
    {
        var stored = plugin.Characters.CustomAvatars()
            .ToDictionary(r => r.FullName, r => r.CustomAvatarUrl!, StringComparer.OrdinalIgnoreCase);
        var avatars = new Dictionary<string, string>(stored, StringComparer.OrdinalIgnoreCase);
        var headers = new[] { "Character", "URL", "Action" };

        Action setupCols = () =>
        {
            ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthFixed, 150f * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn("URL", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 80f * ImGuiHelpers.GlobalScale);
        };

        theme.DrawDictionaryTable(
            "customAvatars",
            $"Custom Avatars: {avatars.Count}",
            ref existingAvatarsExpanded,
            avatars,
            () => SaveCustomAvatars(stored, avatars),
            headers,
            setupColumns: setupCols,
            allowAdd: true,
            collapsible: false
        );
    }

    private void SaveCustomAvatars(Dictionary<string, string> before, Dictionary<string, string> after)
    {
        foreach (var key in before.Keys.Where(k => !after.ContainsKey(k)))
            plugin.Characters.SetCustomAvatar(key, null);

        foreach (var (key, url) in after)
        {
            if (!before.TryGetValue(key, out var old) || old != url)
                plugin.Characters.SetCustomAvatar(key, url);
        }
    }

}
