using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Text;

namespace Cordi.Configuration;

public enum ConversationSort
{
    Name,
    World,
    MessageCount,
    Recent,
}

[Serializable]
public class ChatConfig
{
    public List<ChannelMapping> Mappings { get; set; } = new();
    public Dictionary<string, string> TellThreadMappings { get; set; } = new();
    public Dictionary<string, string> CustomAvatars { get; set; } = new();
    public Dictionary<string, ExtraChatConnection> ExtraChatMappings { get; set; } = new();

    public bool ShouldSerializeTellThreadMappings() => !ConfigOffload.Characters;

    public bool ShouldSerializeCustomAvatars() => !ConfigOffload.Characters;

    public bool EnableTellNotification { get; set; } = false;
    public string TellNotificationChannelId { get; set; } = "";
    public int TellNotificationCooldownSeconds { get; set; } = 300;
    public ConversationSort ConversationSort { get; set; } = ConversationSort.Name;

    public ChannelMapping? MappingFor(XivChatType chatType) =>
        Mappings.FirstOrDefault(m => m.GameChatType == chatType);

    public void SetMapping(XivChatType chatType, string? channelId)
    {
        Assign(chatType, channelId);

        if (chatType == XivChatType.TellIncoming) Assign(XivChatType.TellOutgoing, channelId);
    }

    private void Assign(XivChatType chatType, string? channelId)
    {
        var mapping = MappingFor(chatType);

        if (string.IsNullOrEmpty(channelId))
        {
            if (mapping != null) Mappings.Remove(mapping);
            return;
        }

        if (mapping != null) mapping.DiscordChannelId = channelId;
        else Mappings.Add(new ChannelMapping { GameChatType = chatType, DiscordChannelId = channelId });
    }

    public bool AddExtraChatMapping(string label, ExtraChatConnection connection)
    {
        if (string.IsNullOrWhiteSpace(label) || ExtraChatMappings.ContainsKey(label)) return false;

        ExtraChatMappings[label] = connection;
        return true;
    }
}

[Serializable]
public class ExtraChatConnection
{
    public string? DiscordChannelId { get; set; } = "";
    public int ExtraChatNumber { get; set; } = 0;
    public string? ExtraChatGuid { get; set; }
}
