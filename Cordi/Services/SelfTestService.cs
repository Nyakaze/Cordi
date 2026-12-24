using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Cordi.Configuration;
using Cordi.Domain;
using Cordi.Services.Activity;
using Cordi.Services.Chatbox;
using Cordi.Services.Discord.Connection;
using Cordi.Services.Discord.Projections;
using Cordi.Services.Features;
using Dalamud.Hooking;
using Dalamud.IoC;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using Lumina.Excel;

namespace Cordi.Services;

public enum SelfTestState
{
    Pass,
    Warn,
    Fail,
    Skip,
}

public sealed record SelfTestResult(string Group, string Name, SelfTestState State, string Detail);

public sealed class SelfTestService
{
    private readonly Configuration.Configuration _config;
    private readonly CharacterStore _characters;
    private readonly DiscordConnection _connection;
    private readonly DiscordChannelProjection _channels;
    private readonly Lazy<ChatboxService> _chatbox;
    private readonly EmoteLogService _emoteLog;
    private readonly GameBlacklistService _blacklist;
    private readonly RichPresenceService _richPresence;

    public SelfTestService(
        Configuration.Configuration config,
        CharacterStore characters,
        DiscordConnection connection,
        DiscordChannelProjection channels,
        Lazy<ChatboxService> chatbox,
        EmoteLogService emoteLog,
        GameBlacklistService blacklist,
        RichPresenceService richPresence)
    {
        _config = config;
        _characters = characters;
        _connection = connection;
        _channels = channels;
        _chatbox = chatbox;
        _emoteLog = emoteLog;
        _blacklist = blacklist;
        _richPresence = richPresence;
    }

    public IReadOnlyList<SelfTestResult> Results { get; private set; } = Array.Empty<SelfTestResult>();

    public DateTime? LastRun { get; private set; }

