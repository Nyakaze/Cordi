using System;

namespace Cordi.Services;

public sealed class UpdateService(Configuration.Configuration config)
{
    public static string RunningVersion => typeof(UpdateService).Assembly.GetName().Version!.ToString();

    public bool FirstInstall { get; private set; }

    public bool JustUpdated { get; private set; }

    public string PreviousVersion { get; private set; } = string.Empty;

    public void Check(string current)
    {
        PreviousVersion = config.Notifications.LastSeenVersion;
        FirstInstall = PreviousVersion.Length == 0 && config.IsNew;
        JustUpdated = PreviousVersion.Length == 0 ? !config.IsNew : IsNewer(current, PreviousVersion);

        if (PreviousVersion == current) return;

        config.Notifications.LastSeenVersion = current;
        config.RequestSave();
    }

    private static bool IsNewer(string current, string previous) =>
        Version.TryParse(current, out var now) && Version.TryParse(previous, out var before) && now > before;
}
