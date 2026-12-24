using System;
using System.Linq;
using System.Collections.Generic;
using System.Numerics;
using Cordi.Domain;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private const string LinkPopupId = "##cordi-link-popup";

    private ContentSegment? _linkPopupSegment;
    private Player? _linkPopupPlayer;
    private XivChatType _linkPopupChatType;
    private bool _openLinkPopup;

    private bool _itemTooltipOpen;
    private uint _itemTooltipId;
    private uint _itemHoverFrames;
    private uint _itemHoverSeen;

    private void DrawGameLink(ChatboxMessage message, ContentSegment segment)
    {
        var color = segment.Color ?? DefaultLinkColor(segment.LinkKind);
        bool hovered;
        bool clicked;

        if (segment.LinkKind == GameLinkKind.Player)
        {
            clicked = _flow.Pill(segment.Text, DimColor(color, 0.28f), color, _theme.Radius(0.35f), out hovered, true);
        }
        else
        {
            var icon = segment.Link is ItemPayload linked ? ItemIcon(linked) : null;
            clicked = _flow.LinkChip(segment.Text, icon, color, out hovered);
        }

        if (!hovered || !ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)) return;

        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        HoverGameLink(segment);

        if (HasLinkPopup(segment.LinkKind) && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            OpenLinkPopup(message, segment);
            return;
        }

        if (clicked) LeftClickGameLink(message, segment);
    }

    private static bool HasLinkPopup(GameLinkKind kind) =>
        kind is not (GameLinkKind.PartyFinder or GameLinkKind.PartyFinderNotification);

    private Vector4 DefaultLinkColor(GameLinkKind kind) => kind switch
    {
        GameLinkKind.Item => UiTheme.LinkItem,
        GameLinkKind.Status => UiTheme.LinkStatus,
        GameLinkKind.Map => UiTheme.LinkMap,
        GameLinkKind.Quest => UiTheme.LinkQuest,
        GameLinkKind.Player => UiTheme.LinkPlayer,
        _ => Lighten(_theme.Accent),
    };

    private void LeftClickGameLink(ChatboxMessage message, ContentSegment segment)
    {
        switch (segment.LinkKind)
        {
            case GameLinkKind.Map when segment.Link is MapLinkPayload map:
                Service.GameGui.OpenMapWithMapLink(map);
                break;

            case GameLinkKind.Quest when segment.Link is QuestPayload quest:
                OpenQuestLog(quest);
                break;

            case GameLinkKind.Plugin when segment.Link is DalamudLinkPayload plugin:
                InvokePluginLink(message, plugin);
                break;

            case GameLinkKind.PartyFinder:
                OpenPartyFinderListing(segment.LinkId);
                break;

            case GameLinkKind.PartyFinderNotification:
                OpenPartyFinder();
                break;

            case GameLinkKind.Achievement:
                OpenAchievement(segment.LinkId);
                break;

            default:
                OpenLinkPopup(message, segment);
                break;
        }
    }

    private void OpenLinkPopup(ChatboxMessage message, ContentSegment segment)
    {
        _linkPopupSegment = segment;
        _linkPopupChatType = message.GameChatType;
        _linkPopupPlayer = segment.Link is PlayerPayload payload ? ResolvePayloadPlayer(message, payload) : null;

        _openLinkPopup = true;
    }

    private static Player ResolvePayloadPlayer(ChatboxMessage message, PlayerPayload payload)
    {
        var sameAuthor = string.Equals(message.AuthorName, payload.PlayerName, StringComparison.Ordinal);

        return Player.FromChatSource(
            payload.PlayerName,
            payload.World.ValueNullable?.Name.ExtractText() ?? string.Empty,
            (ushort)payload.World.RowId,
            sameAuthor ? message.SenderContentId : 0,
            sameAuthor ? message.SenderAccountId : 0);
    }

    private void OpenPlayerPopup(ChatboxMessage message)
    {
        var player = Player.FromChatSource(
            message.AuthorName,
            message.AuthorWorld,
            message.SenderWorldId,
            message.SenderContentId,
            message.SenderAccountId);

        if (player.Name.Length == 0) return;

        _linkPopupSegment = null;
        _linkPopupChatType = message.GameChatType;
        _linkPopupPlayer = player;
        _openLinkPopup = true;
    }

    private void HoverGameLink(ContentSegment segment)
    {
        switch (segment.LinkKind)
        {
            case GameLinkKind.Item when segment.Link is ItemPayload item:
                Service.GameGui.HoveredItem = item.IsHQ
                    ? item.ItemId | 0x1_0000_0000UL
                    : item.ItemId;
                HoverItemTooltip(item);
                break;

            case GameLinkKind.Status when segment.Link is StatusPayload status:
                DrawStatusTooltip(status);
                break;

            case GameLinkKind.Map:
                ImGui.SetTooltip("Left-click to open map\nRight-click for more options");
                break;

            case GameLinkKind.Quest:
                ImGui.SetTooltip("Left-click to open the quest journal\nRight-click for more options");
                break;

            case GameLinkKind.PartyFinder:
            case GameLinkKind.PartyFinderNotification:
                ImGui.SetTooltip("Left-click to open Party Finder");
                break;

            case GameLinkKind.Achievement:
                ImGui.SetTooltip("Left-click to open the achievement\nRight-click for more options");
                break;

            case GameLinkKind.Plugin:
                ImGui.SetTooltip("Left-click to follow this plugin link\nRight-click for more options");
                break;
        }
    }

    private void DrawStatusTooltip(StatusPayload payload)
    {
        var status = payload.Status.ValueNullable;
        if (status == null) return;

        using (ImRaii.Tooltip())
        {
            var icon = Service.TextureProvider.GetFromGameIcon(new GameIconLookup(status.Value.Icon)).GetWrapOrDefault();
            if (icon != null)
            {
                var size = _theme.Scaled(UiTheme.LinkTooltipIconSize);
                ImGui.Image(icon.Handle, new Vector2(size, size));
                ImGui.SameLine(0, _theme.Gap());
            }

            ImGui.BeginGroup();
            ImGui.TextColored(UiTheme.LinkStatus, status.Value.Name.ExtractText());
            ImGui.TextColored(_theme.MutedText, "Status Effect / Buff");
            ImGui.EndGroup();

            var description = status.Value.Description.ExtractText();
            if (!string.IsNullOrWhiteSpace(description))
            {
                ImGui.Separator();
                ImGui.PushTextWrapPos(_theme.Scaled(UiTheme.LinkTooltipWrapWidth));
                ImGui.TextColored(_theme.Text, description);
                ImGui.PopTextWrapPos();
            }
        }
    }

    private void HoverItemTooltip(ItemPayload payload)
    {
        if (_itemTooltipOpen && _itemTooltipId == payload.RawItemId)
        {
            _itemHoverSeen = _itemHoverFrames;
            return;
        }

        _itemTooltipOpen = true;
        _itemTooltipId = payload.RawItemId;
        _itemHoverFrames = 0;
        _itemHoverSeen = 0;

        OpenItemTooltip(payload.RawItemId, IsEventItem(payload));
    }

    private void UpdateItemTooltip()
    {
        if (!_itemTooltipOpen) return;
        if (++_itemHoverFrames - _itemHoverSeen <= 1) return;

        ForceCloseItemTooltip();
    }

    private void ForceCloseItemTooltip()
    {
        if (!_itemTooltipOpen) return;

        CloseItemTooltip();
        _itemTooltipOpen = false;
        _itemTooltipId = 0;
        _itemHoverFrames = 0;
        _itemHoverSeen = 0;
    }

    private static unsafe void OpenItemTooltip(uint itemId, bool eventItem)
    {
        var stage = AtkStage.Instance();
        var agent = AgentItemDetail.Instance();
        var addon = (AtkUnitBase*)Service.GameGui.GetAddonByName("ItemDetail").Address;

        if (stage == null || agent == null || addon == null) return;

        agent->DetailKind = eventItem ? DetailKind.KeyItem : DetailKind.Item;
        agent->TypeOrId = itemId;
        agent->Index = 0;
        agent->Flag1 &= 0xEF;
        agent->ItemId = itemId;
        agent->Flag2 = 1;
        agent->Flag3 = 0;
        agent->AddonId = addon->Id;

        stage->TooltipManager.TooltipType |= 2;
        addon->Show(false, 15);
    }

    private static unsafe void CloseItemTooltip()
    {
        var addon = (AtkUnitBase*)Service.GameGui.GetAddonByName("ItemDetail").Address;
        if (addon != null) addon->Hide(true, false, 0);

        var agent = AgentItemDetail.Instance();
        if (agent == null) return;

        var eventData = stackalloc AtkValue[1];
        var values = stackalloc AtkValue[1];
        values->Type = AtkValueType.Int;
        values->Int = -1;

        agent->ReceiveEvent(eventData, values, 1, 1);
    }

    private void DrawLinkPopup()
    {
        if (_openLinkPopup)
        {
            _openLinkPopup = false;
            ImGui.OpenPopup(LinkPopupId);
        }

        var segment = _linkPopupSegment;
        var player = _linkPopupPlayer;
        if (segment == null && player == null) return;

        using var menuStyle = _theme.ContextMenuScope();
        using var popup = ImRaii.Popup(LinkPopupId);
        if (!popup) return;

        if (player != null)
        {
            DrawPlayerPopup(player);
            return;
        }

        if (segment!.Link is ItemPayload item) DrawItemPopup(segment, item);
        else if (segment.Kind == SegmentKind.Emote) DrawEmotePopup(segment);
        else DrawGenericLinkPopup(segment);
    }

    private void DrawItemPopup(ContentSegment segment, ItemPayload payload)
    {
        var info = ItemInfoFor(payload);
        var name = ItemName(segment, payload);
        var caption = payload.IsHQ ? $"{info.Category}  ·  High Quality" : info.Category;

        _theme.MenuHeader(name, segment.Color ?? DefaultLinkColor(GameLinkKind.Item), ItemIcon(payload), caption);

        if (info.Known)
        {
            if (info.Equippable)
            {
                if (_theme.MenuItem("Try On", FontAwesomeIcon.Tshirt)) TryOnItem(payload.RawItemId);
                if (_theme.MenuItem("Item Comparison", FontAwesomeIcon.BalanceScale)) CompareItem(payload.RawItemId);
            }

            if (info.Craftable && _theme.MenuItem("Search Recipes", FontAwesomeIcon.Hammer))
                SearchRecipesUsingItem(payload.ItemId);

            if (_theme.MenuItem("Search for Item", FontAwesomeIcon.Search)) SearchForItem(payload.RawItemId);
            ImGui.Separator();
        }

        if (_theme.MenuItem("Link in Game Chat", FontAwesomeIcon.Link)) LinkItem(payload.RawItemId);
        if (_theme.MenuItem("Insert in Input", FontAwesomeIcon.Keyboard)) InsertText(name);
        if (_theme.MenuItem("Copy Item Name", FontAwesomeIcon.Copy)) ImGui.SetClipboardText(name);

        if (!info.Known) return;

        ImGui.Separator();

        if (info.Marketable && _theme.MenuItem("Market Prices on Universalis", FontAwesomeIcon.ChartLine))
            OpenLink($"https://universalis.app/market/{payload.ItemId}");

        if (_theme.MenuItem("Open in Garland Tools", FontAwesomeIcon.Globe))
            OpenLink($"https://www.garlandtools.org/db/#item/{payload.ItemId}");
    }

    private bool IsTwitchEmote(ContentSegment segment) =>
        Chatbox.TwitchEmotes.TryGet(segment.Text, out var emote) && emote.Url == segment.ImageUrl;

    private void DrawEmotePopup(ContentSegment segment)
    {
        _theme.MenuHeader(segment.Text, _theme.Accent);

        if (_theme.MenuItem("Insert in Input", FontAwesomeIcon.Keyboard)) InsertText(segment.Text, segment.ImageUrl);
        if (_theme.MenuItem("Always Show as Text", FontAwesomeIcon.Font)) Chatbox.ShowEmoteAsText(segment.Text);
    }

    private void DrawGenericLinkPopup(ContentSegment segment)
    {
        _theme.MenuHeader(segment.Text, segment.Color ?? DefaultLinkColor(segment.LinkKind));

        if (_theme.MenuItem("Insert in Input", FontAwesomeIcon.Keyboard)) InsertText(segment.Text);
        if (_theme.MenuItem("Copy Text", FontAwesomeIcon.Copy)) ImGui.SetClipboardText(segment.Text);
    }

    private readonly record struct ItemLinkInfo(string Name, string Category, uint Icon, bool Known, bool Equippable, bool Craftable, bool Marketable);

    private readonly Dictionary<uint, ItemLinkInfo> _itemInfo = new();

    private ItemLinkInfo ItemInfoFor(ItemPayload payload)
    {
        if (_itemInfo.TryGetValue(payload.RawItemId, out var info)) return info;

        if (IsEventItem(payload))
        {
            var row = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.EventItem>()?.GetRowOrDefault(payload.ItemId);
            info = new ItemLinkInfo(row?.Name.ExtractText() ?? string.Empty, "Key Item", row?.Icon ?? 0, false, false, false, false);
        }
        else if (Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()?.GetRowOrDefault(payload.ItemId) is { } row)
        {
            info = new ItemLinkInfo(
                row.Name.ExtractText(),
                row.ItemUICategory.ValueNullable?.Name.ExtractText() ?? "Item",
                row.Icon,
                true,
                row.EquipSlotCategory.RowId != 0,
                row.ItemSearchCategory.ValueNullable?.Category == 3,
                row.ItemSearchCategory.RowId != 0);
        }
        else
        {
            info = new ItemLinkInfo(string.Empty, "Item", 0, false, false, false, false);
        }

        _itemInfo[payload.RawItemId] = info;
        return info;
    }

    private IDalamudTextureWrap? ItemIcon(ItemPayload payload)
    {
        var icon = ItemInfoFor(payload).Icon;
        return icon == 0
            ? null
            : Service.TextureProvider.GetFromGameIcon(new GameIconLookup(icon, payload.IsHQ)).GetWrapOrDefault();
    }

    private static bool IsEventItem(ItemPayload payload) => payload.RawItemId >= 2_000_000;

    private string ItemName(ContentSegment segment, ItemPayload payload)
    {
        var sheetName = ItemInfoFor(payload).Name;
        if (!string.IsNullOrEmpty(sheetName)) return sheetName;

        var text = segment.Text;
        if (text.Length >= 2 && text[0] == '[' && text[^1] == ']') text = text[1..^1];
        return text.TrimStart('\ue0bb').TrimEnd('\ue03c', '\ue03d').Trim();
    }

    private static void InvokePluginLink(ChatboxMessage message, DalamudLinkPayload link)
    {
        var source = message.Source;
        if (source == null) return;

        var start = source.Payloads.IndexOf(link);
        if (start < 0) return;

        var end = source.Payloads.IndexOf(RawPayload.LinkTerminator, start);
        if (end < 0) return;

        if (!Service.Chat.RegisteredLinkHandlers.TryGetValue((link.Plugin, link.CommandId), out var handler))
            return;

        var payloads = source.Payloads.Skip(start).Take(end - start + 1).ToList();
        Service.Framework.RunOnTick(() => handler.Invoke(link.CommandId, new SeString(payloads)));
    }

    private static unsafe void OpenQuestLog(QuestPayload payload)
    {
        var quest = payload.Quest.ValueNullable;
        if (quest == null) return;

        var journal = AgentQuestJournal.Instance();
        if (journal != null) journal->OpenForQuest(payload.Quest.RowId & 0xFFFF, 1);
    }

    private static unsafe void OpenPartyFinderListing(uint listingId)
    {
        var lfg = AgentLookingForGroup.Instance();
        if (lfg != null) lfg->OpenListing(listingId);
    }

    private static unsafe void OpenPartyFinder()
    {
        var lfg = AgentLookingForGroup.Instance();
        if (lfg == null || lfg->IsAgentActive()) return;

        lfg->Show();
    }

    private static unsafe void OpenAchievement(uint achievementId)
    {
        var agent = AgentAchievement.Instance();
        if (agent != null) agent->OpenById(achievementId);
    }

    private static unsafe void TryOnItem(uint itemId) =>
        AgentTryon.TryOn(0xFF, itemId, 0);

    private static unsafe void CompareItem(uint itemId)
    {
        var agent = AgentItemComp.Instance();
        if (agent != null) agent->CompareItem(0x4D, itemId, 0, 0);
    }

    private static unsafe void SearchRecipesUsingItem(uint itemId)
    {
        var agent = AgentRecipeProductList.Instance();
        if (agent != null) agent->SearchForRecipesUsingItem(itemId);
    }

    private static unsafe void SearchForItem(uint itemId)
    {
        var module = ItemFinderModule.Instance();
        if (module != null) module->SearchForItem(itemId);
    }

    private static unsafe void LinkItem(uint itemId)
    {
        var agent = AgentChatLog.Instance();
        if (agent != null) agent->LinkItem(itemId);
    }
}
