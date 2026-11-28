using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetStone;
using NetStone.Model.Parseables.Character;
using NetStone.Search.Character;
using NetStone.Model.Parseables.Search.Character;
using Cordi.Domain;

namespace Cordi.Services.Features;

public class LodestoneService : IDisposable
{
    private const string LogSource = "Lodestone";
    private const int MaxSearchPages = 10;

    private static readonly TimeSpan AvatarRefresh = TimeSpan.FromDays(7);
    private static readonly TimeSpan NotFoundRetry = TimeSpan.FromDays(1);

    private readonly CordiLogService Log;
    private readonly CharacterStore _characters;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly ConcurrentDictionary<string, Lazy<Task<LodestoneCharacter?>>> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    private LodestoneClient? _lodestone;

    public LodestoneService(CordiLogService log, CharacterStore characters)
    {
        Log = log;
        _characters = characters;
    }

    public async Task InitializeAsync()
    {
        if (_lodestone != null) return;

        await _initGate.WaitAsync();

        try
        {
            if (_lodestone != null) return;

            _lodestone = await LodestoneClient.GetClientAsync();

            Log.Info(LogSource, $"NetStone ready with {_characters.Records.Count(r => r.LodestoneId != null)} known character ids");
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "Failed to initialize NetStone", ex);
            PauseLookups();
        }
        finally
        {
            _initGate.Release();
        }
    }

    private static readonly TimeSpan OutagePause = TimeSpan.FromMinutes(5);
    private DateTime _pausedUntil;

    private void PauseLookups() => _pausedUntil = DateTime.UtcNow + OutagePause;

    public const string FallbackAvatarPrefix = "https://ui-avatars.com/api/";

    public static string FallbackAvatar(Player player) =>
        $"{FallbackAvatarPrefix}?name={Uri.EscapeDataString(player.Name)}&background=random";

    public async Task<string> GetAvatarUrlAsync(Player player) =>
        await EnsureAvatarAsync(player) ?? FallbackAvatar(player);

    public async Task<string?> EnsureAvatarAsync(Player player)
    {
        var record = player.Record;
        if (record.CustomAvatarUrl != null) return record.CustomAvatarUrl;
        if (record.AvatarUrl != null && !IsStale(record, AvatarRefresh)) return record.AvatarUrl;

        await FetchAsync(player);

        return player.AvatarUrl;
    }

    public async Task<string?> ResolveLodestoneIdAsync(Player player)
    {
        if (player.LodestoneId != null) return player.LodestoneId;
        if (string.IsNullOrWhiteSpace(player.Name) || string.IsNullOrWhiteSpace(player.World)) return null;

        await FetchAsync(player);

        return player.LodestoneId;
    }

    public async Task<int> GetAverageItemLevelAsync(Player player)
    {
        var character = await FetchAsync(player);
        if (character?.Gear == null) return 0;

        try
        {
            var gear = character.Gear;
            var gearEntries = new[]
            {
                gear.Mainhand, gear.Offhand, gear.Head, gear.Body, gear.Hands,
                gear.Legs, gear.Feet, gear.Earrings, gear.Necklace, gear.Bracelets,
                gear.Ring1, gear.Ring2
            };

            var validItems = gearEntries.Where(x => x != null && x.Exists && x.ItemLevel > 0).ToList();
            if (validItems.Count == 0) return 0;

            return validItems.Sum(x => x!.ItemLevel) / validItems.Count;
        }
        catch (Exception ex)
        {
            Log.Log(LogSource, CordiLogLevel.Warning, $"Failed to calculate the gear level for {player.FullName}", ex);
            return 0;
        }
    }

    public void ClearCache() => _characters.ClearLookups();

    private static bool IsStale(CharacterRecord record, TimeSpan age) =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - record.CheckedAt > (long)age.TotalMilliseconds;

    private Task<LodestoneCharacter?> FetchAsync(Player player)
    {
        var record = player.Record;
        if (DateTime.UtcNow < _pausedUntil) return Task.FromResult<LodestoneCharacter?>(null);
        if (record.World.Length == 0 || string.IsNullOrWhiteSpace(record.Name)) return Task.FromResult<LodestoneCharacter?>(null);
        if (record.LodestoneId == null && record.CheckedAt != 0 && !IsStale(record, NotFoundRetry))
            return Task.FromResult<LodestoneCharacter?>(null);

        var key = record.FullName;
        var lazy = _inFlight.GetOrAdd(key, _ => new Lazy<Task<LodestoneCharacter?>>(() => FetchCoreAsync(record)));
        var task = lazy.Value;
        task.ContinueWith(_ => _inFlight.TryRemove(new KeyValuePair<string, Lazy<Task<LodestoneCharacter?>>>(key, lazy)),
            TaskScheduler.Default);
        return task;
    }

    private async Task<LodestoneCharacter?> FetchCoreAsync(CharacterRecord record)
    {
        try
        {
            if (_lodestone == null)
            {
                await InitializeAsync();
                if (_lodestone == null) return null;
            }

            var id = record.LodestoneId;
            LodestoneCharacter? character = null;

            if (id != null)
            {
                character = await _lodestone.GetCharacter(id);
                if (character == null) return null;

                if (!Matches(character, record))
                {
                    Log.Info(LogSource, $"Lodestone id {id} no longer belongs to {record.FullName}, searching again");
                    id = null;
                    character = null;
                }
            }

            if (id == null)
            {
                id = await SearchCharacterIdAsync(record.Name, record.World);
                if (id != null) character = await _lodestone.GetCharacter(id);
            }

            record.LodestoneId = id;
            if (character?.Avatar != null) record.AvatarUrl = character.Avatar.ToString();
            else if (id == null) record.AvatarUrl = null;
            record.CheckedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _characters.Save(record);

            return character;
        }
        catch (Exception ex)
        {
            Log.Log(LogSource, CordiLogLevel.Warning, $"Lodestone lookup failed for {record.FullName}", ex);
            PauseLookups();
            return null;
        }
    }

    private static bool Matches(LodestoneCharacter character, CharacterRecord record)
    {
        if (string.IsNullOrEmpty(character.Name) || string.IsNullOrEmpty(character.Server)) return true;

        var world = character.Server.Trim().Split(' ', '[', '(')[0];

        return string.Equals(character.Name.Trim(), record.Name, StringComparison.OrdinalIgnoreCase)
            && string.Equals(world, record.World, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> SearchCharacterIdAsync(string name, string world)
    {
        if (_lodestone == null) return null;

        var query = new CharacterSearchQuery { CharacterName = name, World = world };

        for (var page = 0; page < MaxSearchPages; page++)
        {
            var results = await _lodestone.SearchCharacter(query, page: page);
            if (results == null) break;

            CharacterSearchEntry? entry = results.Results
                .FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

            if (entry != null) return entry.Id;
            if (results.CurrentPage >= results.NumPages) break;

            await Task.Delay(250);
        }

        return null;
    }

    public void Dispose()
    {
        _initGate.Dispose();
    }
}
