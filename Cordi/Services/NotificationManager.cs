using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Core;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Utility;

namespace Cordi.Services;

public enum CordiNotificationType
{
    Info,
    Success,
    Warning,
    Error
}

public sealed class CordiNotification
{
    public int Id { get; init; }
    public int PileId { get; init; }
    public PopupKind Kind { get; init; }
    public string Group { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public CordiNotificationType Type { get; set; }
    public DateTime TimeAdded { get; set; }
    public int Count { get; set; } = 1;
    public float HeldSeconds { get; set; }
    public DateTime ClosedAt { get; set; }
    public Action? OnClick { get; set; }

    public float Elapsed(DateTime now) => (float)(now - TimeAdded).TotalSeconds - HeldSeconds;
}

public class NotificationManager
{
    private const float FadeInSeconds = 0.28f;
    private const float FadeOutSeconds = 0.5f;
    private const float ExitSeconds = 0.2f;
    private const float SettleSpeed = 16f;
    private const float SlideDistance = 14f;
    private const float RestTolerance = 2f;
    private const float PeekInset = 0.025f;
    private const int MaxPileSize = 99;
    private const int FannedCards = 5;
    private const int PeekingCards = 2;

    private readonly Configuration.Configuration _config;
    private readonly List<CordiNotification> _active = new();
    private readonly List<CordiNotification> _closing = new();
    private readonly Dictionary<int, Vector2> _positions = new();
    private PopupCard? _card;
    private int _nextId;
    private int _openPile;

    public NotificationManager(Configuration.Configuration config)
    {
        _config = config;
    }

    private NotificationConfig Settings => _config.Notifications;

    public IReadOnlyList<CordiNotification> Active
    {
        get
        {
            lock (_active) return _active.ToArray();
        }
    }

    public IReadOnlyList<IReadOnlyList<CordiNotification>> Piles => Active
        .GroupBy(n => n.PileId)
        .OrderBy(pile => pile.Key)
        .Select(pile => pile.Reverse().ToArray())
        .ToArray();

    public IReadOnlyList<CordiNotification> Closing
    {
        get
        {
            lock (_active) return _closing.ToArray();
        }
    }

    public bool Add(PopupKind kind, string title, string message,
        CordiNotificationType type = CordiNotificationType.Info, Action? onClick = null, string? group = null)
    {
        if (kind != PopupKind.Test && !ShouldShow(kind)) return false;

        lock (_active)
        {
            var existing = Settings.Format == PopupFormat.Merge
                ? _active.Find(n => n.Kind == kind && n.Title == title)
                : null;
            if (existing != null)
            {
                existing.Message = message;
                existing.Type = type;
                existing.OnClick = onClick;
                existing.Count++;
                existing.TimeAdded = DateTime.UtcNow;
                existing.HeldSeconds = 0f;
                return true;
            }

            var id = ++_nextId;
            var pileId = JoinPile(group ?? title) ?? id;
            _active.Add(new CordiNotification
            {
                Id = id,
                PileId = pileId,
                Kind = kind,
                Group = group ?? title,
                Title = title,
                Message = message,
                Type = type,
                TimeAdded = DateTime.UtcNow,
                OnClick = onClick,
            });

            DropQuietestPiles();
        }

        return true;
    }

    private int? JoinPile(string group)
    {
        if (Settings.Format != PopupFormat.Stack) return null;

        var mate = _active.FindLast(n => Settings.Grouping == PopupGrouping.Everything || n.Group == group);
        if (mate == null) return null;

        var pile = _active.FindAll(n => n.PileId == mate.PileId);
        if (pile.Count >= MaxPileSize) _active.Remove(pile[0]);

        var now = DateTime.UtcNow;
        foreach (var popup in pile)
            popup.HeldSeconds = (float)(now - popup.TimeAdded).TotalSeconds;

        return mate.PileId;
    }

    private void DropQuietestPiles()
    {
        var excess = _active.Select(n => n.PileId).Distinct().Count() - Math.Max(1, Settings.MaxShown);
        if (excess <= 0) return;

        var quietest = _active.GroupBy(n => n.PileId)
            .OrderBy(pile => pile.Max(n => n.TimeAdded))
            .Take(excess)
            .Select(pile => pile.Key)
            .ToHashSet();
        _active.RemoveAll(n => quietest.Contains(n.PileId));
    }

    public void AnnounceVersion(string current, Action open)
    {
        var previous = Settings.LastSeenVersion;
        if (previous == current) return;

        Settings.LastSeenVersion = current;
        _config.RequestSave();

        if (previous.Length > 0)
            Add(PopupKind.Updated, "Cordi updated", $"Now on {current}", CordiNotificationType.Success, open);
    }

