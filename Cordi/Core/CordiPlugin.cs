using System;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Cordi.Attributes;
using Cordi.Packets;
using Cordi.Packets.Handler;
using Cordi.Packets.Handler.Chat;
using Cordi.Services;
using Cordi.Services.Activity;
using Cordi.Services.Discord;
using Cordi.Services.Features;

using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Lumina.Data.Files;
using Microsoft.Extensions.DependencyInjection;
using ECommons;

using Cordi.Configuration;
using Cordi.Core.Caching;
using Cordi.Core.Scheduling;
using Cordi.Domain;
using Cordi.Services.Discord.Dispatch;
using Cordi.Services.Discord.Presence;
using Cordi.Services.Discord.Projections;
using Cordi.Services.Discord.Webhooks;
using DiscordConnection = Cordi.Services.Discord.Connection.DiscordConnection;
using Cordi.Services.Discord.Queue;
using Cordi.Services.Chatbox;
using Cordi.Services.Emojis;
using Cordi.UI.Windows;
using Newtonsoft.Json;

namespace Cordi.Core;

public class CordiPlugin : IDalamudPlugin
{
    public static CordiPlugin Plugin { get; private set; }
    private readonly CordiCommandManager<CordiPlugin> commandManager;
    private readonly ConfigWindow configWindow;
    public ConfigWindow MainConfigWindow => configWindow;
    public Cordi.Services.Discord.Send.DiscordSender Discord { get; set; }
    public LodestoneService Lodestone { get; private set; }
    public TomestoneService Tomestone { get; private set; }
    public GameBlacklistService GameBlacklist { get; private set; }
    public DiscordWebhookService Webhook { get; private set; }
    public DiscordEmbedFactory EmbedFactory { get; private set; }
    public AdvertisementFilterService AdvertisementFilterService { get; private set; }
    public ActivityManager ActivityManager { get; private set; }
    public RichPresenceService RichPresence { get; private set; } = null!;
    public EmoteTitleService EmoteTitles { get; private set; }
    public HonorificBridge HonorificBridge { get; private set; }
    public DiscordSlashCommandService SlashCommandService { get; private set; }
    public ScreenshotService Screenshot { get; private set; }



    public Cordi.Configuration.Configuration Config = null!;

    private readonly ServiceProvider _provider;

    private readonly ChatRouter _router;
    public NotificationManager NotificationManager { get; private set; }
    public UpdateService Updates { get; private set; } = null!;
    public ChangelogService Changelog { get; private set; } = null!;
    public CordiLogService LogService { get; private set; }
    public ICacheRegistry CacheRegistry { get; private set; } = null!;
    public PlayerRegistry Players { get; private set; } = null!;
    public CharacterStore Characters { get; private set; } = null!;
    public LocalPlayerProvider LocalPlayer { get; private set; } = null!;
    public DiscordConnection DiscordConnection { get; private set; } = null!;
    private Cordi.Services.Discord.Connection.BotStatusNotifier? _botStatus;
    public DiscordSetupService DiscordSetup { get; private set; } = null!;
    public DiscordEventPump DiscordDispatcher { get; private set; } = null!;
    public DiscordPresenceWatcher PresenceWatcher { get; private set; } = null!;
    public DiscordChannelProjection Channels { get; private set; } = null!;
    public DiscordSendQueue DiscordSendQueue { get; private set; } = null!;
    public FrameworkScheduler FrameworkScheduler { get; private set; } = null!;
    public bool IsLogsTabVisible
    {
        get => Config?.LogsTabVisible ?? false;
        set
        {
            if (Config != null)
            {
                Config.LogsTabVisible = value;
                Config.Save();
            }
        }
    }
    private bool _prevComboPressed;

    public static bool GposeActive => Service.ClientState.IsGPosing;

