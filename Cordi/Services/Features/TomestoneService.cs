using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Cordi.Core.Caching;
using Lumina.Excel.Sheets;
using Cordi.Core;
using Cordi.Domain;

namespace Cordi.Services.Features;

public record GearInfo(int ItemLevel, string? ClassIconUrl = null);

public record RaidEncounter(
    string RaidName,
    double? BestPercent,
    int ClearCount
);

public record RaidActivity(
    IReadOnlyList<RaidEncounter> Encounters
);

public class TomestoneService : IDisposable
{
    private const string LogSource = "Tomestone";

    private readonly CordiLogService Log;
    private readonly LodestoneService _lodestone;
    private readonly HttpClient _httpClient;
    private readonly Cache<string, GearInfo> _gearLevelCache;
    private readonly Cache<string, RaidActivity> _raidActivityCache;

    private static readonly Dictionary<string, string> ClassJobMapping = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PLD"] = "Paladin",
        ["WAR"] = "Warrior",
        ["DRK"] = "DarkKnight",
        ["GNB"] = "Gunbreaker",
        ["WHM"] = "WhiteMage",
        ["SCH"] = "Scholar",
        ["AST"] = "Astrologian",
        ["SGE"] = "Sage",
        ["MNK"] = "Monk",
        ["DRG"] = "Dragoon",
        ["NIN"] = "Ninja",
        ["SAM"] = "Samurai",
        ["RPR"] = "Reaper",
        ["VPR"] = "Viper",
        ["BRD"] = "Bard",
        ["MCH"] = "Machinist",
        ["DNC"] = "Dancer",
        ["BLM"] = "BlackMage",
        ["SMN"] = "Summoner",
        ["RDM"] = "RedMage",
        ["PCT"] = "Pictomancer",
        ["BLU"] = "BlueMage"
    };

    public TomestoneService(ICacheRegistry caches, LodestoneService lodestone, CordiLogService log)
    {
        Log = log;
        _lodestone = lodestone;
        _gearLevelCache = new Cache<string, GearInfo>("tomestone.gearLevels", caches,
            maxSize: 200, ttl: TimeSpan.FromHours(1));
        _raidActivityCache = new Cache<string, RaidActivity>("tomestone.raidActivity", caches,
            maxSize: 200, ttl: TimeSpan.FromHours(2));
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        _httpClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
    }

    public Task InitializeAsync()
    {
        Log.Info(LogSource, "TomestoneService initialized (using JSON API for gear levels).");
        return Task.CompletedTask;
    }



    public static string Slug(Player player) =>
        player.Name.ToLowerInvariant().Replace(" ", "-").Replace("'", string.Empty);

    public async Task<GearInfo> GetAverageItemLevelAsync(Player player, string? classJob = null)
    {
        var name = player.Name;
        var world = player.World;
        var key = player.FullName;

        if (_gearLevelCache.TryGet(key, out var cachedLevel))
        {
            return cachedLevel;
        }

        try
        {
            var gearInfo = await GetItemLevelFromTomestoneAsync(player, classJob);
            if (gearInfo.ItemLevel > 0)
            {
                _gearLevelCache.Set(key, gearInfo);
                Log.Info(LogSource, $"Got gear level from JSON API for {name}@{world}: {gearInfo.ItemLevel}");
                return gearInfo;
            }

            Log.Debug(LogSource, $"Tomestone.gg unavailable for {name}@{world}, trying Lodestone");
            var lodestoneLevel = await _lodestone.GetAverageItemLevelAsync(player);
            if (lodestoneLevel > 0)
            {
                var lodestoneGearInfo = new GearInfo(lodestoneLevel);
                _gearLevelCache.Set(key, lodestoneGearInfo);
                Log.Debug(LogSource, $"Got gear level from Lodestone for {name}@{world}: {lodestoneLevel}");
                return lodestoneGearInfo;
            }
        }
        catch (Exception ex)
        {
            Log.Debug(LogSource, $"Failed to get gear level for {name}@{world}: {ex.Message}");
        }

        return new GearInfo(0);
    }

    private async Task<GearInfo> GetItemLevelFromTomestoneAsync(Player player, string? classJob)
    {
        var name = player.Name;
        var world = player.World;
        var lodestoneId = player.LodestoneId;

        if (string.IsNullOrEmpty(lodestoneId))
        {
            Log.Debug(LogSource, $"Cannot fetch from tomestone.gg - no Lodestone ID for {name}@{world}");
            return new GearInfo(0);
        }

        var slug = Slug(player);

        var url = $"https://tomestone.gg/character-contents/{lodestoneId}/{slug}";

        Log.Info(LogSource, $"Fetching JSON: {url}");

        try
        {
            var response = await _httpClient.GetAsync(url);

            Log.Info(LogSource, $"Response: {response.StatusCode} for {name}@{world}");

            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    Log.Info(LogSource, $"404 Not Found - Character {name}@{world} not on tomestone.gg (ID: {lodestoneId})");
                }
                else
                {
                    Log.Warning(LogSource, $"HTTP {response.StatusCode} for {url}");
                }
                return new GearInfo(0);
            }

            var json = await response.Content.ReadAsStringAsync();
            Log.Info(LogSource, $"Successfully fetched JSON ({json.Length} bytes) for {name}@{world}");

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.TryGetProperty("profile", out var profile) && profile.ValueKind != JsonValueKind.Null)
            {
                if (!string.IsNullOrEmpty(classJob) && profile.TryGetProperty("gearSetList", out var gearSetList) && gearSetList.ValueKind == JsonValueKind.Array)
                {
                    var classJobFullName = ClassJobMapping.TryGetValue(classJob, out var fullName)
                        ? fullName
                        : classJob;

                    Log.Debug(LogSource, $"Looking for class {classJob} (mapped to: {classJobFullName})");

                    foreach (var gearSet in gearSetList.EnumerateArray())
                    {
                        if (gearSet.ValueKind == JsonValueKind.Null) continue;

                        if (gearSet.TryGetProperty("id", out var id) &&
                            id.GetString()?.Equals(classJobFullName, StringComparison.OrdinalIgnoreCase) == true)
                        {
                            if (gearSet.TryGetProperty("name", out var nameField))
                            {
                                var nameStr = nameField.GetString();
                                if (!string.IsNullOrEmpty(nameStr))
                                {
                                    var parts = nameStr.Split(' ');
                                    if (parts.Length > 0 && int.TryParse(parts[0], out var level))
                                    {
                                        string? iconUrl = null;
                                        if (gearSet.TryGetProperty("icon", out var iconField))
                                        {
                                            iconUrl = iconField.GetString();
                                        }

                                        Log.Info(LogSource, $"Extracted item level: {level} for {classJobFullName} ({name}@{world})");
                                        return new GearInfo(level, iconUrl);
                                    }
                                }
                            }
                        }
                    }
                    Log.Debug(LogSource, $"Could not find {classJobFullName} in gearSetList for {name}@{world}");
                }

                if (profile.TryGetProperty("gearSetAndAttributes", out var gearSetAndAttributes) && gearSetAndAttributes.ValueKind != JsonValueKind.Null)
                {
                    if (gearSetAndAttributes.TryGetProperty("gearSet", out var gearSet) && gearSet.ValueKind != JsonValueKind.Null)
                    {
                        if (gearSet.TryGetProperty("itemLevel", out var itemLevel))
                        {
                            var level = itemLevel.GetInt32();
                            Log.Info(LogSource, $"Extracted currently equipped item level: {level} for {name}@{world}");
                            return new GearInfo(level);
                        }
                    }
                }
            }

            Log.Debug(LogSource, $"Could not find itemLevel in JSON for {name}@{world}");
            return new GearInfo(0);
        }
        catch (Exception ex)
        {
            Log.Debug(LogSource, $"Failed to fetch tomestone.gg JSON for {name}@{world}: {ex.Message}");
            return new GearInfo(0);
        }
    }

    public async Task<RaidActivity> GetRaidActivityAsync(Player player)
    {
        var name = player.Name;
        var world = player.World;
        var key = player.FullName;
        var lodestoneId = player.LodestoneId;
        var slug = Slug(player);
        var expansion = "dawntrail";
        var league = "all";
        var zone = "aac-heavyweight-savage";

        if (_raidActivityCache.TryGet(key, out var cachedActivity))
        {
            Log.Debug(LogSource, $"Using cached raid activity for {name}@{world}");
            return cachedActivity;
        }

        try
        {
            var raidData = new Dictionary<string, (double? bestPercent, int clearCount)>();
            const int maxPages = 50;
            int currentPage = 1;

            while (currentPage <= maxPages)
            {
                var url = currentPage == 1
                    ? $"https://tomestone.gg/character-contents/{lodestoneId}/{slug}/activity?category=raids&expansion={expansion}&league={league}&zone={zone}"
                    : $"https://tomestone.gg/character-contents/{lodestoneId}/{slug}/activity?category=raids&expansion={expansion}&league={league}&page={currentPage}&zone={zone}";

                Log.Debug(LogSource, $"Fetching raid activity page {currentPage} for {name}@{world}: {url}");

                var response = await _httpClient.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        Log.Debug(LogSource, $"No raid activity found for {name}@{world}");
                    }
                    else
                    {
                        Log.Warning(LogSource, $"HTTP {response.StatusCode} for raid activity: {url}");
                    }
                    break;
                }

                var json = await response.Content.ReadAsStringAsync();
                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(json);
                }
                catch (JsonException)
                {
                    var contentType = response.Content.Headers.ContentType?.MediaType;
                    if (contentType == "text/html")
                    {
                        Log.Debug(LogSource, $"No raid activity tracked for {name}@{world} (HTML response, character likely not on tomestone.gg)");
                    }
                    else
                    {
                        var preview = json.Length > 500 ? json.Substring(0, 500) : json;
                        Log.Warning(LogSource, $"Unexpected non-JSON response for {name}@{world} (page {currentPage}), Content-Type: {contentType}\nBody preview: {preview}");
                    }
                    break;
                }
                using var _doc = document;
                var root = document.RootElement;

                if (!root.TryGetProperty("activities", out var activities1) || activities1.ValueKind == JsonValueKind.Null ||
                    !activities1.TryGetProperty("activities", out var activities2) || activities2.ValueKind == JsonValueKind.Null ||
                    !activities2.TryGetProperty("activities", out var activities3) || activities3.ValueKind == JsonValueKind.Null ||
                    !activities3.TryGetProperty("paginator", out var paginator) || paginator.ValueKind == JsonValueKind.Null ||
                    !paginator.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array ||
                    data.GetArrayLength() == 0)
                {
                    Log.Debug(LogSource, $"No more data on page {currentPage}, stopping pagination");
                    break;
                }

                foreach (var item in data.EnumerateArray())
                {
                    if (!item.TryGetProperty("activity", out var activityData) || activityData.ValueKind == JsonValueKind.Null)
                        continue;

                    if (!activityData.TryGetProperty("encounter", out var encounter) || encounter.ValueKind == JsonValueKind.Null ||
                        !encounter.TryGetProperty("instanceContentLocalizedName", out var raidNameProp) || raidNameProp.ValueKind == JsonValueKind.Null)
                        continue;

                    var raidName = raidNameProp.GetString();
                    if (string.IsNullOrEmpty(raidName))
                        continue;

                    if (!raidData.ContainsKey(raidName))
                    {
                        raidData[raidName] = (null, 0);
                    }

                    var currentData = raidData[raidName];

                    if (activityData.TryGetProperty("bestPercent", out var bestPercentProp))
                    {
                        var bestPercentStr = bestPercentProp.GetString();
                        if (!string.IsNullOrEmpty(bestPercentStr) && bestPercentStr.EndsWith("%"))
                        {
                            var percentValue = bestPercentStr.TrimEnd('%');
                            if (double.TryParse(percentValue, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var bestPercent))
                            {
                                if (currentData.bestPercent == null || bestPercent < currentData.bestPercent.Value)
                                {
                                    currentData.bestPercent = bestPercent;
                                }
                            }
                        }
                    }

                    if (activityData.TryGetProperty("killsCount", out var killsCountProp))
                    {
                        var killsCount = killsCountProp.GetInt32();
                        currentData.clearCount += killsCount;
                    }

                    raidData[raidName] = currentData;
                }

                Log.Debug(LogSource, $"Processed page {currentPage} with {data.GetArrayLength()} activities");
                currentPage++;
            }

            var raidEncounters = raidData
                .Select(kvp => new RaidEncounter(kvp.Key, kvp.Value.bestPercent, kvp.Value.clearCount))
                .ToList();

            Log.Info(LogSource, $"Found {raidEncounters.Count} raids for {name}@{world}");

            var activity = new RaidActivity(raidEncounters);

            _raidActivityCache.Set(key, activity);

            return activity;
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, $"Failed to get raid activity for {name}@{world}: {ex.Message}");
            return new RaidActivity(Array.Empty<RaidEncounter>());
        }
    }

    public void ClearCache()
    {
        _gearLevelCache.Clear();
        _raidActivityCache.Clear();
        Log.Info(LogSource, "Cleared Tomestone cache.");
    }

    public void Dispose()
    {
        _httpClient?.Dispose();
    }
}
