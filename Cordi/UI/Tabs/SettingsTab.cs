using System;
using System.Collections.Generic;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Core;
using Cordi.Services;
using Cordi.Services.Discord;
using Cordi.UI.Components;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Utility;

namespace Cordi.UI.Tabs;

public class SettingsTab : ConfigTabBase
{
    private string _botToken = string.Empty;
    private bool _botTokenInputActive = false;
    private float? _tempFontScale = null;
    private Vector3 _accentEdit;
    private bool _accentDirty;

    public override string Label => "Settings";

    public SettingsTab(CordiPlugin plugin, UiTheme theme) : base(plugin, theme)
    {
        _botToken = plugin.Config.Discord.BotToken ?? string.Empty;

        var accent = UiTheme.ParseAccent(plugin.Config.Appearance.AccentColor);
        _accentEdit = new Vector3(accent.X, accent.Y, accent.Z);
    }

    protected override IReadOnlyList<(string Label, Action Draw)> GetSubTabs()
    {
        return new (string, Action)[]
        {
            ("Discord", DrawDiscord),
            ("Audio", DrawAudio),
            ("Appearance", DrawAppearance),
            ("Font", DrawFont),
        };
    }

    private void DrawAudio()
    {
        var devices = AudioService.GetOutputDevices();
        var configured = plugin.Config.Audio.OutputDevice;
        bool deviceMissing = !plugin.Audio.IsConfiguredDeviceAvailable();

        var items = new List<DropdownItem>
        {
            new() { Key = string.Empty, Label = AudioService.DefaultDeviceLabel },
        };

        foreach (var device in devices)
            items.Add(new DropdownItem { Key = device.Guid.ToString(), Label = device.Description });

        Card.Draw(
            "audio-output",
            innerWidth =>
            {
                Row.Draw(
                    id: "audio-device",
                    icon: deviceMissing ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.VolumeUp,
                    iconColor: deviceMissing ? UiTheme.TileAmber : theme.Accent,
                    title: "Output device",
                    subtitle: deviceMissing
                        ? "Saved device not found, using the primary sound driver"
                        : "Used for every sound Cordi plays",
                    controlWidth: 260f,
                    drawControl: (pos, width) =>
                    {
                        ImGui.SetCursorScreenPos(pos);
                        theme.OptionPicker(
                            "audio-output-device",
                            configured == Guid.Empty ? string.Empty : configured.ToString(),
                            items,
                            key =>
                            {
                                plugin.Config.Audio.OutputDevice =
                                    Guid.TryParse(key, out var parsed) ? parsed : Guid.Empty;
                                plugin.Config.RequestSave();
                            },
                            width);
                    },
                    rowWidth: innerWidth);

                Row.Draw(
                    id: "audio-test",
                    icon: FontAwesomeIcon.Play,
                    iconColor: UiTheme.TileGreen,
                    title: "Test sound",
                    subtitle: "Plays the built-in alert through the selected device",
                    controlWidth: 140f,
                    drawControl: (pos, width) =>
                    {
                        float buttonHeight = theme.Scaled(32f);
                        ImGui.SetCursorScreenPos(new Vector2(pos.X, pos.Y + (theme.Scaled(UiTheme.ControlHeight) - buttonHeight) * 0.5f));

                        if (theme.SecondaryButton("Play", new Vector2(width, buttonHeight)))
                            plugin.Audio.Play(string.Empty, 1f);
                    },
                    rowWidth: innerWidth);
            },
            label: "Audio Output",
            drawTrailing: anchor => theme.HelpPill(
                "audio-help",
                anchor,
                "Cordi plays alert sounds through this device.\n" +
                "Individual volumes stay with each feature.\n" +
                "If the device is unplugged, playback falls back to the primary sound driver."));
    }

