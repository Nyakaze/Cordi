using System.Threading;
using System.Threading.Tasks;
using Cordi.Core;
using Cordi.Services.Discord.Dispatch;
using Crovus.Events;

namespace Cordi.Services.Discord.Handlers.Messages;

[DiscordHandler]
public class ExtraChatRelayHandler : IDiscordMessageHandler
{
    private readonly DiscordMessageRouter _router;

    public ExtraChatRelayHandler(DiscordMessageRouter router)
    {
        _router = router;
    }

    public async Task HandleAsync(MessageCreatedEvent e, CancellationToken ct)
    {
        await _router.RouteExtraChatMessage(e.Message, e.ChannelId);
    }
}
