using System;
using System.Collections.Generic;
using System.Numerics;
using Cordi.Core;
using Cordi.Services;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Tabs;

public class LogsTab : ConfigTabBase
{
    private const string AllSources = "";
    private const float RowSpacing = 2f;

    private static readonly DropdownItem[] LevelItems =
    {
        new() { Key = nameof(CordiLogLevel.Debug), Label = "Debug" },
        new() { Key = nameof(CordiLogLevel.Info), Label = "Info" },
        new() { Key = nameof(CordiLogLevel.Warning), Label = "Warning" },
        new() { Key = nameof(CordiLogLevel.Error), Label = "Error" },
    };

    private string _searchText = string.Empty;
    private string _selectedSource = AllSources;
    private CordiLogLevel _minLevel = CordiLogLevel.Debug;
    private bool _autoScroll = true;

    private readonly List<LogRow> _rows = new();
    private readonly List<DropdownItem> _sourceItems = new();
    private long _builtVersion = -1;
    private long _builtAt;
    private const long RebuildIntervalMs = 250;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CordiLogEntry, LogRow> _rowCache = new();
    private string _builtSearch = string.Empty;
    private string _builtSource = AllSources;
    private CordiLogLevel _builtLevel = CordiLogLevel.Debug;

    public override string Label => "Logs";

    public LogsTab(CordiPlugin plugin, UiTheme theme) : base(plugin, theme) { }

    public override void Draw()
    {
        var logService = plugin.LogService;
        if (logService == null) return;

        RebuildIfStale(logService);

        theme.SpacerY(0.5f);
        DrawToolbar(logService);
        theme.SpacerY(0.5f);
        ImGui.Separator();
        theme.SpacerY(0.5f);
        DrawLogEntries();
    }

    private void RebuildIfStale(CordiLogService logService)
    {
        var version = logService.Version;
        var filtersSame = _builtSearch == _searchText && _builtSource == _selectedSource && _builtLevel == _minLevel;
        if (filtersSame && (version == _builtVersion || Environment.TickCount64 - _builtAt < RebuildIntervalMs))
            return;

        _builtAt = Environment.TickCount64;

        _builtVersion = version;
        _builtSearch = _searchText;
        _builtSource = _selectedSource;
        _builtLevel = _minLevel;

        var entries = logService.GetEntries();
        var sources = new SortedSet<string>(StringComparer.Ordinal);
        _rows.Clear();

        foreach (var entry in entries)
        {
            sources.Add(entry.Source);

            if (entry.Level < _minLevel) continue;
            if (_selectedSource.Length > 0 && entry.Source != _selectedSource) continue;
            if (_searchText.Length > 0
                && !entry.Message.Contains(_searchText, StringComparison.OrdinalIgnoreCase)
                && !entry.Source.Contains(_searchText, StringComparison.OrdinalIgnoreCase))
                continue;

            _rows.Add(_rowCache.GetValue(entry, static e => new LogRow(
                e.Level,
                e.Timestamp.ToString("HH:mm:ss.fff"),
                $"[{LevelTag(e.Level)}]",
                $"[{e.Source}]",
                e.Message.ReplaceLineEndings(" "))));
        }

        _sourceItems.Clear();
        _sourceItems.Add(new DropdownItem { Key = AllSources, Label = "All sources" });
        foreach (var source in sources)
            _sourceItems.Add(new DropdownItem { Key = source, Label = source });
    }

    private void DrawToolbar(CordiLogService logService)
    {
        var origin = ImGui.GetCursorScreenPos();
        float controlHeight = theme.Scaled(UiTheme.ControlHeight);
        float x = origin.X;

        theme.TextInput("##log-search", new Vector2(x, origin.Y), theme.Scaled(220f), ref _searchText, 256, "Search logs");
        x += theme.Scaled(220f) + theme.Gap();

        ImGui.SetCursorScreenPos(new Vector2(x, origin.Y));
        theme.OptionPicker("log-source", _selectedSource, _sourceItems, key => _selectedSource = key, theme.Scaled(160f));
        x += theme.Scaled(160f) + theme.Gap();

        ImGui.SetCursorScreenPos(new Vector2(x, origin.Y));
        theme.OptionPicker("log-level", _minLevel.ToString(), LevelItems,
            key => _minLevel = Enum.Parse<CordiLogLevel>(key), theme.Scaled(120f));
        x += theme.Scaled(120f) + theme.Gap(1.5f);

        var toggle = theme.ToggleSize();
        theme.ToggleSwitch("##log-autoscroll", new Vector2(x, origin.Y + (controlHeight - toggle.Y) * 0.5f), ref _autoScroll);
        x += toggle.X + theme.Gap(0.6f);

        float textHeight = ImGui.GetTextLineHeight();
        ImGui.SetCursorScreenPos(new Vector2(x, origin.Y + (controlHeight - textHeight) * 0.5f));
        theme.MutedLabel("Auto-scroll");
        x += ImGui.CalcTextSize("Auto-scroll").X + theme.Gap(1.5f);

        ImGui.SetCursorScreenPos(new Vector2(x, origin.Y));
        if (theme.SecondaryButton("Clear", new Vector2(theme.Scaled(70f), controlHeight)))
            logService.Clear();
        theme.HoverHandIfItem();

        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + controlHeight));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawLogEntries()
    {
        using var child = ImRaii.Child("##log-entries", new Vector2(0, 0), true);
        if (!child.Success) return;

        float spacing = RowSpacing * ImGuiHelpers.GlobalScale;
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(theme.Gap(), spacing)))
            ImGuiClip.ClippedDraw(_rows, DrawLogEntry, ImGui.GetTextLineHeight() + spacing);

        if (_autoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - theme.Scaled(20f))
            ImGui.SetScrollHereY(1.0f);
    }

    private void DrawLogEntry(LogRow row)
    {
        var levelColor = LevelColor(row.LevelValue);

        ImGui.TextColored(theme.MutedText, row.Time);
        ImGui.SameLine();
        ImGui.TextColored(levelColor, row.Level);
        ImGui.SameLine();
        ImGui.TextColored(theme.Accent, row.Source);
        ImGui.SameLine();
        ImGui.TextColored(row.LevelValue >= CordiLogLevel.Warning ? levelColor : theme.Text, row.Message);
    }

    private Vector4 LevelColor(CordiLogLevel level) => level switch
    {
        CordiLogLevel.Debug => theme.MutedText,
        CordiLogLevel.Warning => UiTheme.ColorWarningText,
        CordiLogLevel.Error => UiTheme.ColorDangerText,
        _ => theme.Text,
    };

    private static string LevelTag(CordiLogLevel level) => level switch
    {
        CordiLogLevel.Debug => "DBG",
        CordiLogLevel.Info => "INF",
        CordiLogLevel.Warning => "WRN",
        CordiLogLevel.Error => "ERR",
        _ => "???",
    };

    private sealed record LogRow(CordiLogLevel LevelValue, string Time, string Level, string Source, string Message);
}
