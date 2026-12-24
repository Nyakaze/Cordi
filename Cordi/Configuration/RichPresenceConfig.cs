using System;

namespace Cordi.Configuration;

[Serializable]
public class RichPresenceConfig
{
    public bool Enabled { get; set; }

    public string Details { get; set; } = "{character} «{fc}»";
    public string State { get; set; } = "{world}";
    public string LargeText { get; set; } = "{location} {ward}";
    public string SmallText { get; set; } = "{job_short} Lv. {level}";

    public bool ShowName { get; set; } = true;
    public bool ShowWorld { get; set; } = true;
    public bool ShowLocation { get; set; } = true;

    public bool ShowParty { get; set; } = true;
    public bool ShowElapsed { get; set; } = true;
    public bool ShowJobIcon { get; set; } = true;
    public bool ShowAfk { get; set; } = true;
    public bool HideWhenAfk { get; set; }
    public bool HideInCutscenes { get; set; }
}
