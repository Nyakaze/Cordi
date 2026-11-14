using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Core;
using Crovus.Factory;
using Crovus.Models;
using Crovus.Rest;
using Dalamud.Utility;

namespace Cordi.Services.Discord;

public enum SetupStepState
{
    Pending,
    Running,
    Waiting,
    Done,
    Failed,
}

public sealed class SetupStep
{
    public SetupStep(string title, string hint)
    {
        Title = title;
        Hint = hint;
    }

    public string Title { get; }

    public string Hint { get; }

    public SetupStepState State { get; set; }

    public string Detail { get; set; } = string.Empty;
}

public sealed class DiscordSetupService
{
    public const string ChannelName = "cordi";
    public const string PortalUrl = "https://discord.com/developers/applications";

    public const DiscordPermissions RequiredPermissions =
        DiscordPermissions.ViewChannel |
        DiscordPermissions.SendMessages |
        DiscordPermissions.SendMessagesInThreads |
        DiscordPermissions.CreatePublicThreads |
        DiscordPermissions.ManageThreads |
        DiscordPermissions.EmbedLinks |
        DiscordPermissions.AttachFiles |
        DiscordPermissions.ReadMessageHistory |
        DiscordPermissions.AddReactions |
        DiscordPermissions.UseExternalEmojis |
        DiscordPermissions.ManageMessages |
        DiscordPermissions.ManageWebhooks |
        DiscordPermissions.ManageChannels |
        DiscordPermissions.UseApplicationCommands;

    private const ApplicationFlags LimitedIntents =
        ApplicationFlags.GatewayPresenceLimited |
        ApplicationFlags.GatewayGuildMembersLimited |
        ApplicationFlags.GatewayMessageContentLimited;

    private const string LogSource = "Setup";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan InviteTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly Configuration.Configuration _config;
    private readonly CordiLogService Log;
    private readonly Connection.DiscordConnection _connection;
    private readonly Projections.DiscordChannelProjection _channels;
    private readonly DiscordSlashCommandService _commands;

    private CancellationTokenSource? _cts;

    public DiscordSetupService(
        Configuration.Configuration config,
        CordiLogService log,
        Connection.DiscordConnection connection,
        Projections.DiscordChannelProjection channels,
        DiscordSlashCommandService commands)
    {
        _config = config;
        Log = log;
        _connection = connection;
        _channels = channels;
        _commands = commands;
        Steps = [Token, Intents, Connect, Invite, Channel, Webhook, Commands, Test, Owner];
    }

    public SetupStep Token { get; } = new("Bot token", "Checks the token with Discord");
    public SetupStep Intents { get; } = new("Privileged intents", "Presence, server members and message content");
    public SetupStep Connect { get; } = new("Connect to Discord", "Starts the bot with this token");
    public SetupStep Invite { get; } = new("Join your server", "Opens Discord so you can add the bot to your server");
    public SetupStep Channel { get; } = new($"#{ChannelName} channel", $"Finds or creates #{ChannelName} as the default channel");
    public SetupStep Webhook { get; } = new("Webhook", "Lets Cordi post with player names and avatars");
    public SetupStep Commands { get; } = new("Slash commands", "Registers the slash commands in your server");
    public SetupStep Test { get; } = new("Permission test", "Checks permissions and posts a test message");
    public SetupStep Owner { get; } = new("Your Discord account", "Links your own account for activity titles and mentions");

    public IReadOnlyList<SetupStep> Steps { get; }

    public bool IsRunning { get; private set; }

    public Snowflake? ApplicationId { get; private set; }

    public DiscordUser? SuggestedOwner { get; private set; }

    public bool IsReady => Steps.All(step => step == Owner || step.State == SetupStepState.Done);

    public bool HasStarted => Steps.Any(step => step.State != SetupStepState.Pending);

    public string BotPageUrl => ApplicationId is { } id ? $"{PortalUrl}/{id}/bot" : PortalUrl;

