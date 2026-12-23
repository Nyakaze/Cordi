using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Configuration;
using Cordi.Domain;
using Dalamud.Game.Text;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxService
{
    public const string GeneralChannelName = "General";
    public const string NewChannelName = "New Channel";

    public static bool IsGeneralChannel(ChatboxChannelConfig channel) =>
        string.Equals(channel.Name, GeneralChannelName, StringComparison.OrdinalIgnoreCase);

    public ChatboxChannelConfig AddChannel() =>
        Append(new ChatboxChannelConfig { Name = NewChannelName, Order = Config.Channels.Count });

    public ChatboxChannelConfig AddSeparator() =>
        Append(new ChatboxChannelConfig { Name = string.Empty, IsSeparator = true, Order = Config.Channels.Count });

    private ChatboxChannelConfig Append(ChatboxChannelConfig channel)
    {
        Config.Channels.Add(channel);
        SaveChannels();
        return channel;
    }

    public ChatboxChannelConfig CreateGeneralChannel()
    {
        var general = Config.Channels.FirstOrDefault(IsGeneralChannel);

        if (general == null)
        {
            general = new ChatboxChannelConfig { Name = GeneralChannelName };
            Config.Channels.Insert(0, general);
        }

        general.ShortLabel = string.Empty;
        general.Enabled = true;
        general.ShowInNav = true;
        general.IsSeparator = false;
        general.Order = 0;
        general.SendGameChatTypes.Clear();
        general.ActiveSendGameChatType = XivChatType.None;
        general.MuteNotifications = true;
        general.TreatAllAsMention = false;
        general.MaxMessages = 5000;
        general.PersistHistory = false;
        general.FilterAdvertisements = true;
        general.GameChatTypes = ChatTypes.GeneralChannelTypes();

        SaveChannels();
        return general;
    }

    public void OpenChannel(string id)
    {
        if (GetChannel(id) == null) return;

        if (IsConversationDetached(id))
        {
            _conversationWindows.Value?.Focus(id);
            return;
        }

        SetActiveChannel(id);
        if (_window.Value is { } window) window.IsOpen = true;
    }

    public void RemoveChannel(string id)
    {
        if (Config.Channels.RemoveAll(c => c.Id == id) == 0) return;

        SaveChannels();
    }

    public void MoveChannel(int from, int to)
    {
        var channels = Config.Channels;
        if (from < 0 || from >= channels.Count || to < 0 || to >= channels.Count || from == to) return;

        var moved = channels[from];
        channels.RemoveAt(from);
        channels.Insert(to, moved);

        for (var i = 0; i < channels.Count; i++)
            channels[i].Order = i;

        SaveChannels();
    }

    public void SortChannelsByOrder()
    {
        Config.Channels.Sort((a, b) => a.Order.CompareTo(b.Order));
        SaveChannels();
    }

    public void SetChannelEnabled(ChatboxChannelConfig channel, bool enabled)
    {
        channel.Enabled = enabled;
        SaveChannels();
    }

    public bool SetChannelChatTypes(ChatboxChannelConfig channel, IReadOnlyList<XivChatType> types, bool enabled)
    {
        var changed = false;

        foreach (var type in types)
            changed |= ApplyChatType(channel, type, enabled);

        if (changed) SaveChannels();
        return changed;
    }

    private static bool ApplyChatType(ChatboxChannelConfig channel, XivChatType type, bool enabled)
    {
        if (channel.GameChatTypes.Contains(type) == enabled) return false;

        if (enabled) channel.GameChatTypes.Add(type);
        else channel.GameChatTypes.Remove(type);

        if (!ChatTypes.IsTell(type)) return true;

        if (!enabled) channel.GameChatTypes.Remove(XivChatType.TellOutgoing);
        else if (!channel.GameChatTypes.Contains(XivChatType.TellOutgoing)) channel.GameChatTypes.Add(XivChatType.TellOutgoing);

        return true;
    }

    public void ToggleSendType(ChatboxChannelConfig channel, XivChatType type)
    {
        if (!channel.SendGameChatTypes.Remove(type))
            channel.SendGameChatTypes.Add(type);

        if (!channel.SendGameChatTypes.Contains(channel.ActiveSendGameChatType))
            channel.ActiveSendGameChatType = XivChatType.None;

        _config.Save();
    }

    public void SetExtraChatChannel(ChatboxChannelConfig channel, string label)
    {
        channel.ExtraChatChannel = label;
        _config.Save();
    }

    private void SaveChannels()
    {
        _config.Save();
        RebuildChannels();
    }
}
