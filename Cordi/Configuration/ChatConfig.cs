using System;
using System.Collections.Generic;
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
}

[Serializable]
public class ExtraChatConnection
{
    public string? DiscordChannelId { get; set; } = "";
    public int ExtraChatNumber { get; set; } = 0;
    public string? ExtraChatGuid { get; set; }
}