    private void DrawAppearance()
    {
        Card.Draw(
            "accent-settings",
            innerWidth =>
            {
                float swatch = theme.Scaled(UiTheme.AccentSwatchSize);
                float step = swatch + theme.Gap(0.8f);
                float presetsWidth = step * UiTheme.AccentPresets.Length - theme.Gap(0.8f);

                Row.Draw(
                    id: "accent-presets",
                    icon: FontAwesomeIcon.Palette,
                    iconColor: theme.Accent,
                    title: "Preset",
                    subtitle: "The accent used for highlights, toggles and selections",
                    controlWidth: presetsWidth / theme.Scaled(1f),
                    drawControl: (pos, width) =>
                    {
                        float top = pos.Y + (theme.Scaled(UiTheme.ControlHeight) - swatch) * 0.5f;

                        for (int i = 0; i < UiTheme.AccentPresets.Length; i++)
                        {
                            var (name, color) = UiTheme.AccentPresets[i];
                            var swatchPos = new Vector2(pos.X + step * i, top);

                            ImGui.SetCursorScreenPos(swatchPos);
                            if (ImGui.InvisibleButton($"##accent-{name}", new Vector2(swatch, swatch)))
                                ApplyAccent(color, true);

                            bool hovered = ImGui.IsItemHovered();
                            if (hovered)
                            {
                                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                                theme.Tooltip(name);
                            }

                            theme.AccentSwatch(swatchPos, swatch, color, IsSameAccent(color, UiTheme.GlobalAccent), hovered);
                        }
                    },
                    rowWidth: innerWidth);

                Row.Draw(
                    id: "accent-custom",
                    icon: FontAwesomeIcon.EyeDropper,
                    iconColor: theme.Accent,
                    title: "Custom Colour",
                    subtitle: UiTheme.ToAccentHex(UiTheme.GlobalAccent),
                    controlWidth: 190f,
                    drawControl: (pos, width) =>
                    {
                        float gap = theme.Gap(0.7f);
                        float swatchWidth = theme.Scaled(90f);
                        var edited = UiTheme.GlobalAccent;

                        if (theme.ColorSwatch("##accent-custom-swatch", pos, swatchWidth, ref edited))
                        {
                            ApplyAccent(edited, false);
                            _accentDirty = true;
                        }

                        if (_accentDirty && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
                        {
                            plugin.Config.Appearance.AccentColor = UiTheme.ToAccentHex(UiTheme.GlobalAccent);
                            plugin.Config.RequestSave();
                            _accentDirty = false;
                        }

                        ImGui.SetCursorScreenPos(new Vector2(pos.X + swatchWidth + gap, pos.Y));
                        if (theme.SecondaryButton("Reset##accent", new Vector2(width - swatchWidth - gap, theme.Scaled(UiTheme.ControlHeight))))
                            ApplyAccent(UiTheme.DefaultAccent, true);
                    },
                    rowWidth: innerWidth);
            },
            label: "Accent Colour");
    }

    private void ApplyAccent(Vector4 color, bool save)
    {
        UiTheme.GlobalAccent = new Vector4(color.X, color.Y, color.Z, 1f);
        _accentEdit = new Vector3(color.X, color.Y, color.Z);

        if (!save)
            return;

        plugin.Config.Appearance.AccentColor = UiTheme.ToAccentHex(UiTheme.GlobalAccent);
        plugin.Config.RequestSave();
        _accentDirty = false;
    }

    private static bool IsSameAccent(Vector4 a, Vector4 b)
        => MathF.Abs(a.X - b.X) < 0.004f && MathF.Abs(a.Y - b.Y) < 0.004f && MathF.Abs(a.Z - b.Z) < 0.004f;

    private void DrawDiscord()
    {
        var setup = plugin.DiscordSetup;

        Card.Draw(
            "bot-token-settings",
            innerWidth =>
            {
                Row.Draw(
                    id: "create-bot",
                    icon: FontAwesomeIcon.Robot,
                    iconColor: theme.Accent,
                    title: "Create a bot",
                    subtitle: "New Application, open Bot, click Reset Token and copy the token",
                    controlWidth: 140f,
                    drawControl: (pos, width) => DrawSetupButton("Open Portal##portal", pos, width,
                        () => Util.OpenLink(DiscordSetupService.PortalUrl)),
                    rowWidth: innerWidth);

                bool hasToken = !string.IsNullOrWhiteSpace(plugin.Config.Discord.BotToken);

                Row.Draw(
                    id: "bot-token",
                    icon: hasToken ? FontAwesomeIcon.Key : FontAwesomeIcon.ExclamationTriangle,
                    iconColor: hasToken ? UiTheme.TileGreen : UiTheme.TileAmber,
                    title: "Bot Token",
                    subtitle: hasToken ? "Saved, used to connect to Discord" : "Paste it here and click Connect",
                    controlWidth: 380f,
                    drawControl: (pos, width) =>
                    {
                        float gap = theme.Gap(0.7f);
                        float buttonWidth = theme.Scaled(84f);
                        float height = theme.Scaled(UiTheme.ControlHeight);
                        float tokenWidth = width - buttonWidth - gap;

                        var flags = _botTokenInputActive ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password;
                        theme.TextInput("##bot-token-input", pos, tokenWidth, ref _botToken, 256, "Paste your bot token", flags);
                        _botTokenInputActive = ImGui.IsItemActive();

                        ImGui.SetCursorScreenPos(new Vector2(pos.X + tokenWidth + gap, pos.Y));
                        if (setup.IsRunning)
                        {
                            if (theme.SecondaryButton("Cancel##bot-token", new Vector2(buttonWidth, height)))
                                setup.Cancel();
                        }
                        else
                        {
                            using (ImRaii.Disabled(string.IsNullOrWhiteSpace(_botToken)))
                            {
                                if (theme.PrimaryButton("Connect##bot-token", new Vector2(buttonWidth, height)))
                                    setup.Start(_botToken);
                            }
                        }
                        theme.HoverHandIfItem();
                    },
                    rowWidth: innerWidth);
            },
            label: "Bot Token",
            drawTrailing: anchor => theme.HelpPill(
                "bot-token-help",
                anchor,
                "Paste the token and click Connect. Cordi turns on the intents,\n" +
                "adds the bot to your server, creates #cordi and tests everything.\n" +
                "The token is stored in your local Cordi config and never leaves your machine."));

        if (setup.HasStarted)
            DrawSetupCard(setup);

        DrawTargetUserCard();
    }

    private void DrawSetupCard(DiscordSetupService setup)
    {
        Card.Draw(
            "discord-setup",
            innerWidth =>
            {
                foreach (var step in setup.Steps)
                {
                    var action = StepAction(setup, step);
                    var (icon, color) = StepIcon(step.State);

                    Row.Draw(
                        id: $"setup-{step.Title}",
                        icon: icon,
                        iconColor: color,
                        title: step.Title,
                        subtitle: step.Detail.Length > 0 ? step.Detail : step.Hint,
                        controlWidth: action is null ? 0f : 140f,
                        drawControl: action is not { } run ? null : (pos, width) =>
                            DrawSetupButton($"{run.Label}##setup-{step.Title}", pos, width, run.Invoke),
                        rowWidth: innerWidth);
                }
            },
            label: setup.IsReady ? "Cordi ready" : "Setup");
    }

    private void DrawSetupButton(string label, Vector2 pos, float width, Action onClick)
    {
        ImGui.SetCursorScreenPos(pos);
        if (theme.SecondaryButton(label, new Vector2(width, theme.Scaled(UiTheme.ControlHeight))))
            onClick();
        theme.HoverHandIfItem();
    }

    private static (string Label, Action Invoke)? StepAction(DiscordSetupService setup, SetupStep step) => step.State switch
    {
        SetupStepState.Failed when step == setup.Token => ("Open Portal", () => Util.OpenLink(DiscordSetupService.PortalUrl)),
        SetupStepState.Failed when step == setup.Intents || step == setup.Connect => ("Bot Page", () => Util.OpenLink(setup.BotPageUrl)),
        SetupStepState.Waiting or SetupStepState.Failed when step == setup.Invite || step == setup.Test => ("Invite", setup.OpenInvite),
        SetupStepState.Waiting when step == setup.Owner && setup.SuggestedOwner is not null => ("Use this account", setup.AcceptOwner),
        _ => null,
    };

    private (FontAwesomeIcon Icon, Vector4 Color) StepIcon(SetupStepState state) => state switch
    {
        SetupStepState.Done => (FontAwesomeIcon.CheckCircle, UiTheme.TileGreen),
        SetupStepState.Failed => (FontAwesomeIcon.TimesCircle, UiTheme.TileRed),
        SetupStepState.Waiting => (FontAwesomeIcon.HourglassHalf, UiTheme.TileAmber),
        SetupStepState.Running => (FontAwesomeIcon.Spinner, theme.Accent),
        _ => (FontAwesomeIcon.Circle, UiTheme.ColorOffline),
    };

    private void DrawTargetUserCard()
    {
        var config = plugin.Config.ActivityConfig;
        bool hasTarget = config.TargetUserId != 0;

        Card.Draw(
            "discord-presence",
            innerWidth => Row.Draw(
                id: "target-user-id",
                icon: hasTarget ? FontAwesomeIcon.UserCheck : FontAwesomeIcon.ExclamationTriangle,
                iconColor: hasTarget ? UiTheme.TileGreen : UiTheme.TileAmber,
                title: "Target User ID",
                subtitle: hasTarget
                    ? "Used for activity titles and for chatbox mentions of you"
                    : "Not set, Discord driven activity types stay idle and mentions of you are missed",
                controlWidth: 220f,
                drawControl: (pos, width) =>
                {
                    string value = hasTarget ? config.TargetUserId.ToString() : string.Empty;

                    if (theme.TextInput("##target-user-id", pos, width, ref value, 20, "000000000000000000"))
                    {
                        if (string.IsNullOrWhiteSpace(value))
                        {
                            config.TargetUserId = 0;
                            plugin.Config.RequestSave();
                        }
                        else if (ulong.TryParse(value, out var parsed))
                        {
                            config.TargetUserId = parsed;
                            plugin.Config.RequestSave();
                        }
                    }
                },
                rowWidth: innerWidth),
            label: "Presence",
            drawTrailing: anchor => theme.HelpPill(
                "target-user-help",
                anchor,
                "Enable Developer Mode in Discord, right click your account\n" +
                "and choose Copy User ID.\n" +
                "Cordi watches this account to turn its Discord activity into an in game title,\n" +
                "and uses the same ID to spot chatbox mentions of you."));
    }

    private void DrawFont()
    {
        var fontConfig = plugin.Config.Font;

        Card.Draw(
            "font-settings",
            innerWidth =>
            {
                Row.Draw(
                    id: "font-scale",
                    icon: FontAwesomeIcon.TextHeight,
                    iconColor: theme.Accent,
                    title: "Font Size",
                    subtitle: "Scale multiplier for every Cordi window, applied when you let go",
                    controlWidth: 260f,
                    drawControl: (pos, width) =>
                    {
                        float scale = _tempFontScale ?? fontConfig.GlobalScale;
                        if (theme.SliderControl("##font-scale", pos, width, ref scale, 0.7f, 2.0f, 0.05f, 2, "x"))
                            _tempFontScale = scale;

                        if (_tempFontScale is not { } pending || ImGui.IsMouseDown(ImGuiMouseButton.Left))
                            return;

                        fontConfig.GlobalScale = pending;
                        UiTheme.GlobalFontScale = pending;
                        _tempFontScale = null;
                        plugin.Config.RequestSave();
                    },
                    rowWidth: innerWidth);

                DrawButtonRow(
                    "font-reset",
                    FontAwesomeIcon.Undo,
                    UiTheme.TileAmber,
                    "Reset to Defaults",
                    "Font size back to 1.00x",
                    "Reset",
                    innerWidth,
                    () =>
                    {
                        _tempFontScale = null;
                        fontConfig.GlobalScale = 1.0f;
                        UiTheme.GlobalFontScale = 1.0f;
                        plugin.Config.RequestSave();
                    });
            },
            label: "Font");
    }
}
