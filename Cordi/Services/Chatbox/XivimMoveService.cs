using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Cordi.Configuration;
using Cordi.Core;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;

namespace Cordi.Services.Chatbox;

public enum XivimMoveStep
{
    Hidden,
    Asking,
    Importing,
    Disabling,
    Finished,
    DisableFailed,
}

public sealed class XivimMoveService(
    Configuration.Configuration config,
    CordiLogService log,
    ChatboxService chatbox,
    UpdateService updates,
    Action<bool> showChatbox)
{
    public const string DisablePluginCommand = "/xldisableplugin";

    private const string PluginName = "Messenger";
    private const string DisplayName = "XIV Instant Messenger";

    private static readonly TimeSpan DisableTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(10);

    private static readonly ConditionFlag[] BusyConditions =
    [
        ConditionFlag.InCombat,
        ConditionFlag.BoundByDuty,
        ConditionFlag.BoundByDuty56,
        ConditionFlag.BoundByDuty95,
    ];

    private DateTime _nextCheck;
    private DateTime? _disableDeadline;
    private bool _openedByHand;

    public XivimMoveStep Step { get; private set; }

    public XivimImportResult? Result { get; private set; }

    public int Conversations { get; private set; }

    public bool Disabled { get; private set; }

    public bool LeftRunning { get; private set; }

    public bool TurnsOnChatbox => !config.Chatbox.Enabled || !Settings.Enabled;

    private ConversationSettings Settings => config.Chatbox.Conversations;

    private static bool MessengerLoaded =>
        Service.PluginInterface.InstalledPlugins.Any(plugin => plugin.InternalName == PluginName && plugin.IsLoaded);

    private static bool PlayerIsFree =>
        Service.ClientState.IsLoggedIn
        && !BusyConditions.Any(flag => Service.Condition[flag])
        && !CordiPlugin.CinematicActive;

    public void Start()
    {
        if (!updates.JustUpdated || Settings.XivimMoveAnswered) return;

        Settings.XivimMovePending = true;
        config.RequestSave();
    }

    public void Update(DateTime now, bool otherWindowOpen)
    {
        switch (Step)
        {
            case XivimMoveStep.Hidden when Settings.XivimMovePending && !otherWindowOpen && now >= _nextCheck:
                _nextCheck = now + CheckInterval;
                if (PlayerIsFree) AskIfRunning();
                break;

            case XivimMoveStep.Asking when !_openedByHand && !PlayerIsFree:
                Step = XivimMoveStep.Hidden;
                break;

            case XivimMoveStep.Disabling:
                _disableDeadline ??= now + DisableTimeout;

                if (!MessengerLoaded)
                {
                    Disabled = true;
                    Step = XivimMoveStep.Finished;
                }
                else if (now >= _disableDeadline)
                {
                    log.Warning("Chatbox", "XIVInstantMessenger is still loaded after asking Dalamud to disable it.");
                    Step = XivimMoveStep.DisableFailed;
                }

                break;
        }
    }

    public void OpenNow()
    {
        if (Step != XivimMoveStep.Hidden) return;

        _openedByHand = true;
        Ask();
    }

    private void AskIfRunning()
    {
        var alreadyImported = chatbox.Store.LowestSeq() < 0;

        if (!alreadyImported && MessengerLoaded)
        {
            _openedByHand = false;
            Ask();
            return;
        }

        if (!alreadyImported && Service.PluginInterface.InstalledPlugins.Any(plugin => plugin.InternalName == PluginName)) return;

        Settings.XivimMovePending = false;
        config.RequestSave();
    }

    private void Ask()
    {
        Conversations = chatbox.XivimLogs.FindLogFiles(out _)
            .Select(Path.GetFileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        Step = XivimMoveStep.Asking;
    }

    public async Task ImportAsync(bool disable)
    {
        if (Step != XivimMoveStep.Asking) return;

        Step = XivimMoveStep.Importing;

        var before = (Chatbox: config.Chatbox.Enabled, Conversations: Settings.Enabled);
        var turnedOn = disable && TurnsOnChatbox;
        if (turnedOn) SwitchChatbox(true, true);

        var result = await chatbox.ImportAllXivimHistoryAsync().ConfigureAwait(false);

        await Service.Framework.RunOnFrameworkThread(() =>
        {
            if (chatbox.Disposed) return;

            if (turnedOn && !result.Success) SwitchChatbox(before.Chatbox, before.Conversations);
            Finish(result, disable);
        }).ConfigureAwait(false);
    }

    private void SwitchChatbox(bool enabled, bool conversations)
    {
        config.Chatbox.Enabled = enabled;
        Settings.Enabled = conversations;
        config.Save();
        showChatbox(enabled);
        chatbox.RefreshConversationChannels();
    }

    private void Finish(XivimImportResult result, bool disable)
    {
        Result = result;
        LeftRunning = disable && !result.Success;
        Settings.XivimMovePending = false;
        Settings.XivimMoveAnswered = result.Success;
        Step = XivimMoveStep.Finished;
        config.Save();

        if (disable && result.Success) DisableMessenger();
    }

    private void DisableMessenger()
    {
        _disableDeadline = null;
        Step = Service.CommandManager.ProcessCommand($"{DisablePluginCommand} {PluginName}")
            ? XivimMoveStep.Disabling
            : XivimMoveStep.DisableFailed;
    }

    public void Dismiss()
    {
        if (Step is XivimMoveStep.Importing or XivimMoveStep.Disabling) return;

        if (Step == XivimMoveStep.Asking)
        {
            Settings.XivimMovePending = false;
            config.RequestSave();
        }

        Step = XivimMoveStep.Hidden;
    }

    public void DontAskAgain()
    {
        Settings.XivimMoveAnswered = true;
        Dismiss();
    }

    public static void OpenInstaller() =>
        Service.PluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.InstalledPlugins, DisplayName);
}
