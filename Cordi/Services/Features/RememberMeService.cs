using System;
using System.Collections.Generic;
using System.Linq;
using Cordi.Domain;

namespace Cordi.Services.Features;

public class RememberMeService : IDisposable
{
    private const string LogSource = "RememberMe";

    private readonly CharacterStore _characters;
    private readonly CordiLogService Log;

    public RememberMeService(CharacterStore characters, CordiLogService log)
    {
        _characters = characters;
        Log = log;
    }

    public int Count => _characters.Records.Count(r => r.IsRemembered);

    public CharacterRecord? FindPlayer(string name, string world) =>
        _characters.TryGet(name, world, out var record) && record.IsRemembered ? record : null;

    public void AddOrUpdatePlayer(string name, string world, string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return;

        var record = _characters.For(name.Trim(), world.Trim());
        var isNew = !record.IsRemembered;

        _characters.Change(record, r =>
        {
            r.RememberedAt = CharacterStore.Now;
            if (!string.IsNullOrWhiteSpace(notes)) r.Notes = notes;
        });

        if (isNew) Log.Info(LogSource, $"Remembered new player: {name}@{world}");
    }

    public void UpdateNotes(string name, string world, string notes)
    {
        if (FindPlayer(name, world) is not { } record) return;

        _characters.Change(record, r => r.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes);
    }

    public void RemovePlayer(string name, string world)
    {
        if (FindPlayer(name, world) is not { } record) return;

        _characters.Change(record, r =>
        {
            r.RememberedAt = 0;
            r.Notes = null;
        });

        Log.Info(LogSource, $"Removed player: {name}@{world}");
    }

    public List<CharacterRecord> SearchPlayers(string searchText)
    {
        var remembered = _characters.Records.Where(r => r.IsRemembered);

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            var search = searchText.Trim();
            remembered = remembered.Where(p =>
                p.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || p.World.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (p.Notes?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        return remembered.OrderByDescending(p => p.RememberedAt).ToList();
    }

    public static string LastSeenText(CharacterRecord record)
    {
        var timeSpan = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(record.RememberedAt);

        if (timeSpan.TotalMinutes < 1)
            return "Just now";
        if (timeSpan.TotalHours < 1)
            return $"{(int)timeSpan.TotalMinutes} minute{((int)timeSpan.TotalMinutes != 1 ? "s" : "")} ago";
        if (timeSpan.TotalDays < 1)
            return $"{(int)timeSpan.TotalHours} hour{((int)timeSpan.TotalHours != 1 ? "s" : "")} ago";
        if (timeSpan.TotalDays < 7)
            return $"{(int)timeSpan.TotalDays} day{((int)timeSpan.TotalDays != 1 ? "s" : "")} ago";
        if (timeSpan.TotalDays < 30)
            return $"{(int)(timeSpan.TotalDays / 7)} week{((int)(timeSpan.TotalDays / 7) != 1 ? "s" : "")} ago";
        if (timeSpan.TotalDays < 365)
            return $"{(int)(timeSpan.TotalDays / 30)} month{((int)(timeSpan.TotalDays / 30) != 1 ? "s" : "")} ago";

        return $"{(int)(timeSpan.TotalDays / 365)} year{((int)(timeSpan.TotalDays / 365) != 1 ? "s" : "")} ago";
    }

    public void Dispose()
    {
    }
}
