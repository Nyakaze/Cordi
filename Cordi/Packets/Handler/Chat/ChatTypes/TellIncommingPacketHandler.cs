using System.Linq;
using System.Threading.Tasks;
using Cordi.Services.Discord;
using Cordi.Core;
using Cordi.Domain;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Cordi.Packets.Handler.Chat.ChatTypes;

public static class TellIncommingPacketHandler
{
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.DateTime> LastTellActivity = new();

    public static async Task HandleAsync(ChatMessage msg, Cordi.Services.Discord.Send.DiscordSender discord)
    {
        string? correspondent = null;
        PlayerPayload? playerLink = null;

        if (msg.Sender.Payloads.FirstOrDefault(x => x.Type == PayloadType.Player) is PlayerPayload pp)
        {
            playerLink = pp;
            correspondent = $"{playerLink.PlayerName}@{playerLink.World.Value.Name.ExtractText()}";
        }
        else
        {
            playerLink = msg.Message.Payloads.FirstOrDefault(x => x.Type == PayloadType.Player) as PlayerPayload;

            if (playerLink != null)
            {
                correspondent = $"{playerLink.PlayerName}@{playerLink.World.Value.Name.ExtractText()}";
            }
        }

        if (playerLink != null && !string.IsNullOrEmpty(correspondent))
        {
            var sender = Player.FromNameWorld(playerLink.PlayerName ?? string.Empty,
                playerLink.World.Value.Name.ExtractText());

            var now = System.DateTime.UtcNow;
            var shouldNotify = !LastTellActivity.TryGetValue(correspondent, out var lastTime)
                               || (now - lastTime).TotalSeconds > CordiPlugin.Plugin.Config.Chat.TellNotificationCooldownSeconds;
            LastTellActivity[correspondent] = now;

            await discord.SendMessage(null, msg.Message, sender, XivChatType.TellIncoming, correspondent);

            if (shouldNotify && CordiPlugin.Plugin.Config.Chat.EnableTellNotification
                && ulong.TryParse(CordiPlugin.Plugin.Config.Chat.TellNotificationChannelId, out var notifChannelId)
                && notifChannelId > 0)
            {
                string link = "";
                if (CordiPlugin.Plugin.Characters.ThreadFor(correspondent) is { } threadId)
                {
                    link = $"<#{threadId}>";
                }

                string notifMsg = $"U got a Tell from {correspondent} {link}";
                CordiPlugin.Plugin.LogService.Info("Tell", $"Sending Tell Notification to {notifChannelId}: {notifMsg} | correspondent: {correspondent} | link: {link}");
                CordiPlugin.Plugin.LogService.FireAndForget(
                    discord.SendWebhookMessage(notifChannelId, notifMsg, sender), "Tell", "Failed to send the tell notification");
            }
        }
    }
}