    public IReadOnlyList<SelfTestResult> Run()
    {
        var results = new List<SelfTestResult>();

        void Check(string group, string name, Func<(SelfTestState, string)> check)
        {
            try
            {
                var (state, detail) = check();
                results.Add(new SelfTestResult(group, name, state, detail));
            }
            catch (Exception ex)
            {
                results.Add(new SelfTestResult(group, name, SelfTestState.Fail, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        Check("Dalamud", "Plugin services", DalamudServices);

        Check("Game data", "Worlds", Sheet<Lumina.Excel.Sheets.World>);
        Check("Game data", "Jobs", Sheet<Lumina.Excel.Sheets.ClassJob>);
        Check("Game data", "Emotes", Sheet<Lumina.Excel.Sheets.Emote>);
        Check("Game data", "Text commands", Sheet<Lumina.Excel.Sheets.TextCommand>);

        Check("Storage", "characters.db", CharacterDatabase);
        Check("Storage", "chatbox.db", ChatboxDatabase);

        Check("Hooks", "ChatBox message sources", () => Hook(_chatbox.Value, "_sourceHook"));
        Check("Hooks", "ChatBox tell target", () => Hook(_chatbox.Value, "_tellTargetHook"));
        Check("Hooks", "ChatBox game chat log", () => Hook(_chatbox.Value, "_chatLogRefreshHook", optional: true));
        Check("Hooks", "Emote Log emotes", () => Hook(_emoteLog, "_hookEmote"));
        Check("Hooks", "Game blacklist", () => Hook(_blacklist, "_hook"));

        var loggedIn = Service.ClientState.IsLoggedIn;
        Check("Game memory", "Your character", () => loggedIn ? LocalPlayer() : LoginFirst());
        Check("Game memory", "Party list (Party Radar)", () => loggedIn ? Native(PartyList()) : LoginFirst());
        Check("Game memory", "Linkshells (ChatBox sending)", () => loggedIn ? Native(Linkshells()) : LoginFirst());
        Check("Game memory", "Tell history (Party Finder replies)", () => loggedIn ? Native(TellHistory()) : LoginFirst());
        Check("Game memory", "Camera (Peeper direction)", () => loggedIn ? Native(Camera()) : LoginFirst());

        Check("Plugins", "Honorific", () => Plugin("Honorific", "Activity titles in game"));
        Check("Plugins", "ExtraChat", () => Plugin("ExtraChat", "ExtraChat channels"));
        Check("Plugins", "Visibility", () => Plugin("Visibility", "Unhiding peepers and emoters"));
        Check("Plugins", "Disable command", DisableCommand);

        Check("Discord", "Connection", DiscordState);
        Check("Discord", "Mapped channels", MappedChannels);
        Check("Discord", "Rich Presence", RichPresence);

        Results = results;
        LastRun = DateTime.Now;
        return results;
    }

    private static (SelfTestState, string) DalamudServices()
    {
        var properties = typeof(Service).GetProperties(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(p => p.IsDefined(typeof(PluginServiceAttribute)))
            .ToList();

        var missing = properties.Where(p => p.GetValue(null) == null).Select(p => p.Name).ToList();

        return missing.Count == 0
            ? (SelfTestState.Pass, $"{properties.Count} services ready")
            : (SelfTestState.Fail, $"Missing: {string.Join(", ", missing)}");
    }

    private static (SelfTestState, string) Sheet<T>() where T : struct, IExcelRow<T>
    {
        var sheet = Service.DataManager.GetExcelSheet<T>();

        return sheet is { Count: > 0 }
            ? (SelfTestState.Pass, $"{sheet.Count} rows")
            : (SelfTestState.Fail, "Sheet could not be loaded");
    }

    private (SelfTestState, string) CharacterDatabase() => ConfigOffload.Characters
        ? (SelfTestState.Pass, $"{_characters.Records.Count()} characters")
        : (SelfTestState.Fail, "Not open, player data stays in Config.json this session");

    private (SelfTestState, string) ChatboxDatabase()
    {
        var chatbox = _chatbox.Value;
        if (!chatbox.Database.Available) return (SelfTestState.Fail, "Not open");

        var schema = chatbox.Database.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM meta WHERE key = 'schema';";
            return command.ExecuteScalar() as string;
        }, null, "self-test schema");

        var detail = $"Schema {schema ?? "?"}, {chatbox.Store.TotalCount():N0} messages, {chatbox.Database.FileSizeBytes() / 1024 / 1024} MB";

        return ConfigOffload.Conversations
            ? (SelfTestState.Pass, detail)
            : (SelfTestState.Warn, detail + ", conversations still in Config.json");
    }

    private static (SelfTestState, string) Hook(object owner, string field, bool optional = false)
    {
        var info = owner.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic);
        if (info == null) return (SelfTestState.Fail, $"{owner.GetType().Name}.{field} no longer exists, update the self-test");

        return info.GetValue(owner) switch
        {
            IDalamudHook { IsEnabled: true } => (SelfTestState.Pass, "Active"),
            IDalamudHook => (SelfTestState.Warn, "Created but not enabled"),
            null when optional => (SelfTestState.Skip, "Not needed yet"),
            _ => (SelfTestState.Fail, "Not created, the game signature may have changed"),
        };
    }

    private static (SelfTestState, string) LoginFirst() => (SelfTestState.Skip, "Log in to check");

    private static (SelfTestState, string) LocalPlayer()
    {
        var player = Service.ObjectTable.LocalPlayer;
        if (player == null) return (SelfTestState.Fail, "Logged in but no local player found");

        return (SelfTestState.Pass, $"{player.Name.TextValue}@{player.HomeWorld.Value.Name.ExtractText()}");
    }

    private static (SelfTestState, string) Native(bool found) => found
        ? (SelfTestState.Pass, "Found")
        : (SelfTestState.Fail, "Not found, the game layout may have changed");

    private static unsafe bool PartyList() => InfoProxyCrossRealm.Instance() != null;

    private static unsafe bool Linkshells() => InfoProxyLinkshell.Instance() != null;

    private static unsafe bool TellHistory() =>
        RaptureShellModule.MemberFunctionPointers.SetContextTellTarget != null
        && AcquaintanceModule.Instance() is var module && module != null
        && module->NumTellHistoryEntries <= module->TellHistory.Length;

    private static unsafe bool Camera() => CameraManager.Instance() != null;

    private static (SelfTestState, string) Plugin(string internalName, string usedFor)
    {
        var plugin = Service.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == internalName);

        return plugin switch
        {
            { IsLoaded: true } => (SelfTestState.Pass, "Loaded"),
            not null => (SelfTestState.Warn, $"Installed but not loaded. Needed for: {usedFor}"),
            _ => (SelfTestState.Skip, $"Not installed. Needed for: {usedFor}"),
        };
    }

    private (SelfTestState, string) RichPresence() => _richPresence.Status switch
    {
        RichPresenceStatus.Off => (SelfTestState.Skip, "Turned off"),
        RichPresenceStatus.LoggedOut => LoginFirst(),
        RichPresenceStatus.OtherPlugin => (SelfTestState.Warn, "Paused, the Discord Rich Presence plugin is running"),
        RichPresenceStatus.Connecting => (SelfTestState.Warn, "Not connected, Discord has to be running and not as administrator"),
        RichPresenceStatus.Hidden => (SelfTestState.Pass, "Connected, nothing is shown right now"),
        _ => (SelfTestState.Pass, "Shown on your profile"),
    };

    private static (SelfTestState, string) DisableCommand() =>
        Service.CommandManager.Commands.ContainsKey(Chatbox.XivimMoveService.DisablePluginCommand)
            ? (SelfTestState.Pass, "Found")
            : (SelfTestState.Warn, "Not found. Needed for: Moving from XIV Messenger");

    private (SelfTestState, string) DiscordState()
    {
        if (string.IsNullOrWhiteSpace(_config.Discord.BotToken)) return (SelfTestState.Skip, "No bot token set");
        if (!_connection.IsConnected) return (SelfTestState.Warn, _config.Discord.BotStarted ? "Not connected yet" : "Bot is stopped");

        var user = _connection.Session.CurrentUser?.Username ?? "bot";
        return _connection.Session.GuildId is { } guild
            ? (SelfTestState.Pass, $"Connected as {user} in server {guild}")
            : (SelfTestState.Warn, $"Connected as {user} but not in a server");
    }

    private (SelfTestState, string) MappedChannels()
    {
        if (!_connection.IsConnected) return (SelfTestState.Skip, "Needs a Discord connection");

        var ids = _config.Chat.Mappings.Select(m => (Label: m.GameChatType.ToString(), Id: m.DiscordChannelId))
            .Concat(_config.Chat.ExtraChatMappings.Select(m => (Label: $"ExtraChat {m.Key}", Id: m.Value.DiscordChannelId ?? string.Empty)))
            .Append((Label: "Default", Id: _config.Discord.DefaultChannelId))
            .Append((Label: "Peeper", Id: _config.Peeper.DiscordChannelId))
            .Append((Label: "Emote Log", Id: _config.EmoteLog.ChannelId))
            .Append((Label: "Party Radar", Id: _config.Party.DiscordChannelId))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Id))
            .ToList();

        if (ids.Count == 0) return (SelfTestState.Skip, "No channels set");

        var missing = ids.Where(entry => !ulong.TryParse(entry.Id, out var id) || _channels.Find(id) == null)
            .Select(entry => entry.Label)
            .ToList();

        return missing.Count == 0
            ? (SelfTestState.Pass, $"All {ids.Count} channels found")
            : (SelfTestState.Warn, $"{missing.Count} of {ids.Count} not found: {string.Join(", ", missing)}");
    }
}
