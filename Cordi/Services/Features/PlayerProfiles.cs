using System;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Domain;
using Dalamud.Utility;

namespace Cordi.Services.Features;

public static class PlayerProfiles
{
    public static string? FFLogsUrl(Player player)
    {
        var worldId = player.ResolveWorldId();
        if (worldId == 0) return null;

        var world = Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>()?.GetRowOrDefault(worldId);
        if (world is not { } row) return null;

        var region = row.DataCenter.ValueNullable?.Region.RowId switch
        {
            1 => "jp",
            2 => "na",
            3 => "eu",
            4 => "oc",
            _ => null,
        };

        if (region == null) return null;

        var server = row.Name.ExtractText().ToLowerInvariant();
        return $"https://www.fflogs.com/character/{region}/{server}/{Uri.EscapeDataString(player.Name)}";
    }

    public static void OpenFFLogs(Player player)
    {
        if (FFLogsUrl(player) is { } url) Util.OpenLink(url);
    }

    public static void OpenTomestone(Player player)
    {
        var plugin = CordiPlugin.Plugin;
        var target = string.IsNullOrEmpty(player.World) ? Player.FromNameWorld(player.Name, player.ResolveWorldName()) : player;

        Task.Run(async () =>
        {
            string? id = null;

            try
            {
                id = await plugin.Lodestone.ResolveLodestoneIdAsync(target).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                plugin.LogService.Warning("Tomestone", $"Lodestone lookup failed for {target.FullName}: {ex.Message}");
            }

            if (string.IsNullOrEmpty(id))
            {
                await Service.Framework.RunOnFrameworkThread(() =>
                    plugin.NotificationManager.Add("Tomestone", $"Could not find {target.Name} on the Lodestone.", CordiNotificationType.Warning));
                return;
            }

            var slug = target.Name.ToLowerInvariant().Replace(" ", "-").Replace("'", string.Empty);
            Util.OpenLink($"https://tomestone.gg/character/{id}/{slug}");
        });
    }
}
