using System.Threading;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Services.Discord.Dispatch;
using Crovus.Events;

namespace Cordi.Services.Discord.Handlers.Messages;

[DiscordHandler]
public class TellRelayHandler : IDiscordMessageHandler
{
    private readonly DiscordMessageRouter _router;

    public TellRelayHandler(DiscordMessageRouter router)
    {
        _router = router;
    }

    public async Task HandleAsync(MessageCreatedEvent e, CancellationToken ct)
    {
        await _router.RouteTellMessage(e.Message, e.ChannelId);
    }
}
