using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Cordi.Configuration;

public enum PopupCorner
{
    TopLeft,
    TopCenter,
    TopRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
}

public enum PopupFormat
{
    Merge,
    Separate,
    Stack,
}

public enum PopupGrouping
{
    PerChannel,
    Everything,
}

public enum PopupKind
{
    Test,
    Mention,
    ChannelMessage,
    BotConnected,
    BotConnectionLost,
    BotCannotConnect,
    DiscordSendFailed,
    RelaySent,
    RelayFailed,
    TellThreadCreated,
    PartyMember,
    PartyFull,
    ExtraChatDiscovered,
    ExtraChatSynced,
    TranslationFailing,
    Updated,
    ErrorsLogged,
    AudioDevice,
    Lodestone,
    SlashCommands,
}

[Serializable]
public class NotificationConfig
{
    public bool Enabled { get; set; }
    public PopupCorner Corner { get; set; } = PopupCorner.BottomRight;
    public float OffsetX { get; set; } = 20f;
    public float OffsetY { get; set; } = 300f;
    public float Width { get; set; } = 300f;
    public float DurationSeconds { get; set; } = 5f;
    public int MaxShown { get; set; } = 4;
    public PopupFormat Format { get; set; } = PopupFormat.Merge;
    public PopupGrouping Grouping { get; set; } = PopupGrouping.PerChannel;

    public bool QuietInCombat { get; set; }
    public bool QuietInDuty { get; set; }
    public bool QuietInCutscene { get; set; }

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public HashSet<PopupKind> Disabled { get; set; } =
        [PopupKind.RelaySent, PopupKind.PartyMember, PopupKind.PartyFull, PopupKind.ErrorsLogged];

    public string LastSeenVersion { get; set; } = string.Empty;

    public bool IsOn(PopupKind kind) => !Disabled.Contains(kind);

    public void Set(PopupKind kind, bool on)
    {
        if (on) Disabled.Remove(kind);
        else Disabled.Add(kind);
    }
}
