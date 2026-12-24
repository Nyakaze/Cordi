using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Cordi.Configuration;
using Cordi.Core;
using Dalamud.Game.ClientState.Conditions;

namespace Cordi.Services;

public enum ChangelogKind
{
    Added,
    Changed,
    Fixed,
    Removed,
}

public sealed record ChangelogEntry(ChangelogKind Kind, string Text, string Location);

public sealed record ChangelogFeature(string Name, IReadOnlyList<ChangelogEntry> Entries);

public sealed record ChangelogVersion(string Name, string Date, IReadOnlyList<ChangelogFeature> Features);

public sealed partial class ChangelogService(
    Configuration.Configuration config,
    UpdateService updates,
    NotificationManager notifications,
    IReadOnlyList<ChangelogVersion>? versions = null)
{
    private const string ResourceName = "Cordi.CHANGELOG.md";
    private const string DefaultFeature = "General";

    private static readonly ConditionFlag[] BusyConditions =
    [
        ConditionFlag.InCombat,
        ConditionFlag.BoundByDuty,
        ConditionFlag.BoundByDuty56,
        ConditionFlag.BoundByDuty95,
        ConditionFlag.BetweenAreas,
        ConditionFlag.BetweenAreas51,
    ];

    public IReadOnlyList<ChangelogVersion> Versions { get; } = versions ?? Load();

    public int NewCount { get; private set; }

    private ChangelogConfig Settings => config.Changelog;

    public void Start(string current, Action open)
    {
        if (updates.JustUpdated)
        {
            Settings.Pending = true;
            config.RequestSave();
            notifications.Add(PopupKind.Updated, "Cordi updated", $"Now on {current}", CordiNotificationType.Success, open);
        }
        else if (updates.FirstInstall)
        {
            RememberNewest();
        }
    }

    public bool ShouldOpen() =>
        Settings.Pending
        && Settings.ShowAfterUpdate
        && CountUnseen() > 0
        && Service.ClientState.IsLoggedIn
        && !BusyConditions.Any(flag => Service.Condition[flag])
        && !CordiPlugin.CinematicActive;

    public void MarkShown()
    {
        if (!Settings.Pending) return;

        NewCount = CountUnseen();
        Settings.Pending = false;
        RememberNewest();
    }

    public void SetShowAfterUpdate(bool on)
    {
        Settings.ShowAfterUpdate = on;
        config.RequestSave();
    }

    private void RememberNewest()
    {
        if (Versions.Count > 0) Settings.LastSeenEntry = Versions[0].Name;
        config.RequestSave();
    }

    private int CountUnseen()
    {
        for (var i = 0; i < Versions.Count; i++)
            if (Versions[i].Name == Settings.LastSeenEntry) return i;

        return Math.Min(1, Versions.Count);
    }

    private static IReadOnlyList<ChangelogVersion> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream == null) return [];

        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public static IReadOnlyList<ChangelogVersion> Parse(string markdown)
    {
        var parsed = new List<(string Name, string Date, List<(string Name, List<ChangelogEntry> Entries)> Features)>();

        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();

            if (VersionHeading().Match(line) is { Success: true } version)
            {
                parsed.Add((version.Groups["name"].Value, version.Groups["date"].Value, []));
                continue;
            }

            if (parsed.Count == 0) continue;
            var features = parsed[^1].Features;

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                features.Add((line[4..].Trim(), []));
            }
            else if (line.StartsWith('-') && line[1..].Trim() is { Length: > 0 } text)
            {
                if (features.Count == 0) features.Add((DefaultFeature, []));
                features[^1].Entries.Add(ParseEntry(text));
            }
        }

        return parsed
            .Select(v => new ChangelogVersion(v.Name, v.Date, v.Features
                .Where(f => f.Entries.Count > 0)
                .Select(f => new ChangelogFeature(f.Name, f.Entries))
                .ToArray()))
            .Where(v => v.Features.Count > 0)
            .ToArray();
    }

    private static ChangelogEntry ParseEntry(string line)
    {
        var kind = ChangelogKind.Changed;

        if (KindMarker().Match(line) is { Success: true } marker)
        {
            kind = KindOf(marker.Groups["kind"].Value);
            line = line[marker.Length..];
        }

        var parts = line.Replace("**", string.Empty).Replace("`", string.Empty).Split(" -> ", StringSplitOptions.TrimEntries);
        return new ChangelogEntry(kind, parts[0], string.Join(" › ", parts.Skip(1)));
    }

    private static ChangelogKind KindOf(string marker) => marker.ToUpperInvariant() switch
    {
        "ADDED" or "NEW" or "NEW UI" => ChangelogKind.Added,
        "FIXED" => ChangelogKind.Fixed,
        "REMOVED" => ChangelogKind.Removed,
        _ => ChangelogKind.Changed,
    };

    [GeneratedRegex(@"^## +\[?(?<name>[^\]\s]+)\]?(\([^)]*\))?( +\((?<date>[^)]*)\))?")]
    private static partial Regex VersionHeading();

    [GeneratedRegex(@"^\*\*(?<kind>[^*:]+):\*\*\s*")]
    private static partial Regex KindMarker();
}
