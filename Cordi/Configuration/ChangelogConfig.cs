using System;

namespace Cordi.Configuration;

[Serializable]
public class ChangelogConfig
{
    public bool ShowAfterUpdate { get; set; } = true;
    public bool Pending { get; set; }
    public string LastSeenEntry { get; set; } = string.Empty;
}
