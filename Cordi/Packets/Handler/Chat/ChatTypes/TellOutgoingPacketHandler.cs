using System.Linq;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Domain;
using Cordi.Services.Discord;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Cordi.Packets.Handler.Chat.ChatTypes;

public static class TellOutgoingPacketHandler
{
    public static async Task HandleAsync(ChatMessage msg, Cordi.Services.Discord.Send.DiscordSender discord)
    {
        var correspondentName = msg.SenderName;
        var correspondentWorld = msg.SenderWorld;

        if (msg.Message.Payloads.FirstOrDefault(x => x.Type == PayloadType.Player) is PlayerPayload playerLink)
        {
            correspondentName = playerLink.PlayerName;
            correspondentWorld = playerLink.World.Value.Name.ExtractText();
        }
        else if (msg.Sender.Payloads.FirstOrDefault(x => x.Type == PayloadType.Player) is PlayerPayload senderLink)
        {
            correspondentName = senderLink.PlayerName;
            correspondentWorld = senderLink.World.Value.Name.ExtractText();
        }

        var correspondent = $"{correspondentName}@{correspondentWorld}";
        var localPlayer = (Player?)CordiPlugin.Plugin.LocalPlayer.Current ?? Player.FromNameWorld("Unknown", "Unknown");

        TellIncommingPacketHandler.LastTellActivity[correspondent] = System.DateTime.UtcNow;

        await discord.SendMessage(null, msg.Message, localPlayer, XivChatType.TellOutgoing, correspondent);
    }
}