    public string? InviteUrl => ApplicationId is { } id
        ? $"https://discord.com/oauth2/authorize?client_id={id}&scope=bot%20applications.commands&permissions={(ulong)RequiredPermissions}"
        : null;

    public void Start(string token)
    {
        if (IsRunning || string.IsNullOrWhiteSpace(token))
            return;

        IsRunning = true;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        foreach (var step in Steps)
        {
            step.State = SetupStepState.Pending;
            step.Detail = string.Empty;
        }

        SuggestedOwner = null;

        var ct = _cts.Token;
        _ = Task.Run(() => RunAsync(token.Trim(), ct));
    }

    public void Cancel() => _cts?.Cancel();

    public void AcceptOwner()
    {
        if (SuggestedOwner is not { } owner)
            return;

        _config.ActivityConfig.TargetUserId = owner.Id.Value;
        _config.Save();

        Owner.State = SetupStepState.Done;
        Owner.Detail = $"Using {owner.DisplayName}";
    }

    public static IReadOnlyList<DiscordChannel> Categories(IEnumerable<DiscordChannel> channels) =>
        channels.Where(c => c.Type == ChannelType.GuildCategory)
            .OrderBy(c => c.Position).ThenBy(c => c.Id.Value).ToList();

    public static IReadOnlyList<DiscordChannel> TextSiblings(IEnumerable<DiscordChannel> channels, Snowflake? categoryId) =>
        channels.Where(c => c.ParentId == categoryId && c.Type is ChannelType.GuildText or ChannelType.GuildAnnouncement
                or ChannelType.GuildForum or ChannelType.GuildMedia)
            .OrderBy(c => c.Position).ThenBy(c => c.Id.Value).ToList();

    public async Task<IReadOnlyList<DiscordChannel>> GetGuildChannelsAsync(CancellationToken ct = default)
    {
        var (context, guildId) = RequireGuild();
        return await context.Services.Guilds.GetChannelsAsync(guildId, ct);
    }

    public async Task<DiscordChannel> CreateChannelAsync(string name, ChannelType type, Snowflake? categoryId,
        Snowflake? afterId, CancellationToken ct = default)
    {
        const string reason = "Cordi channel mapping";
        var (context, guildId) = RequireGuild();

        var order = TextSiblings(await context.Services.Guilds.GetChannelsAsync(guildId, ct), categoryId)
            .Select(c => c.Id).ToList();

        var created = await context.Services.Channels.CreateAsync(guildId,
            ChannelFactory.Of(name, type).InCategory(categoryId), reason, ct);

        int anchor = afterId is { } after ? order.IndexOf(after) : -1;
        order.Insert(afterId is null ? 0 : anchor < 0 ? order.Count : anchor + 1, created.Id);

        try
        {
            await context.Rest.ModifyChannelPositionsAsync(guildId,
                order.Select((id, index) => new ChannelPositionChange(id, index)).ToList(), reason, ct);
        }
        catch (Exception ex)
        {
            Log.Warning(LogSource, $"Created #{created.Name} but could not move it into place: {ex.Message}");
        }

        await context.Services.Webhooks.GetOrCreateAsync(created.WebhookChannelId,
            Webhooks.DiscordWebhookService.WebhookName, cancellationToken: ct);

        Log.Info(LogSource, $"Created #{created.Name} with its webhook");
        return created;
    }

    private (Crovus.Client.ICrovusContext Context, Snowflake GuildId) RequireGuild()
    {
        if (_connection.Context is { } context && _commands.GuildId is { } guildId)
            return (context, guildId);

        throw new InvalidOperationException("Cordi is not connected to a server yet. Finish the setup under Settings -> Discord first.");
    }

    public void OpenInvite()
    {
        if (InviteUrl is { } url)
            Util.OpenLink(url);
    }

