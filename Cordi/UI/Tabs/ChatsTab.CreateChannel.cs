using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Cordi.Services.Discord;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Crovus.Models;
using Crovus.Rest;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace Cordi.UI.Tabs;

public partial class ChatsTab
{
    private const string CreateChannelPopup = "##create-mapped-channel";
    private const string TopPosition = "top";

    private Action<string>? createApply;
    private bool createIsForum;
    private bool createOpenPending;
    private string createLabel = string.Empty;
    private string createName = string.Empty;
    private string createCategory = string.Empty;
    private string createAfter = TopPosition;
    private string createError = string.Empty;
    private IReadOnlyList<DiscordChannel>? createChannels;
    private Task? createTask;
    private volatile string? createdChannelId;

    private void OpenCreateChannel(string label, bool isForum, Action<string> apply)
    {
        if (createTask is { IsCompleted: false })
            return;

        createApply = apply;
        createIsForum = isForum;
        createLabel = label;
        createName = ChannelSlug(isForum ? $"{label}s" : label);
        createCategory = string.Empty;
        createAfter = TopPosition;
        createError = string.Empty;
        createChannels = null;
        createTask = null;
        createdChannelId = null;
        createOpenPending = true;

        _ = LoadCreateChannelsAsync();
    }

    private async Task LoadCreateChannelsAsync()
    {
        try
        {
            var channels = await plugin.DiscordSetup.GetGuildChannelsAsync();
            createAfter = LastSiblingKey(channels, null);
            createChannels = channels;
        }
        catch (Exception ex)
        {
            createError = ex.Message;
        }
    }

    private void DrawCreateChannelDialog()
    {
        if (createOpenPending)
        {
            createOpenPending = false;
            theme.OpenConfirmDialog(CreateChannelPopup);
        }

        bool close = false;

        if (createdChannelId is { } createdId)
        {
            createdChannelId = null;
            createApply?.Invoke(createdId);
            close = true;
        }

        bool busy = createTask is { IsCompleted: false };
        bool ready = createChannels != null && !busy && ChannelSlug(createName).Length > 0;

        var result = theme.FormDialog(
            CreateChannelPopup,
            createIsForum ? $"New forum channel for {createLabel}" : $"New channel for {createLabel}",
            "Cordi creates the channel and its webhook, then maps it to this chat type.",
            busy ? "Creating..." : "Create",
            "Cancel",
            icon: createIsForum ? FontAwesomeIcon.Comments : FontAwesomeIcon.Hashtag,
            accent: theme.Accent,
            drawBody: DrawCreateChannelBody,
            confirmEnabled: ready,
            closeOnConfirm: false,
            close: close,
            width: UiTheme.FormDialogWidth);

        if (result == UiConfirmResult.Confirmed && ready)
            createTask = CreateMappedChannelAsync();
    }

    private void DrawCreateChannelBody(float width)
    {
        theme.MutedLabel("Name");
        theme.TextInput("##create-channel-name", ImGui.GetCursorScreenPos(), width, ref createName, 100, "channel-name");

        if (createChannels is not { } channels)
        {
            theme.SpacerY(0.3f);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(createError.Length > 0 ? UiTheme.ColorDangerText : theme.MutedText,
                createError.Length > 0 ? createError : "Loading channels...");
            ImGui.PopTextWrapPos();
            return;
        }

        var categoryItems = new List<DropdownItem> { new() { Key = string.Empty, Label = "No category" } };
        categoryItems.AddRange(DiscordSetupService.Categories(channels)
            .Select(c => new DropdownItem { Key = c.Id.ToString(), Label = c.Name }));

        theme.SpacerY(0.3f);
        theme.MutedLabel("Category");
        theme.OptionPicker("create-channel-category", createCategory, categoryItems, key =>
        {
            createCategory = key;
            createAfter = LastSiblingKey(channels, ParseChannelId(key));
        }, width);

        var positionItems = new List<DropdownItem> { new() { Key = TopPosition, Label = "At the top" } };
        positionItems.AddRange(DiscordSetupService.TextSiblings(channels, ParseChannelId(createCategory))
            .Select(c => new DropdownItem { Key = c.Id.ToString(), Label = $"After #{c.Name}" }));

        theme.SpacerY(0.3f);
        theme.MutedLabel("Position");
        theme.OptionPicker("create-channel-position", createAfter, positionItems, key => createAfter = key, width);

        if (createError.Length == 0)
            return;

        theme.SpacerY(0.3f);
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(UiTheme.ColorDangerText, createError);
        ImGui.PopTextWrapPos();
    }

    private async Task CreateMappedChannelAsync()
    {
        createError = string.Empty;

        try
        {
            var created = await plugin.DiscordSetup.CreateChannelAsync(
                ChannelSlug(createName),
                createIsForum ? ChannelType.GuildForum : ChannelType.GuildText,
                ParseChannelId(createCategory),
                createAfter == TopPosition ? null : ParseChannelId(createAfter));

            createdChannelId = created.Id.ToString();
        }
        catch (DiscordRestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            createError = "The bot may not create channels here. Use Invite under Settings -> Discord to grant Manage Channels.";
        }
        catch (Exception ex)
        {
            createError = ex.Message;
        }
    }

    private static string LastSiblingKey(IReadOnlyList<DiscordChannel> channels, Snowflake? categoryId) =>
        DiscordSetupService.TextSiblings(channels, categoryId).LastOrDefault()?.Id.ToString() ?? TopPosition;

    private static Snowflake? ParseChannelId(string key) =>
        ulong.TryParse(key, out var id) ? new Snowflake(id) : null;

    private static string ChannelSlug(string name) =>
        string.Join('-', name.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
