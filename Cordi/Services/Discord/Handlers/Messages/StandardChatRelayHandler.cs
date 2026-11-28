using System.Threading;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Services.Discord.Dispatch;
using Crovus.Events;

namespace Cordi.Services.Discord.Handlers.Messages;

[DiscordHandler]
public class StandardChatRelayHandler : IDiscordMessageHandler
{
    private readonly DiscordMessageRouter _router;

    public StandardChatRelayHandler(DiscordMessageRouter router)
    {
        _router = router;
    }

    public async Task HandleAsync(MessageCreatedEvent e, CancellationToken ct)
    {
        await _router.RouteStandardMessage(e.Message, e.ChannelId);
    }
}