    private static readonly (string Title, string Message, CordiNotificationType Type)[] Samples =
    {
        ("General", "Aria Moon: anyone up for maps tonight?", CordiNotificationType.Info),
        ("General", "Kael Storm: I'm in, give me 10 minutes", CordiNotificationType.Info),
        ("General", "Lumi Frost: same, bringing two alts", CordiNotificationType.Info),
        ("Discord bot", "Connected", CordiNotificationType.Success),
        ("Discord", "Messages failed to send to Discord", CordiNotificationType.Warning),
        ("Discord reply not sent", "Failed to forward message to Party: not logged in", CordiNotificationType.Error),
    };

    public void SendTest()
    {
        foreach (var (title, message, type) in Samples)
            Add(PopupKind.Test, title, message, type);
    }

    public void Prune(DateTime now)
    {
        var duration = Settings.DurationSeconds;
        lock (_active)
        {
            _active.RemoveAll(n => n.Elapsed(now) > duration);
            _closing.RemoveAll(n => (now - n.ClosedAt).TotalSeconds > ExitSeconds);
        }
    }

    public void Hold(CordiNotification popup, float seconds)
    {
        lock (_active)
        {
            foreach (var mate in _active.Where(n => n.PileId == popup.PileId))
                mate.HeldSeconds += seconds;
        }
    }

    public void Dismiss(CordiNotification popup) => Close(n => n == popup);

    public void Click(CordiNotification popup)
    {
        if (Close(n => n.PileId == popup.PileId)) popup.OnClick?.Invoke();
    }

    private bool Close(Predicate<CordiNotification> match)
    {
        lock (_active)
        {
            var closed = _active.FindAll(match);
            var now = DateTime.UtcNow;
            foreach (var popup in closed)
            {
                popup.ClosedAt = now;
                _active.Remove(popup);
                _closing.Add(popup);
            }

            return closed.Count > 0;
        }
    }

    public static (float[] Offsets, float Extent) PileLayout(IReadOnlyList<float> heights, bool open, float gap, float peek)
    {
        var offsets = new float[heights.Count];
        for (var i = 1; i < offsets.Length; i++)
            offsets[i] = open ? offsets[i - 1] + heights[i - 1] + gap : Math.Min(i, PeekingCards) * peek;

        return (offsets, offsets[^1] + (open ? heights[^1] : heights[0]));
    }

    public static Vector2 Anchor(PopupCorner corner, Vector2 workPos, Vector2 workSize, Vector2 offset, Vector2 cardSize)
    {
        var x = corner switch
        {
            PopupCorner.TopLeft or PopupCorner.BottomLeft => workPos.X + offset.X,
            PopupCorner.TopCenter or PopupCorner.BottomCenter => workPos.X + workSize.X * 0.5f + offset.X,
            _ => workPos.X + workSize.X - offset.X,
        };
        var y = IsTop(corner) ? workPos.Y + offset.Y : workPos.Y + workSize.Y - offset.Y;

        var pivot = Pivot(corner);
        var min = workPos + pivot * cardSize;
        var max = Vector2.Max(min, workPos + workSize - (Vector2.One - pivot) * cardSize);
        return Vector2.Clamp(new Vector2(x, y), min, max);
    }

    public static Vector2 Pivot(PopupCorner corner) => new(
        corner switch
        {
            PopupCorner.TopLeft or PopupCorner.BottomLeft => 0f,
            PopupCorner.TopCenter or PopupCorner.BottomCenter => 0.5f,
            _ => 1f,
        },
        IsTop(corner) ? 0f : 1f);

    private static bool IsTop(PopupCorner corner) =>
        corner is PopupCorner.TopLeft or PopupCorner.TopCenter or PopupCorner.TopRight;

    private bool ShouldShow(PopupKind kind)
    {
        var settings = Settings;
        if (!settings.Enabled || !settings.IsOn(kind)) return false;
        if (settings.QuietInCombat && Service.Condition[ConditionFlag.InCombat]) return false;
        if (settings.QuietInDuty && Service.Condition[ConditionFlag.BoundByDuty]) return false;
        if (settings.QuietInCutscene && CordiPlugin.CinematicActive) return false;
        return true;
    }

