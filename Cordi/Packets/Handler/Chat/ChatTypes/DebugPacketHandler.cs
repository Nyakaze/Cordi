using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Packets.Attributes;
using Cordi.Services.Discord;
using Cordi.Core;
using Cordi.Domain;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Cordi.Configuration;

namespace Cordi.Packets.Handler.Chat.ChatTypes;

[ChatType(XivChatType.Debug)]
public class DebugPacketHandler : IChatHandler
{
    public XivChatType ChatType => XivChatType.Debug;

    public async Task<Task> HandleAsync(ChatMessage msg, DiscordHandler discord, CancellationToken ct = default)
    {
        var (label, senderName, content) = ParseDebugMessage(msg.Message.TextValue);

        if (string.IsNullOrEmpty(label)) return Task.CompletedTask;

        var config = CordiPlugin.Plugin.Config.Chat;

        if (!config.ExtraChatMappings.ContainsKey(label))
        {
            config.ExtraChatMappings[label] = new Configuration.ExtraChatConnection();
            CordiPlugin.Plugin.Config.Save();
            CordiPlugin.Plugin.NotificationManager.Add("New Channel Discovered!", $"Found ExtraChat channel: {label}. Go to Chat settings to map it.", Cordi.Services.CordiNotificationType.Info);
        }
        if (config.ExtraChatMappings.TryGetValue(label, out var connection) && !string.IsNullOrEmpty(connection.DiscordChannelId))
        {
            string world = "";
            string name = senderName;
            if (name.Contains("@"))
            {
                var parts = name.Split('@', 2);
                name = parts[0];
                world = parts[1];
            }

            var sender = Player.FromNameWorld(name, world);
            if (world.Length == 0 && sender.AvatarUrl == null && CordiPlugin.Plugin.Characters.FindWorld(name) is { } knownWorld)
                sender = Player.FromNameWorld(name, knownWorld);

            if (ulong.TryParse(connection.DiscordChannelId, out var channelId))
            {
                try
                {
                    await discord.SendMessage(channelId, content, sender, XivChatType.Debug);
                }
                catch (System.Exception ex)
                {
                    CordiPlugin.Plugin.LogService.Error("ExtraChat", $"Failed to send ExtraChat message to Discord channel {channelId}", ex);
                }
            }
        }

        return Task.CompletedTask;
    }

    private (string label, string senderName, string content) ParseDebugMessage(string input)
    {

        int endBracket = input.IndexOf(']');
        int startAngle = input.IndexOf('<');
        int endAngle = input.IndexOf('>');

        if (endBracket == -1 || startAngle == -1 || endAngle == -1)
            return ("", "", "");

        string type = input.Substring(1, endBracket - 1);

        string name = input.Substring(startAngle + 1, endAngle - startAngle - 1);

        string msg = input.Substring(endAngle + 1).TrimStart();

        return (type, name, msg);
    }
}
