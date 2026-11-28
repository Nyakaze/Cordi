using System;
using Cordi.Domain;
using Cordi.Services.Chatbox;
using Cordi.Services.Features;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private void DrawPlayerPopup(Player player)
    {
        var world = player.ResolveWorldName();
        var full = world.Length > 0 ? $"{player.Name}@{world}" : player.Name;

        _theme.MenuHeader(player.Name, DefaultLinkColor(GameLinkKind.Player), caption: world.Length > 0 ? world : string.Empty);

        DrawConversationEntry(player, world);

        if (_theme.MenuItem("Send Tell", FontAwesomeIcon.CommentDots)) InsertText($"/tell {full} ");

        DrawReplyEntry();

        if (!ChatboxPlayerActions.IsSelf(player))
        {
            DrawPartyEntries(player);

            if (ChatboxPlayerActions.IsMentor() && _theme.MenuItem("Invite to Novice Network", FontAwesomeIcon.Leaf))
                ChatboxPlayerActions.InviteToNoviceNetwork(player);

            if (ChatboxPlayerActions.CanMute(player) && _theme.MenuItem("Add to Mute List", FontAwesomeIcon.VolumeMute))
                ChatboxPlayerActions.AddToMuteList(player);

            if (world.Length > 0 && _plugin.GameBlacklist.Available && ChatboxPlayerActions.IsPublicWorld(player)
                && _theme.MenuItem("Add to Blacklist", FontAwesomeIcon.Ban))
                _plugin.GameBlacklist.Add(player.Name, world);
        }

        if (player.IsNearby)
        {
            if (_theme.MenuItem("Target", FontAwesomeIcon.Crosshairs)) ChatboxPlayerActions.Target(player);
            if (_theme.MenuItem("Examine", FontAwesomeIcon.Eye)) ChatboxPlayerActions.Examine(player);
        }

        if (ChatboxPlayerActions.CanOpenAdventurerPlate(player) && _theme.MenuItem("Adventurer Plate", FontAwesomeIcon.IdCard))
            ChatboxPlayerActions.OpenAdventurerPlate(player);

        ImGui.Separator();

        if (_theme.MenuItem("Insert in Input", FontAwesomeIcon.Keyboard)) InsertText(player.Name);
        if (_theme.MenuItem("Copy Name", FontAwesomeIcon.Copy)) ImGui.SetClipboardText(full);

        if (world.Length == 0) return;

        ImGui.Separator();

        if (_theme.MenuItem("Search on the Lodestone", FontAwesomeIcon.Globe))
            OpenLink($"https://na.finalfantasyxiv.com/lodestone/character/?q={Uri.EscapeDataString(player.Name)}&worldname={Uri.EscapeDataString(world)}");

        if (PlayerProfiles.FFLogsUrl(player) is { } fflogs && _theme.MenuItem("Open on FFLogs", FontAwesomeIcon.ChartBar))
            OpenLink(fflogs);

        if (_theme.MenuItem("Open on Tomestone", FontAwesomeIcon.Gem))
            PlayerProfiles.OpenTomestone(player);
    }

    private void DrawConversationEntry(Player player, string world)
    {
        if (!Chatbox.CanOpenConversationWith(player.Name, world)) return;

        var label = Chatbox.ConversationsInOwnWindow ? "Open DM in a Window" : "Open DM in the Chatbox";
        if (!_theme.MenuItem(label, FontAwesomeIcon.Envelope)) return;

        Chatbox.OpenConversationFor(player.Name, world);
    }

    private void DrawReplyEntry()
    {
        var type = _linkPopupChatType;
        if (type == XivChatType.None || !ChatboxService.IsSendTargetAvailable(type)) return;

        if (!_theme.MenuItem($"Reply in {ChatboxService.LabelFor(type)}", FontAwesomeIcon.Reply)) return;

        Config.LastSendChatType = type;
        _plugin.Config.RequestSave();
        _focusInput = true;
    }

    private void DrawPartyEntries(Player player)
    {
        if (!ChatboxPlayerActions.IsPartyLeader()) return;

        var member = ChatboxPlayerActions.FindPartyMember(player);
        if (member != null)
        {
            if (_theme.MenuItem("Promote", FontAwesomeIcon.Crown)) ChatboxPlayerActions.Promote(player, (ulong)member.ContentId);
            if (_theme.MenuItem("Kick from Party", FontAwesomeIcon.UserMinus)) ChatboxPlayerActions.Kick(player, (ulong)member.ContentId);
            return;
        }

        if (!ChatboxPlayerActions.CanInviteToParty(player)) return;
        if (_theme.MenuItem("Invite to Party", FontAwesomeIcon.UserPlus)) ChatboxPlayerActions.InviteToParty(player);
    }
}