    public void Draw()
    {
        var now = DateTime.UtcNow;
        Prune(now);

        var piles = Piles;
        var closing = Closing;
        if (piles.Count == 0 && closing.Count == 0)
        {
            _positions.Clear();
            _openPile = 0;
            return;
        }

        _card ??= new PopupCard(new UiTheme());

        var settings = Settings;
        var scale = ImGuiHelpers.GlobalScale;
        var dt = Math.Clamp(ImGui.GetIO().DeltaTime, 0f, 0.1f);
        var settle = 1f - MathF.Exp(-dt * SettleSpeed);
        var viewport = ImGui.GetMainViewport();
        var width = settings.Width * scale;
        var gap = UiTheme.PopupStackGap * scale;
        var peek = UiTheme.PopupPeek * scale;
        var top = IsTop(settings.Corner);
        var pivot = Pivot(settings.Corner);
        var slide = new Vector2(SlideDistance * scale * (pivot.X * 2f - 1f), 0f);

        var layouts = piles.Reverse().Select(pile =>
        {
            var cards = pile.Take(FannedCards).ToArray();
            var heights = cards.Select(p => _card.Measure(p, width)).ToArray();
            var open = pile[0].PileId == _openPile;
            var (offsets, extent) = PileLayout(heights, open, gap, peek);
            return (Cards: cards, Heights: heights, Open: open, Offsets: offsets, Extent: extent, Count: pile.Sum(p => p.Count));
        }).ToArray();

        var stackSize = new Vector2(width, layouts.Sum(l => l.Extent) + gap * Math.Max(0, layouts.Length - 1));
        var topLeft = Anchor(settings.Corner, viewport.WorkPos, viewport.WorkSize,
            new Vector2(settings.OffsetX, settings.OffsetY) * scale, stackSize) - pivot * stackSize;

        CordiNotification? clicked = null;
        CordiNotification? closed = null;
        CordiNotification? hovered = null;
        var pileOffset = 0f;

        for (var pileIndex = 0; pileIndex < layouts.Length; pileIndex++)
        {
            var layout = layouts[pileIndex];
            var slots = new List<PopupCardSlot>();

            for (var i = 0; i < layout.Cards.Length; i++)
            {
                var popup = layout.Cards[i];
                var restHeight = layout.Open ? layout.Heights[i] : layout.Heights[0];
                var offset = pileOffset + layout.Offsets[i];
                var target = new Vector2(topLeft.X, top ? topLeft.Y + offset : topLeft.Y + stackSize.Y - offset - restHeight);
                var current = _positions.TryGetValue(popup.Id, out var previous)
                    ? Vector2.Lerp(previous, target, settle)
                    : target;
                _positions[popup.Id] = current;

                var front = i == 0;
                var settled = Vector2.Distance(current, target) <= RestTolerance * scale;
                var tucked = !front && !layout.Open && settled;
                if (tucked && i > PeekingCards) continue;

                var entering = 1f - EaseOutCubic(Math.Clamp((float)(now - popup.TimeAdded).TotalSeconds / FadeInSeconds, 0f, 1f));
                var inset = tucked ? new Vector2(width * PeekInset * i, 0f) : Vector2.Zero;
                slots.Add(new PopupCardSlot(
                    popup,
                    current + slide * entering + inset,
                    new Vector2(width - inset.X * 2f, tucked ? restHeight : layout.Heights[i]),
                    Fade(popup, now, settings.DurationSeconds),
                    Progress(popup, now, settings.DurationSeconds),
                    front ? layout.Count : popup.Count,
                    !tucked,
                    front || (layout.Open && settled)));
            }

            pileOffset += layout.Extent + gap;
            slots.Reverse();

            var result = _card.DrawPile($"##cordi-popup-{pileIndex}", slots, true);
            if (result.Hovered) hovered = layout.Cards[0];
            closed = result.Closed ?? closed;
            clicked = result.Clicked ?? clicked;
        }

        for (var i = 0; i < closing.Count; i++)
        {
            var popup = closing[i];
            if (!_positions.TryGetValue(popup.Id, out var last)) continue;

            var t = EaseInCubic(Math.Clamp((float)(now - popup.ClosedAt).TotalSeconds / ExitSeconds, 0f, 1f));
            var slot = new PopupCardSlot(popup, last + slide * t, new Vector2(width, _card.Measure(popup, width)),
                1f - t, Progress(popup, popup.ClosedAt, settings.DurationSeconds), popup.Count, true, false);
            _card.DrawPile($"##cordi-popup-closing-{i}", [slot], false);
        }

        var live = layouts.SelectMany(l => l.Cards).Concat(closing).Select(p => p.Id).ToHashSet();
        foreach (var stale in _positions.Keys.Where(id => !live.Contains(id)).ToList())
            _positions.Remove(stale);

        _openPile = hovered?.PileId ?? 0;
        if (hovered != null) Hold(hovered, dt);
        if (closed != null) Dismiss(closed);
        else if (clicked != null) Click(clicked);
    }

    private static float EaseOutCubic(float t)
    {
        var inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    private static float EaseInCubic(float t) => t * t * t;

    public static float Fade(CordiNotification popup, DateTime now, float duration)
    {
        var fadeIn = (float)(now - popup.TimeAdded).TotalSeconds / FadeInSeconds;
        var fadeOut = (duration - popup.Elapsed(now)) / FadeOutSeconds;
        return Math.Clamp(Math.Min(fadeIn, fadeOut), 0f, 1f);
    }

    public static float Progress(CordiNotification popup, DateTime now, float duration) =>
        duration <= 0f ? 0f : Math.Clamp(1f - popup.Elapsed(now) / duration, 0f, 1f);
}
