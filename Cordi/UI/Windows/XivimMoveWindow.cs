using System;
using System.Numerics;
using Cordi.Core;
using Cordi.Services;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace Cordi.UI.Windows;

public sealed class XivimMoveWindow : Window
{
    private const float ContentWidth = 420f;

    private readonly XivimMoveService _move;
    private readonly ChatboxService _chatbox;
    private readonly CordiLogService _log;
    private readonly UiTheme _theme = new();
    private bool _shown;

    public XivimMoveWindow(XivimMoveService move, ChatboxService chatbox, CordiLogService log)
        : base("Move from XIV Messenger?###cordi-xivim-move", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
    {
        _move = move;
        _chatbox = chatbox;
        _log = log;
        RespectCloseHotkey = false;
    }

    public override void PreOpenCheck()
    {
        if (_shown && !IsOpen) _move.Dismiss();

        IsOpen = _shown = _move.Step != XivimMoveStep.Hidden;
        ShowCloseButton = _move.Step is not (XivimMoveStep.Importing or XivimMoveStep.Disabling);
    }

    public override bool DrawConditions() => !CordiPlugin.CinematicActive;

    public override void PreDraw()
    {
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f));
        _theme.PushWindow();
    }

    public override void PostDraw() => _theme.PopWindow();

    public override void Draw()
    {
        _theme.ApplyFontScale();

        switch (_move.Step)
        {
            case XivimMoveStep.Asking:
                DrawQuestion();
                break;
            case XivimMoveStep.Importing:
                Text(_chatbox.XivimProgress is { Total: > 0 } progress && progress.Read < progress.Total
                    ? $"Reading {progress.Read} of {progress.Total} logs"
                    : "Saving your messages");
                break;
            case XivimMoveStep.Disabling:
                Text(_move.Result!.Summary);
                Text("Disabling XIV Messenger…");
                break;
            case XivimMoveStep.Finished:
                Text(_move.Result!.Summary);
                if (_move.Disabled) Text("XIV Messenger is disabled.");
                if (_move.LeftRunning) Text("XIV Messenger was left on. You can import again in the ChatBox settings.");
                Buttons(("Close", _move.Dismiss));
                break;
            case XivimMoveStep.DisableFailed:
                Text(_move.Result!.Summary);
                Text("Dalamud couldn't disable XIV Messenger. Turn it off in the plugin installer.");
                Buttons(("Open installer", XivimMoveService.OpenInstaller), ("Close", _move.Dismiss));
                break;
        }
    }

    private void DrawQuestion()
    {
        Text($"Cordi can take over your tells. {_move.Conversations} conversation(s) found.");
        Text("Only the history is imported. A copy of the ChatBox database is made first, and XIV Messenger's files stay as they are.", _theme.MutedText);
        if (_move.TurnsOnChatbox)
            Text("“Import and disable” also turns on ChatBox.", _theme.MutedText);

        Buttons(("Import and disable", () => Import(disable: true)), ("Import only", () => Import(disable: false)));
        Buttons(("Not now", _move.Dismiss), ("Don't ask again", _move.DontAskAgain));
    }

    private void Import(bool disable) =>
        _log.FireAndForget(_move.ImportAsync(disable), "Chatbox", "Moving from XIV Messenger failed");

    private void Text(string text) => Text(text, _theme.Text);

    private void Text(string text, Vector4 color)
    {
        _theme.WrappedText(text, _theme.Scaled(ContentWidth), color);
        _theme.SpacerY(0.4f);
    }

    private void Buttons(params (string Label, Action Click)[] buttons)
    {
        var width = (_theme.Scaled(ContentWidth) - _theme.Gap() * (buttons.Length - 1)) / buttons.Length;
        var size = new Vector2(width, _theme.Scaled(UiTheme.ControlHeight));

        for (var i = 0; i < buttons.Length; i++)
        {
            if (i > 0) _theme.SameLineGap();
            if (_theme.SecondaryButton(buttons[i].Label, size)) buttons[i].Click();
        }
    }
}
