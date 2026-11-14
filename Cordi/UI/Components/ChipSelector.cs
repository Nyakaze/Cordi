using System;
using System.Collections.Generic;
using System.Numerics;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Components;

public sealed class ChipSelectorGroup
{
    private string[]? keys;

    public required string Label { get; init; }
    public required IReadOnlyList<DropdownItem> Items { get; init; }

    public IReadOnlyList<string> Keys
    {
        get
        {
            if (keys != null)
                return keys;

            keys = new string[Items.Count];
            for (int i = 0; i < Items.Count; i++)
                keys[i] = Items[i].Key;

            return keys;
        }
    }
}

public readonly record struct ChipHint(string Short, string Full);

public sealed class ChipSelector
{
    private const float ChipHeight = 30f;
    private const float TokenHeight = 24f;
    private const float GroupRowHeight = 30f;
    private const float MarkSize = 12f;
    private const float ChipFontScale = 0.9f;
    private const float SmallFontScale = 0.82f;
    private const int SearchMaxLength = 64;
    private const int TokenCollapseThreshold = 3;

    private enum MarkState
    {
        Off,
        Partial,
        On,
    }

    private readonly UiTheme theme;
    private readonly Dictionary<string, string> searches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> openState = new(StringComparer.Ordinal);
    private readonly List<DropdownItem> visible = new();
    private string? refocusId;

    public ChipSelector(UiTheme theme)
    {
        this.theme = theme;
    }

