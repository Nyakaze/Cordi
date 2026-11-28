using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cordi.Domain;
using Cordi.Packets.Handler.Chat.ChatTypes;
using Cordi.Services.Discord;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Cordi.Packets.Handler.Chat;

public sealed class ChatRouter
{
    private static readonly HashSet<XivChatType> Relayed =
    [
        XivChatType.Say, XivChatType.Shout, XivChatType.Yell, XivChatType.FreeCompany,
        XivChatType.Party, XivChatType.Alliance,
        XivChatType.Ls1, XivChatType.Ls2, XivChatType.Ls3, XivChatType.Ls4,
        XivChatType.Ls5, XivChatType.Ls6, XivChatType.Ls7, XivChatType.Ls8,
        XivChatType.CrossLinkShell1, XivChatType.CrossLinkShell2, XivChatType.CrossLinkShell3, XivChatType.CrossLinkShell4,
        XivChatType.CrossLinkShell5, XivChatType.CrossLinkShell6, XivChatType.CrossLinkShell7, XivChatType.CrossLinkShell8,
    ];

    public Task RouteAsync(ChatMessage msg, Cordi.Services.Discord.Send.DiscordSender discord) => msg.ChatType switch
    {
        XivChatType.TellIncoming => TellIncommingPacketHandler.HandleAsync(msg, discord),
        XivChatType.TellOutgoing => TellOutgoingPacketHandler.HandleAsync(msg, discord),
        XivChatType.Debug => DebugPacketHandler.HandleAsync(msg, discord),
        var type when Relayed.Contains(type) => RelayAsync(msg, discord),
        _ => Task.CompletedTask,
    };

    internal static async Task RelayAsync(ChatMessage msg, Cordi.Services.Discord.Send.DiscordSender discord)
    {
        var log = Core.CordiPlugin.Plugin.LogService;

        if (msg.Sender.Payloads.FirstOrDefault(x => x.Type == PayloadType.Player) is not PlayerPayload playerLink)
        {
            if (Core.CordiPlugin.Plugin.LocalPlayer.Current is { } self && msg.Sender.TextValue.EndsWith(self.Name))
            {
                log.Debug("ChatHandler", $"Routing [{msg.ChatType}] from self to Discord");
                await discord.SendMessage(null, msg.Message, self, msg.ChatType);
                return;
            }

            log.Warning("ChatHandler", $"No player payload for [{msg.ChatType}] sender: {msg.Sender.TextValue}");
            return;
        }

        log.Debug("ChatHandler", $"Routing [{msg.ChatType}] from {playerLink.PlayerName} to Discord");
        await discord.SendMessage(
            null,
            msg.Message,
            Player.FromNameWorld(playerLink.PlayerName, playerLink.World.Value.Name.ExtractText()),
            msg.ChatType);
    }
}