    private async Task RunAsync(string token, CancellationToken ct)
    {
        try
        {
            await using var rest = new DiscordRestClient(new DiscordRestOptions { Token = token });
            DiscordApplication? app = null;

            if (!await Run(Token, async () =>
                {
                    app = await rest.GetCurrentApplicationAsync(ct);
                    ApplicationId = app.Id;
                    return $"{app.Bot?.DisplayName ?? app.Name}, application {app.Name}";
                }))
                return;

            if (!await Run(Intents, async () =>
                {
                    if (HasAllIntents(app!))
                        return "Presence, server members and message content are on";

                    var updated = await rest.ModifyCurrentApplicationFlagsAsync(app!.Flags | LimitedIntents, ct);

                    if (!HasAllIntents(updated))
                        throw new InvalidOperationException("Discord did not turn them on. Enable Presence, Server Members and Message Content on the Bot page.");

                    return "Turned on presence, server members and message content";
                }))
                return;

            bool restart = !_connection.Session.IsReady || _config.Discord.BotToken != token;
            _config.Discord.BotToken = token;
            _config.Save();

            if (!await Run(Connect, async () =>
                {
                    if (restart)
                        await _connection.StartAsync();

                    var deadline = DateTime.UtcNow + ConnectTimeout;

                    while (!_connection.Session.IsReady)
                    {
                        if (DateTime.UtcNow > deadline)
                            throw new TimeoutException("Discord did not accept the connection. Check the privileged intents on the Bot page and try again.");

                        await Task.Delay(PollInterval, ct);
                    }

                    return $"Connected as {_connection.Session.CurrentUser?.DisplayName}";
                }))
                return;

            Snowflake guildId = default;

            if (!await Run(Invite, async () =>
                {
                    if (_commands.GuildId is not { } found)
                    {
                        Invite.State = SetupStepState.Waiting;
                        Invite.Detail = "Pick your server in the browser and click Authorize";
                        OpenInvite();

                        var deadline = DateTime.UtcNow + InviteTimeout;

                        while (_commands.GuildId is null)
                        {
                            if (DateTime.UtcNow > deadline)
                                throw new TimeoutException("The bot did not join a server. Use Invite to try again.");

                            await Task.Delay(PollInterval, ct);
                        }

                        found = _commands.GuildId.Value;
                    }

                    guildId = found;
                    return $"In {_channels.Guilds.FirstOrDefault(g => g.Id == found)?.Name ?? found.ToString()}";
                }))
                return;

            var context = _connection.Context!;
            DiscordChannel? channel = null;
            bool channelChanged = false;

            if (!await Run(Channel, async () =>
                {
                    if (await ResolveChannelAsync(context, _config.Discord.DefaultChannelId, ct) is { } saved)
                    {
                        channel = saved;
                        return $"Using your default channel #{saved.Name}";
                    }

                    foreach (var mappedId in _config.MappingCache.Values.ToArray())
                    {
                        if (await ResolveChannelAsync(context, mappedId, ct) is not { } mapped)
                            continue;

                        channel = mapped;
                        return $"No default channel, your channel mappings stay as they are. Testing with #{mapped.Name}";
                    }

                    var all = await context.Services.Guilds.GetChannelsAsync(guildId, ct);
                    channel = all.FirstOrDefault(c => c.Type == ChannelType.GuildText &&
                                                      string.Equals(c.Name, ChannelName, StringComparison.OrdinalIgnoreCase));
                    bool created = channel is null;

                    channel ??= await context.Services.Channels.CreateTextAsync(guildId, ChannelName,
                        reason: "Cordi setup", cancellationToken: ct);

                    _config.Discord.DefaultChannelId = channel.Id.ToString();
                    _config.Save();
                    channelChanged = true;

                    return created ? $"Created #{channel.Name}" : $"Found #{channel.Name}";
                }))
                return;

            DiscordWebhook? webhook = null;

            if (!await Run(Webhook, async () =>
                {
                    webhook = await context.Services.Webhooks.GetOrCreateAsync(
                        channel!.WebhookChannelId, Webhooks.DiscordWebhookService.WebhookName, cancellationToken: ct);
                    return $"{webhook.Name} ready in #{channel.Name}";
                }))
                return;

            if (!await Run(Commands, async () =>
                {
                    if (!_config.SlashCommands.Enabled)
                        return "Off, turn them on under Slash Commands";

                    await _commands.RegisterCommandsAsync();
                    var registered = await context.Services.Commands.GetAllAsync(ApplicationId!.Value, guildId, ct);

                    if (registered.Count == 0)
                        throw new InvalidOperationException("Discord did not accept the commands, check the log for details.");

                    return $"{registered.Count} registered";
                }))
                return;

            if (!await Run(Test, async () =>
                {
                    var self = _connection.Session.CurrentUser!;
                    var granted = await context.Services.Guilds.PermissionsOfAsync(guildId, self.Id, ct);

                    var missing = RequiredPermissions & ~granted;

                    if (!granted.HasFlag(DiscordPermissions.Administrator) && missing != DiscordPermissions.None)
                        throw new InvalidOperationException($"Missing {missing}. Use Invite to grant them.");

                    if (!channelChanged || channel!.Type is ChannelType.GuildForum or ChannelType.GuildMedia)
                        return "All permissions granted";

                    await context.Services.Webhooks.SendAsync(webhook!, "Cordi is connected and ready.", channel.ThreadId,
                        wait: true, cancellationToken: ct);
                    return $"Posted a test message in #{channel.Name}";
                }))
                return;

            await Run(Owner, async () =>
            {
                if (_config.ActivityConfig.TargetUserId != 0)
                    return "Already set";

                var owner = await context.Services.Guilds.GetOwnerAsync(guildId, ct);
                SuggestedOwner = owner;
                Owner.State = SetupStepState.Waiting;
                return $"Is {owner.DisplayName} you? Used for activity titles and mentions";
            });
        }
        catch (Exception ex)
        {
            Log.Error(LogSource, "Setup stopped unexpectedly", ex);
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task<bool> Run(SetupStep step, Func<Task<string>> action)
    {
        step.State = SetupStepState.Running;
        step.Detail = string.Empty;

        try
        {
            var detail = await action();

            if (step.State == SetupStepState.Running || (step.State == SetupStepState.Waiting && step != Owner))
                step.State = SetupStepState.Done;

            step.Detail = detail;
            return true;
        }
        catch (OperationCanceledException) when (_cts?.IsCancellationRequested == true)
        {
            step.State = SetupStepState.Failed;
            step.Detail = "Cancelled";
            return false;
        }
        catch (Exception ex)
        {
            step.State = SetupStepState.Failed;
            step.Detail = Describe(ex);
            Log.Warning(LogSource, $"{step.Title} failed: {ex.Message}");
            return false;
        }
    }

    private async Task<DiscordChannel?> ResolveChannelAsync(Crovus.Client.ICrovusContext context, string? id,
        CancellationToken ct)
    {
        if (!ulong.TryParse(id, out var channelId) || channelId == 0)
            return null;

        if (_channels.Find(channelId) is { } known)
            return known;

        try
        {
            return await context.Services.Channels.GetAsync(new Snowflake(channelId), ct);
        }
        catch (DiscordRestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            Log.Warning(LogSource, $"Saved channel {channelId} is gone or hidden from the bot");
            return null;
        }
    }

    private static bool HasAllIntents(DiscordApplication app) =>
        app.HasIntent(ApplicationFlags.GatewayPresence, ApplicationFlags.GatewayPresenceLimited) &&
        app.HasIntent(ApplicationFlags.GatewayGuildMembers, ApplicationFlags.GatewayGuildMembersLimited) &&
        app.HasIntent(ApplicationFlags.GatewayMessageContent, ApplicationFlags.GatewayMessageContentLimited);

    private static string Describe(Exception ex) => ex switch
    {
        DiscordRestException { StatusCode: HttpStatusCode.Unauthorized } =>
            "Discord rejected this token. Reset it on the Bot page and paste the new one.",
        DiscordRestException { StatusCode: HttpStatusCode.Forbidden } =>
            "The bot lacks a permission for this. Use Invite to grant it again.",
        _ => ex.Message,
    };
}