    public void Draw(
        string id,
        float width,
        IReadOnlyList<ChipSelectorGroup> groups,
        Func<string, bool> isSelected,
        Action<string> onToggle,
        Action<IReadOnlyList<string>, bool>? onSetMany = null,
        Func<string, ChipHint?>? hintFor = null,
        string noun = "chat type")
    {
        var origin = ImGui.GetCursorScreenPos();
        float controlHeight = theme.Scaled(UiTheme.ControlHeight);

        if (!searches.TryGetValue(id, out var search))
            search = string.Empty;

        if (refocusId == id)
        {
            ImGui.SetKeyboardFocusHere();
            refocusId = null;
        }

        bool submitted = theme.TextInput(
            $"##chip-search-{id}",
            origin,
            width,
            ref search,
            SearchMaxLength,
            $"Add or search {noun}s",
            ImGuiInputTextFlags.EnterReturnsTrue);

        searches[id] = search;
        bool searching = !string.IsNullOrWhiteSpace(search);

        if (submitted && searching && FirstUnselectedMatch(groups, search, isSelected) is { } match)
        {
            onToggle(match);
            searches[id] = string.Empty;
            search = string.Empty;
            searching = false;
            refocusId = id;
        }

        float y = DrawTokens(id, groups, new Vector2(origin.X, origin.Y + controlHeight + theme.Gap(0.7f)), width, isSelected, onToggle, onSetMany);
        y += theme.Gap(0.6f);

        bool any = false;

        foreach (var group in groups)
        {
            Filter(group.Items, search);
            if (visible.Count == 0)
                continue;

            any = true;
            string key = $"{id}::{group.Label}";
            int selected = 0;
            foreach (var item in group.Items)
            {
                if (isSelected(item.Key))
                    selected++;
            }

            var state = selected == 0 ? MarkState.Off : selected == group.Items.Count ? MarkState.On : MarkState.Partial;
            bool open = searching || (openState.TryGetValue(key, out var stored) ? stored : state == MarkState.Partial);

            y = DrawGroupRow(key, group, new Vector2(origin.X, y), width, selected, state, open, isSelected, onToggle, onSetMany, searching);

            if (open)
                y = DrawChips(key, visible, new Vector2(origin.X + theme.Scaled(GroupRowHeight), y), width - theme.Scaled(GroupRowHeight), isSelected, onToggle, hintFor);
        }

        if (!any)
        {
            theme.ApplyFontScale(SmallFontScale);
            using (ImRaii.PushColor(ImGuiCol.Text, theme.FaintText))
            {
                ImGui.SetCursorScreenPos(new Vector2(origin.X, y));
                ImGui.TextUnformatted($"No {noun} matches \"{search}\".");
            }
            y += ImGui.GetTextLineHeight();
            theme.ApplyFontScale();
        }

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(width, MathF.Max(0f, y - origin.Y)));
    }

    private string? FirstUnselectedMatch(IReadOnlyList<ChipSelectorGroup> groups, string search, Func<string, bool> isSelected)
    {
        foreach (var group in groups)
        {
            Filter(group.Items, search);
            foreach (var item in visible)
            {
                if (!isSelected(item.Key))
                    return item.Key;
            }
        }

        return null;
    }

    private float DrawTokens(
        string id,
        IReadOnlyList<ChipSelectorGroup> groups,
        Vector2 pos,
        float width,
        Func<string, bool> isSelected,
        Action<string> onToggle,
        Action<IReadOnlyList<string>, bool>? onSetMany)
    {
        float height = theme.Scaled(TokenHeight);
        float gap = theme.Gap(0.5f);
        float x = pos.X;
        float y = pos.Y;
        bool any = false;
        Action? pending = null;

        void Place(string tokenId, string label, string openKey, Action onRemove)
        {
            float tokenWidth = TokenWidth(label);
            if (x > pos.X && x + tokenWidth > pos.X + width)
            {
                x = pos.X;
                y += height + gap;
            }

            var hit = DrawToken(tokenId, new Vector2(x, y), tokenWidth, height, label);
            if (hit == TokenHit.Remove)
                pending = onRemove;
            else if (hit == TokenHit.Open)
                openState[openKey] = true;

            x += tokenWidth + gap;
            any = true;
        }

        foreach (var group in groups)
        {
            int selected = 0;
            foreach (var item in group.Items)
            {
                if (isSelected(item.Key))
                    selected++;
            }

            if (selected == 0)
                continue;

            string openKey = $"{id}::{group.Label}";

            if (selected == group.Items.Count && group.Items.Count > 1)
            {
                Place($"{id}-all-{group.Label}", $"All {group.Label}", openKey, () => SetMany(group.Keys, false, isSelected, onToggle, onSetMany));
                continue;
            }

            if (selected > TokenCollapseThreshold)
            {
                Place($"{id}-some-{group.Label}", $"{group.Label} · {selected} of {group.Items.Count}", openKey, () => SetMany(group.Keys, false, isSelected, onToggle, onSetMany));
                continue;
            }

            foreach (var item in group.Items)
            {
                if (!isSelected(item.Key))
                    continue;

                var key = item.Key;
                Place($"{id}-{key}", item.Label, openKey, () => onToggle(key));
            }
        }

        if (!any)
        {
            theme.ApplyFontScale(SmallFontScale);
            using (ImRaii.PushColor(ImGuiCol.Text, theme.FaintText))
            {
                ImGui.SetCursorScreenPos(new Vector2(pos.X, y + (height - ImGui.GetTextLineHeight()) * 0.5f));
                ImGui.TextUnformatted("Nothing selected yet.");
            }
            theme.ApplyFontScale();
            return y + height;
        }

        float clearWidth = MiniWidth("Clear all");
        if (x > pos.X && x + clearWidth > pos.X + width)
        {
            x = pos.X;
            y += height + gap;
        }

        if (MiniButton($"chip-clear-{id}", new Vector2(x, y), clearWidth, height, "Clear all"))
        {
            foreach (var group in groups)
                SetMany(group.Keys, false, isSelected, onToggle, onSetMany);
        }

        pending?.Invoke();
        return y + height;
    }

    private enum TokenHit
    {
        None,
        Open,
        Remove,
    }

    private TokenHit DrawToken(string id, Vector2 pos, float width, float height, string label)
    {
        var draw = ImGui.GetWindowDrawList();
        float removeWidth = height;
        var max = pos + new Vector2(width, height);
        var removeMin = new Vector2(max.X - removeWidth, pos.Y);

        ImGui.SetCursorScreenPos(pos);
        bool opened = ImGui.InvisibleButton($"##token-{id}", new Vector2(width - removeWidth, height));
        bool bodyHovered = ImGui.IsItemHovered();

        ImGui.SetCursorScreenPos(removeMin);
        bool removed = ImGui.InvisibleButton($"##token-x-{id}", new Vector2(removeWidth, height));
        bool removeHovered = ImGui.IsItemHovered();

        if (bodyHovered || removeHovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        if (removeHovered)
            theme.Tooltip($"Remove {label}");
        else if (bodyHovered)
            theme.Tooltip("Show in its category");

        var accent = theme.Accent;
        bool hovered = bodyHovered || removeHovered;
        draw.AddRectFilled(pos, max, ImGui.GetColorU32(new Vector4(accent.X, accent.Y, accent.Z, hovered ? 0.30f : 0.20f)), theme.Radius(0.6f));
        draw.AddRect(pos, max, ImGui.GetColorU32(theme.AccentBorder), theme.Radius(0.6f));

        if (removeHovered)
            draw.AddRectFilled(removeMin, max, ImGui.GetColorU32(new Vector4(accent.X, accent.Y, accent.Z, 0.35f)), theme.Radius(0.6f), ImDrawFlags.RoundCornersRight);

        theme.ApplyFontScale(ChipFontScale);
        var size = ImGui.CalcTextSize(label);
        draw.AddText(new Vector2(pos.X + theme.PadX(0.6f), pos.Y + (height - size.Y) * 0.5f), ImGui.GetColorU32(theme.Text), label);
        theme.ApplyFontScale();

        float cross = height * 0.28f;
        var center = removeMin + new Vector2(removeWidth, height) * 0.5f;
        uint crossColor = ImGui.GetColorU32(removeHovered ? theme.Text : theme.MutedText);
        float thickness = MathF.Max(1f, theme.Scaled(1.4f));
        draw.AddLine(center + new Vector2(-cross, -cross), center + new Vector2(cross, cross), crossColor, thickness);
        draw.AddLine(center + new Vector2(-cross, cross), center + new Vector2(cross, -cross), crossColor, thickness);

        return removed ? TokenHit.Remove : opened ? TokenHit.Open : TokenHit.None;
    }

    private float TokenWidth(string label)
    {
        theme.ApplyFontScale(ChipFontScale);
        float text = ImGui.CalcTextSize(label).X;
        theme.ApplyFontScale();

        return theme.PadX(0.6f) + text + theme.Gap(0.4f) + theme.Scaled(TokenHeight);
    }

    private float DrawGroupRow(
        string key,
        ChipSelectorGroup group,
        Vector2 pos,
        float width,
        int selected,
        MarkState state,
        bool open,
        Func<string, bool> isSelected,
        Action<string> onToggle,
        Action<IReadOnlyList<string>, bool>? onSetMany,
        bool searching)
    {
        var draw = ImGui.GetWindowDrawList();
        float height = theme.Scaled(GroupRowHeight);
        float markColumn = height;

        ImGui.SetCursorScreenPos(new Vector2(pos.X + markColumn, pos.Y));
        bool toggled = ImGui.InvisibleButton($"##chip-group-{key}", new Vector2(MathF.Max(1f, width - markColumn), height));
        bool rowHovered = ImGui.IsItemHovered();

        ImGui.SetCursorScreenPos(pos);
        bool marked = ImGui.InvisibleButton($"##chip-group-mark-{key}", new Vector2(markColumn, height));
        bool markHovered = ImGui.IsItemHovered();

        if (rowHovered || markHovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        if (markHovered)
            theme.Tooltip(state == MarkState.On ? $"Turn off all of {group.Label}" : $"Turn on all of {group.Label}");

        if (rowHovered)
            draw.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(theme.Hover), theme.Radius(0.6f));

        float mark = theme.Scaled(MarkSize) * 1.15f;
        DrawMark(draw, new Vector2(pos.X + (markColumn - mark) * 0.5f, pos.Y + (height - mark) * 0.5f), mark, state, markHovered);

        float x = pos.X + markColumn;
        var labelSize = ImGui.CalcTextSize(group.Label);
        draw.AddText(new Vector2(x, pos.Y + (height - labelSize.Y) * 0.5f), ImGui.GetColorU32(theme.Text), group.Label);
        x += labelSize.X + theme.Gap(0.8f);

        theme.ApplyFontScale(SmallFontScale);
        var count = $"{selected} of {group.Items.Count}";
        var countSize = ImGui.CalcTextSize(count);
        draw.AddText(new Vector2(x, pos.Y + (height - countSize.Y) * 0.5f), ImGui.GetColorU32(selected > 0 ? theme.MutedText : theme.FaintText), count);
        theme.ApplyFontScale();

        if (!searching)
        {
            float chevron = height * 0.6f;
            theme.IconGlyph(
                new Vector2(pos.X + width - theme.PadX(0.4f) - chevron, pos.Y + (height - chevron) * 0.5f),
                new Vector2(chevron, chevron),
                open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                rowHovered ? theme.Text : theme.FaintText);
        }

        theme.RuleH(draw, new Vector2(pos.X, pos.Y + height), width);

        if (marked)
            SetMany(group.Keys, state != MarkState.On, isSelected, onToggle, onSetMany);

        if (toggled && !searching)
            openState[key] = !open;

        return pos.Y + height + theme.Gap(0.4f);
    }

    private void DrawMark(ImDrawListPtr draw, Vector2 pos, float size, MarkState state, bool hovered)
    {
        var max = pos + new Vector2(size, size);
        float rounding = theme.Radius(0.35f);

        switch (state)
        {
            case MarkState.On:
                draw.AddRectFilled(pos, max, ImGui.GetColorU32(theme.Accent), rounding);
                uint tick = ImGui.GetColorU32(theme.AccentText);
                float thickness = MathF.Max(1.5f, size * 0.14f);
                var a = pos + new Vector2(size * 0.24f, size * 0.52f);
                var b = pos + new Vector2(size * 0.43f, size * 0.70f);
                var c = pos + new Vector2(size * 0.77f, size * 0.32f);
                draw.AddLine(a, b, tick, thickness);
                draw.AddLine(b, c, tick, thickness);
                break;

            case MarkState.Partial:
                float inset = size * 0.25f;
                float bar = MathF.Max(1f, theme.Scaled(2f));
                draw.AddRect(pos, max, ImGui.GetColorU32(theme.Accent), rounding);
                draw.AddRectFilled(
                    new Vector2(pos.X + inset, pos.Y + (size - bar) * 0.5f),
                    new Vector2(max.X - inset, pos.Y + (size + bar) * 0.5f),
                    ImGui.GetColorU32(theme.Accent));
                break;

            default:
                draw.AddRect(pos, max, ImGui.GetColorU32(hovered ? theme.MutedText : theme.Border), rounding);
                break;
        }
    }

    private static void SetMany(
        IReadOnlyList<string> keys,
        bool value,
        Func<string, bool> isSelected,
        Action<string> onToggle,
        Action<IReadOnlyList<string>, bool>? onSetMany)
    {
        if (onSetMany != null)
        {
            onSetMany(keys, value);
            return;
        }

        foreach (var key in keys)
        {
            if (isSelected(key) != value)
                onToggle(key);
        }
    }

    private void Filter(IReadOnlyList<DropdownItem> items, string search)
    {
        visible.Clear();
        bool all = string.IsNullOrWhiteSpace(search);
        var needle = all ? string.Empty : search.Trim();

        foreach (var item in items)
        {
            if (all
                || item.Label.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || item.Key.Contains(needle, StringComparison.OrdinalIgnoreCase))
                visible.Add(item);
        }
    }

    private float DrawChips(
        string key,
        IReadOnlyList<DropdownItem> items,
        Vector2 pos,
        float width,
        Func<string, bool> isSelected,
        Action<string> onToggle,
        Func<string, ChipHint?>? hintFor)
    {
        float height = theme.Scaled(ChipHeight);
        float gap = theme.Gap(0.5f);
        float columnWidth = 0f;

        foreach (var item in items)
            columnWidth = MathF.Max(columnWidth, ChipWidth(item.Label, hintFor?.Invoke(item.Key)));

        columnWidth = MathF.Min(columnWidth, width);
        int columns = Math.Max(1, (int)MathF.Floor((width + gap) / (columnWidth + gap)));
        float y = pos.Y;
        string? toggle = null;

        for (int index = 0; index < items.Count; index++)
        {
            int column = index % columns;
            if (column == 0 && index > 0)
                y += height + gap;

            var chipPos = new Vector2(pos.X + column * (columnWidth + gap), y);
            var item = items[index];

            if (DrawChip($"{key}-{item.Key}", chipPos, columnWidth, height, item.Label, isSelected(item.Key), hintFor?.Invoke(item.Key)))
                toggle = item.Key;
        }

        if (toggle != null)
            onToggle(toggle);

        return y + height + theme.Gap(1f);
    }

    private bool DrawChip(string id, Vector2 pos, float width, float height, string label, bool selected, ChipHint? hint)
    {
        var draw = ImGui.GetWindowDrawList();

        ImGui.SetCursorScreenPos(pos);
        bool clicked = ImGui.InvisibleButton($"##chip-{id}", new Vector2(width, height));
        bool hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var max = pos + new Vector2(width, height);
        var fill = selected
            ? new Vector4(theme.Accent.X, theme.Accent.Y, theme.Accent.Z, hovered ? 0.34f : 0.22f)
            : hovered ? theme.RowHover : theme.RowBg;

        draw.AddRectFilled(pos, max, ImGui.GetColorU32(fill), theme.Radius(0.8f));
        draw.AddRect(pos, max, ImGui.GetColorU32(selected ? theme.Accent : theme.Border), theme.Radius(0.8f));

        float mark = theme.Scaled(MarkSize);
        var markPos = new Vector2(pos.X + theme.PadX(0.6f), pos.Y + (height - mark) * 0.5f);
        DrawMark(draw, markPos, mark, selected ? MarkState.On : MarkState.Off, hovered);

        float textX = markPos.X + mark + theme.Gap(0.5f);
        float right = max.X - theme.PadX(0.6f);

        theme.ApplyFontScale(SmallFontScale);
        if (hint is { } shown)
        {
            var hintText = shown.Short;
            var hintSize = ImGui.CalcTextSize(hintText);
            right -= hintSize.X;
            draw.AddText(new Vector2(right, pos.Y + (height - hintSize.Y) * 0.5f), ImGui.GetColorU32(theme.FaintText), hintText);
            right -= theme.Gap(0.5f);
        }
        theme.ApplyFontScale();

        theme.ApplyFontScale(ChipFontScale);
        var text = theme.Fit(label, MathF.Max(theme.Scaled(16f), right - textX));
        using (ImRaii.PushColor(ImGuiCol.Text, selected ? theme.Text : theme.MutedText))
        {
            ImGui.SetCursorScreenPos(new Vector2(textX, pos.Y + (height - ImGui.GetTextLineHeight()) * 0.5f));
            ImGui.TextUnformatted(text);
        }
        theme.ApplyFontScale();

        if (hovered)
        {
            if (hint is { } full)
                theme.Tooltip(string.Equals(text, label, StringComparison.Ordinal) ? full.Full : $"{label}\n{full.Full}");
            else if (!string.Equals(text, label, StringComparison.Ordinal))
                theme.Tooltip(label);
        }

        return clicked;
    }

    private float ChipWidth(string label, ChipHint? hint)
    {
        theme.ApplyFontScale(ChipFontScale);
        float text = ImGui.CalcTextSize(label).X;
        theme.ApplyFontScale();

        float hintWidth = 0f;
        if (hint is { } shown)
        {
            theme.ApplyFontScale(SmallFontScale);
            hintWidth = ImGui.CalcTextSize(shown.Short).X + theme.Gap(0.5f);
            theme.ApplyFontScale();
        }

        return theme.PadX(0.6f) * 2f + theme.Scaled(MarkSize) + theme.Gap(0.5f) + text + hintWidth;
    }

    private float MiniWidth(string label)
    {
        theme.ApplyFontScale(SmallFontScale);
        float text = ImGui.CalcTextSize(label).X;
        theme.ApplyFontScale();

        return text + theme.PadX(0.9f) * 2f;
    }

    private bool MiniButton(string id, Vector2 pos, float width, float height, string label)
    {
        var draw = ImGui.GetWindowDrawList();

        ImGui.SetCursorScreenPos(pos);
        bool clicked = ImGui.InvisibleButton($"##mini-{id}", new Vector2(width, height));
        bool hovered = ImGui.IsItemHovered();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var max = pos + new Vector2(width, height);
        draw.AddRectFilled(pos, max, ImGui.GetColorU32(hovered ? theme.RowHover : theme.RowBg), theme.Radius(0.6f));
        draw.AddRect(pos, max, ImGui.GetColorU32(theme.Border), theme.Radius(0.6f));

        theme.ApplyFontScale(SmallFontScale);
        var size = ImGui.CalcTextSize(label);
        using (ImRaii.PushColor(ImGuiCol.Text, hovered ? theme.Text : theme.MutedText))
        {
            ImGui.SetCursorScreenPos(new Vector2(pos.X + (width - size.X) * 0.5f, pos.Y + (height - size.Y) * 0.5f));
            ImGui.TextUnformatted(label);
        }
        theme.ApplyFontScale();

        return clicked;
    }
}