    public static bool CutsceneActive =>
        !GposeActive
        && (Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]
            || Service.Condition[ConditionFlag.WatchingCutscene78]);

    public static bool CinematicActive => GposeActive || CutsceneActive;



    public string Name => "Cordi";
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;

    private readonly WindowSystem windowSystem = new("Cordi");

    [PluginService] internal static IChatGui ChatGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;

    public ChatMessenger _chat = null!;
    public AudioService Audio { get; private set; }
    public VisibilityService Visibility { get; private set; }
    public PeeperService Peeper { get; private set; }
    public PeeperWindow PeeperWindow { get; private set; }
    public ChangelogWindow ChangelogWindow { get; private set; } = null!;
    public EmoteLogService EmoteLog { get; private set; }
    public EmoteLogWindow EmoteLogWindow { get; private set; }
    public CombinedWindow CombinedWindow { get; private set; }
    public ChatboxService Chatbox { get; private set; }
    public XivimMoveService XivimMove { get; private set; } = null!;
    public EmojiTranslator Emoji { get; private set; } = null!;
    public ChatboxWindow ChatboxWindow { get; private set; }
    public ConversationWindowManager ConversationWindows { get; private set; }
    public PartyService PartyService { get; private set; }
    public RememberMeService RememberMe { get; private set; }
    public SelfTestService SelfTest { get; private set; } = null!;

    public CordiPlugin()
    {
        Plugin = this;
        ECommonsMain.Init(PluginInterface, this);
        PluginInterface.Create<Service>();
        LogService = new CordiLogService();
        Config = Cordi.Configuration.Configuration.Load(PluginInterface, LogService);

        _provider = ServiceRegistration.Build(
            this, Config, windowSystem, PluginInterface, CommandManager, ChatGui, Framework, ClientState);

        CacheRegistry = _provider.GetRequiredService<ICacheRegistry>();
        Characters = _provider.GetRequiredService<CharacterStore>();
        Players = _provider.GetRequiredService<PlayerRegistry>();
        Player.Registry = Players;
        LocalPlayer = _provider.GetRequiredService<LocalPlayerProvider>();

        PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigUI;
        PluginInterface.UiBuilder.OpenMainUi += ToggleConfigUI;
        Lodestone = _provider.GetRequiredService<LodestoneService>();
        Tomestone = _provider.GetRequiredService<TomestoneService>();
        GameBlacklist = _provider.GetRequiredService<GameBlacklistService>();
        Webhook = _provider.GetRequiredService<DiscordWebhookService>();
        AdvertisementFilterService = _provider.GetRequiredService<AdvertisementFilterService>();
        Discord = _provider.GetRequiredService<Cordi.Services.Discord.Send.DiscordSender>();
        Screenshot = _provider.GetRequiredService<ScreenshotService>();
        SlashCommandService = _provider.GetRequiredService<DiscordSlashCommandService>();
        EmbedFactory = _provider.GetRequiredService<DiscordEmbedFactory>();

        NotificationManager = _provider.GetRequiredService<NotificationManager>();
        Updates = _provider.GetRequiredService<UpdateService>();
        Changelog = _provider.GetRequiredService<ChangelogService>();
        Audio = _provider.GetRequiredService<AudioService>();

        Visibility = _provider.GetRequiredService<VisibilityService>();
        EmoteLog = _provider.GetRequiredService<EmoteLogService>();
        Peeper = _provider.GetRequiredService<PeeperService>();
        HonorificBridge = _provider.GetRequiredService<HonorificBridge>();
        PartyService = _provider.GetRequiredService<PartyService>();
        RememberMe = _provider.GetRequiredService<RememberMeService>();
        SelfTest = _provider.GetRequiredService<SelfTestService>();
        ActivityManager = _provider.GetRequiredService<ActivityManager>();
        RichPresence = _provider.GetRequiredService<RichPresenceService>();
        EmoteTitles = _provider.GetRequiredService<EmoteTitleService>();

        DiscordConnection = _provider.GetRequiredService<DiscordConnection>();
        _botStatus = _provider.GetRequiredService<Cordi.Services.Discord.Connection.BotStatusNotifier>();
        DiscordDispatcher = _provider.GetRequiredService<DiscordEventPump>();
        DiscordDispatcher.Bind();
        PresenceWatcher = _provider.GetRequiredService<DiscordPresenceWatcher>();
        Channels = _provider.GetRequiredService<DiscordChannelProjection>();
        Channels.Bind();
        SlashCommandService.Bind();
        DiscordSetup = _provider.GetRequiredService<DiscordSetupService>();

        DiscordSendQueue = _provider.GetRequiredService<DiscordSendQueue>();
        DiscordSendQueue.Start();

        FrameworkScheduler = _provider.GetRequiredService<FrameworkScheduler>();

        Emoji = _provider.GetRequiredService<EmojiTranslator>();

        Chatbox = _provider.GetRequiredService<ChatboxService>();
        XivimMove = _provider.GetRequiredService<XivimMoveService>();

        Cordi.UI.Themes.UiTheme.GlobalAccent = Cordi.UI.Themes.UiTheme.ParseAccent(Config.Appearance.AccentColor);

        configWindow = _provider.GetRequiredService<ConfigWindow>();
        ChangelogWindow = _provider.GetRequiredService<ChangelogWindow>();
        PeeperWindow = _provider.GetRequiredService<PeeperWindow>();
        this.EmoteLogWindow = _provider.GetRequiredService<EmoteLogWindow>();
        CombinedWindow = _provider.GetRequiredService<CombinedWindow>();
        ChatboxWindow = _provider.GetRequiredService<ChatboxWindow>();

        windowSystem.AddWindow(configWindow);
        windowSystem.AddWindow(ChangelogWindow);
        windowSystem.AddWindow(_provider.GetRequiredService<XivimMoveWindow>());
        windowSystem.AddWindow(PeeperWindow);
        windowSystem.AddWindow(this.EmoteLogWindow);
        windowSystem.AddWindow(CombinedWindow);
        windowSystem.AddWindow(ChatboxWindow);

        ConversationWindows = _provider.GetRequiredService<ConversationWindowManager>();

        PluginInterface.UiBuilder.DisableGposeUiHide = true;
        PluginInterface.UiBuilder.DisableCutsceneUiHide = true;

        PluginInterface.UiBuilder.Draw += DrawUI;

        _chat = _provider.GetRequiredService<ChatMessenger>();

        this.commandManager = _provider.GetRequiredService<CordiCommandManager<CordiPlugin>>();

        LogService.Info("Plugin", "Cordi plugin loading");
        Updates.Check(UpdateService.RunningVersion);
        Changelog.Start(UpdateService.RunningVersion, () => ChangelogWindow.IsOpen = true);
        XivimMove.Start();
        LogService.ErrorLogged += OnErrorLogged;
        LogService.FireAndForget(Task.Run(Lodestone.InitializeAsync), "Lodestone", "Lodestone setup failed");
        LogService.FireAndForget(Task.Run(Cordi.Services.Chatbox.ChatboxContentParser.WarmItemNames), "Chatbox", "Item name lookup failed to load");
        LogService.FireAndForget(Task.Run(DiscordConnection.StartAsync), "Discord", "The bot could not be started");

        Framework.RunOnTick(() =>
        {
            if (Service.ClientState.IsLoggedIn) ApplyOpenOnLogin();
        }, TimeSpan.FromSeconds(1));

        Service.Chat.ChatMessageUnhandled += ChatOnChatMessage;
        Service.Chat.ChatMessage += ChatOnSuppressibleMessage;
        Service.ClientState.Login += OnLoginEvent;
        Service.ClientState.Logout += OnLogoutEvent;

        _router = _provider.GetRequiredService<ChatRouter>();

        UpdateCommandVisibility();

        FrameworkScheduler.Bind();
    }


    private void DrawUI()
    {

        windowSystem.Draw();
        NotificationManager.Draw();
    }

    private void OnErrorLogged(CordiLogEntry entry) =>
        NotificationManager.Add(Cordi.Configuration.PopupKind.ErrorsLogged, "Cordi", "Errors were logged",
            CordiNotificationType.Error, OpenLogs);

    private void OpenLogs()
    {
        IsLogsTabVisible = true;
        configWindow.Navigate(PageIds.Logs);
        configWindow.IsOpen = true;
    }

    public void ToggleConfigUi()
    {
        configWindow.IsOpen = !configWindow.IsOpen;
    }

    [Command("/cordi")]
    [HelpMessage("Opens the configuration window for Cordi. Use \"/cordi dm <Name@World>\" to open a direct message conversation.")]
    public void OpenConfigCommand(string command, string args)
    {
        var parts = (args ?? string.Empty).Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length > 0 && string.Equals(parts[0], "dm", StringComparison.OrdinalIgnoreCase))
        {
            OpenConversationCommand(parts.Length > 1 ? parts[1].Trim() : string.Empty);
            return;
        }

        configWindow.Toggle();
    }

    private void OpenConversationCommand(string target)
    {
        if (!Config.Chatbox.Enabled || !Config.Chatbox.Conversations.Enabled)
        {
            ChatGui.PrintError("[Cordi] Direct message conversations are disabled.");
            return;
        }

        var split = target.Split('@', 2);
        var name = split[0].Trim();
        var world = split.Length > 1 ? split[1].Trim() : string.Empty;

        if (name.Length == 0)
        {
            ChatGui.PrintError("[Cordi] Usage: /cordi dm <Name@World>");
            return;
        }

        if (Chatbox?.OpenConversationFor(name, world) == null)
            ChatGui.PrintError($"[Cordi] Could not open a conversation with {target}.");
    }

    [Command("/cordidebug")]
    [HelpMessage("Dumps all player characters in ObjectTable for debugging")]
    public unsafe void DebugCommand(string command, string args)
    {
        LogService.Info("Debug", "--- Player Characters in ObjectTable ---");
        foreach (var obj in Service.ObjectTable)
        {
            if (obj is not IPlayerCharacter player) continue;
            var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
            var renderFlags = character != null ? character->GameObject.RenderFlags : 0;
            var rawTargetId = character != null ? (ulong)character->TargetId : 0UL;
            LogService.Info("Debug", $"Player: {player.Name}@{player.HomeWorld.Value.Name}, GameObjectId: {player.GameObjectId:X}, TargetObjectId: {player.TargetObjectId:X}, RawTargetId: {rawTargetId:X}, ContentId: {(character != null ? character->ContentId : 0):X}, RenderFlags: {renderFlags}");
        }
        LogService.Info("Debug", "---------------------------------------");
        Visibility.DumpDebugInfo();
    }


    public void ToggleConfigUI() => configWindow.Toggle();

    public void UpdateCommandVisibility()
    {
        ToggleCommand("/cordiel", Config.EmoteLog.WindowEnabled, "Toggles the Emote Log Window", () => EmoteLogWindow.Toggle());
        ToggleCommand("/cordichat", Config.Chatbox.Enabled, "Toggles the Chatbox Window", () => ChatboxWindow.Toggle());
        ToggleCommand("/cordipeeper", Config.Peeper.WindowEnabled, "Toggles the Cordi Peeper Window", () => PeeperWindow.Toggle());

        if (!ToggleCommand("/cordicombo", Config.CombinedWindow.Enabled, "Toggles the Combined Emote Log & Peeper Window", () => CombinedWindow.Toggle()))
            CombinedWindow.IsOpen = false;
    }

    private bool ToggleCommand(string command, bool enabled, string help, Action toggle)
    {
        var registered = CommandManager.Commands.ContainsKey(command);

        if (enabled && !registered)
            CommandManager.AddHandler(command, new CommandInfo((_, _) => toggle()) { HelpMessage = help });
        else if (!enabled && registered)
            CommandManager.RemoveHandler(command);

        return enabled;
    }

    public void OnFrameworkUpdate(IFramework framework)
    {
        Visibility?.OnFrameworkUpdate();
        Chatbox?.OnFrameworkUpdate();
        EmoteTitles?.OnFrameworkUpdate();
        _botStatus?.Update();
        if (Changelog.ShouldOpen()) ChangelogWindow.IsOpen = true;
        XivimMove.Update(DateTime.UtcNow, ChangelogWindow.IsOpen);
        Config.FlushPendingSave(DateTime.UtcNow);

        bool ctrl = Service.KeyState[0x11];
        bool shift = Service.KeyState[0x10];
        bool l = Service.KeyState[0x4C];
        bool comboPressed = ctrl && shift && l && configWindow.IsOpen;

        if (comboPressed && !_prevComboPressed)
        {
            IsLogsTabVisible = !IsLogsTabVisible;
            LogService.Info("Plugin", IsLogsTabVisible ? "Logs tab revealed" : "Logs tab hidden");
        }
        _prevComboPressed = comboPressed;
    }

    private void ApplyOpenOnLogin()
    {
        if (Config == null) return;

        if (Config.Peeper.OpenOnLogin) PeeperWindow.IsOpen = true;
        if (Config.EmoteLog.WindowOpenOnLogin) EmoteLogWindow.IsOpen = true;
        if (Config.CombinedWindow.Enabled && Config.CombinedWindow.OpenOnLogin) CombinedWindow.IsOpen = true;
        if (Config.Chatbox.Enabled && Config.Chatbox.OpenOnLogin) ChatboxWindow.IsOpen = true;
    }

    private void OnLoginEvent()
    {
        LogService.Info("Plugin", "Player logged in");
        ApplyOpenOnLogin();
    }
    private void OnLogoutEvent(int type, int code)
    {
        LogService.Info("Plugin", "Player logged out");
        EmoteTitles?.OnLogout();
        _chat.PartyFinder.Clear();
    }

    private void ChatOnChatMessage(Dalamud.Game.Chat.IChatMessage message) => HandleChatMessage(BuildChatMessage(message));

    private void ChatOnSuppressibleMessage(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        if (Chatbox == null || Config?.Chatbox is not { Enabled: true }) return;
        if (message.LogKind is not (XivChatType.TellIncoming or XivChatType.TellOutgoing)) return;

        var msg = BuildChatMessage(message);
        var (name, world) = ChatboxService.SenderOf(msg);

        if (!Chatbox.SuppressesGameLog(message.LogKind, name, world)) return;

        HandleChatMessage(msg);
        message.PreventOriginal();
    }

    private static ChatMessage BuildChatMessage(Dalamud.Game.Chat.IChatMessage message) => new()
    {
        ChatType = message.LogKind,
        Message = message.Message,
        Sender = message.Sender,
        SenderName = message.Sender.TextValue,
        SenderWorld = ""
    };

    private void HandleChatMessage(ChatMessage msg)
    {
        if (Config.MappingCache.ContainsKey(msg.ChatType))
        {
            LogService.Debug("ChatRouter", $"[{msg.ChatType}] {msg.SenderName}: {msg.Message.TextValue}");
        }
        if (Config.Chatbox.Enabled) Chatbox?.IngestGameMessage(msg);
        EmoteLog?.HandleCustomEmote(msg);

        if (msg.ChatType == XivChatType.TellIncoming)
            Service.Framework.RunOnTick(_chat.PartyFinder.Track, delayTicks: 1);

        if (msg.ChatType == XivChatType.RetainerSale) return;

        LogService.FireAndForget(_router.RouteAsync(msg, Discord), "ChatRouter", $"Failed to relay a {msg.ChatType} message to Discord");
    }

    #region IDisposable Support
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;

        PluginInterface.UiBuilder.Draw -= DrawUI;

        Service.PluginInterface.UiBuilder.OpenConfigUi -= this.ToggleConfigUI;
        Service.PluginInterface.UiBuilder.OpenMainUi -= this.ToggleConfigUI;

        Service.Chat.ChatMessageUnhandled -= ChatOnChatMessage;
        LogService.ErrorLogged -= OnErrorLogged;
        Service.Chat.ChatMessage -= ChatOnSuppressibleMessage;
        Service.ClientState.Login -= OnLoginEvent;
        Service.ClientState.Logout -= OnLogoutEvent;

        _provider?.DisposeAsync().AsTask().GetAwaiter().GetResult();

        try
        {
            this.Config?.Save();
        }
        catch (Exception ex)
        {
            LogService?.Error("Plugin", "Failed to save configuration during shutdown", ex);
        }
    }

    public void Dispose()
    {

        Dispose(true);
        ECommonsMain.Dispose();
        GC.SuppressFinalize(this);
    }
    #endregion
}


