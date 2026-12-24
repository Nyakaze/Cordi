using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Cordi.Core;
using Cordi.Services;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Cordi.UI.Windows;

public sealed class ChangelogWindow : Window
{
    private readonly Configuration.Configuration _config;
    private readonly ChangelogService _changelog;
    private readonly UiTheme _theme = new();
    private readonly Panel _card;
    private readonly HashSet<string> _unfolded = new();

    public ChangelogWindow(Configuration.Configuration config, ChangelogService changelog)
        : base("What's new in Cordi")
    {
        _config = config;
        _changelog = changelog;
        _card = new Panel(_theme);

        Size = new Vector2(620f, 650f);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460f, 320f),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override bool DrawConditions() => !CordiPlugin.CinematicActive;

    public override void OnOpen() => _changelog.MarkShown();

    public override void PreDraw()
    {
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.FirstUseEver, new Vector2(0.5f));
        _theme.PushWindow();
    }

    public override void PostDraw() => _theme.PopWindow();

    public override void Draw()
    {
        _theme.ApplyFontScale();

        var footerHeight = _theme.Scaled(UiTheme.ControlHeight) + _theme.Gap(1.5f);

        using (var list = ImRaii.Child("##changelog-list", new Vector2(0f, -footerHeight)))
        {
            if (list) DrawVersions();
        }

        DrawFooter();
    }

    private void DrawVersions()
    {
        _theme.ApplyFontScale();

        var versions = _changelog.Versions;
        var cards = Math.Max(1, _changelog.NewCount);

        for (var i = 0; i < Math.Min(cards, versions.Count); i++)
        {
            var version = versions[i];
            var isNew = i < _changelog.NewCount;
            _card.Draw($"changelog-{version.Name}", width =>
            {
                DrawVersionHeader(version, isNew, width);
                DrawFeatures(version, width);
            });
        }

        if (versions.Count <= cards) return;

        _theme.MutedLabel("Earlier versions");

        for (var i = cards; i < versions.Count; i++)
        {
            var version = versions[i];
            var open = DrawFold(version.Name, version.Name, version.Date, ImGui.GetContentRegionAvail().X,
                (CountLabel(version), _theme.MutedText));
            if (!open) continue;

            using var indent = ImRaii.PushIndent(_theme.PadX(1.4f), false);
            DrawFeatures(version, ImGui.GetContentRegionAvail().X);
            _theme.SpacerY(0.5f);
        }
    }

    private void DrawVersionHeader(ChangelogVersion version, bool isNew, float width)
    {
        var draw = ImGui.GetWindowDrawList();
        var origin = ImGui.GetCursorScreenPos();

        _theme.ApplyFontScale(UiTheme.ChangelogTitleScale);
        var nameSize = ImGui.CalcTextSize(version.Name);
        ImGui.TextUnformatted(version.Name);
        _theme.ApplyFontScale();

        var lineHeight = ImGui.GetTextLineHeight();
        var y = origin.Y + (nameSize.Y - lineHeight) * 0.5f;
        var x = origin.X + nameSize.X + _theme.Gap();
        var muted = ImGui.GetColorU32(_theme.MutedText);

        draw.AddText(new Vector2(x, y), muted, version.Date);
        x += ImGui.CalcTextSize(version.Date).X + _theme.Gap();

        if (isNew)
        {
            var tag = new Vector2(_theme.Scaled(UiTheme.TagWidth) * 0.65f, _theme.Scaled(UiTheme.TagHeight));
            _theme.Tag(new Vector2(x, origin.Y + (nameSize.Y - tag.Y) * 0.5f), tag, "New", _theme.Accent);
        }

        var count = CountLabel(version);
        draw.AddText(new Vector2(origin.X + width - ImGui.CalcTextSize(count).X, y), muted, count);
        _theme.SpacerY(0.3f);
    }

    private void DrawFeatures(ChangelogVersion version, float width)
    {
        for (var i = 0; i < version.Features.Count; i++)
        {
            var feature = version.Features[i];
            var counts = feature.Entries
                .GroupBy(entry => entry.Kind)
                .OrderBy(group => group.Key)
                .Select(group => ($"{group.Count()} {group.Key.ToString().ToLowerInvariant()}", ColorOf(group.Key)))
                .ToArray();

            if (!DrawFold($"{version.Name}/{i}", feature.Name, string.Empty, width, counts)) continue;

            using var indent = ImRaii.PushIndent(_theme.PadX(), false);
            for (var entry = 0; entry < feature.Entries.Count; entry++)
                DrawEntry(feature.Entries[entry], width - _theme.PadX(2f), entry < feature.Entries.Count - 1);
        }
    }

    private bool DrawFold(string key, string label, string note, float width, params (string Text, Vector4 Color)[] trailing)
    {
        var open = _unfolded.Contains(key);
        if (!_theme.FoldRow($"##changelog-fold-{key}", label, note, open, width, trailing)) return open;

        if (open) _unfolded.Remove(key);
        else _unfolded.Add(key);
        return !open;
    }

    private void DrawEntry(ChangelogEntry entry, float width, bool divider)
    {
        var origin = ImGui.GetCursorScreenPos();
        var tag = new Vector2(_theme.Scaled(UiTheme.TagWidth), _theme.Scaled(UiTheme.TagHeight));
        _theme.Tag(origin, tag, entry.Kind.ToString(), ColorOf(entry.Kind));

        var textOffset = tag.X + _theme.Gap(1.2f);
        ImGui.SetCursorScreenPos(new Vector2(origin.X + textOffset, origin.Y));

        using (ImRaii.Group())
        {
            _theme.WrappedText(entry.Text, width - textOffset);
            if (entry.Location.Length > 0)
                _theme.WrappedText(entry.Location, width - textOffset, _theme.MutedText);
        }

        if (divider) _theme.RuleH(ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos(), width, _theme.Border);
        _theme.SpacerY(0.4f);
    }

    private void DrawFooter()
    {
        _theme.SpacerY(0.3f);

        var origin = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = _theme.Scaled(UiTheme.ControlHeight);
        var toggle = _theme.ToggleSize();
        var show = _config.Changelog.ShowAfterUpdate;

        if (_theme.ToggleSwitch("##changelog-auto", new Vector2(origin.X, origin.Y + (height - toggle.Y) * 0.5f), ref show))
            _changelog.SetShowAfterUpdate(show);

        ImGui.GetWindowDrawList().AddText(
            new Vector2(origin.X + toggle.X + _theme.Gap(), origin.Y + (height - ImGui.GetTextLineHeight()) * 0.5f),
            ImGui.GetColorU32(_theme.Text),
            "Show after updates");

        var button = new Vector2(_theme.Scaled(UiTheme.ChangelogCloseWidth), height);
        ImGui.SetCursorScreenPos(new Vector2(origin.X + width - button.X, origin.Y));
        if (_theme.SecondaryButton("Close", button))
            IsOpen = false;
    }

    private static string CountLabel(ChangelogVersion version)
    {
        var count = version.Features.Sum(feature => feature.Entries.Count);
        return count == 1 ? "1 change" : $"{count} changes";
    }

    private static Vector4 ColorOf(ChangelogKind kind) => kind switch
    {
        ChangelogKind.Added => UiTheme.TileGreen,
        ChangelogKind.Fixed => UiTheme.TileAmber,
        ChangelogKind.Removed => UiTheme.TileRed,
        _ => UiTheme.TileBlue,
    };
}
