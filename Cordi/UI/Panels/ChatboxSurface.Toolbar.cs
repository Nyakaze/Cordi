using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Cordi.Configuration;
using Cordi.Domain;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private (long Seq, Vector2 Min, Vector2 Max) _toolbarShown;
    private (long Seq, Vector2 Min, Vector2 Max) _toolbarDrawn;

    private void DrawHoverToolbar(ChatboxMessage message, Vector2 rowMin, Vector2 rowMax)
    {
        var saved = ImGui.GetCursorScreenPos();
        var size = _theme.Scaled(UiTheme.HoverToolbarButtonSize);
        var spacing = _theme.Gap(0.2f);
        var pad = _theme.Gap(0.2f);

        var (name, world) = Counterpart(message);
        var replyType = ReplyChatType(message);
        var canReply = replyType != XivChatType.None
                       && (!ChatTypes.IsTell(replyType) || name.Length > 0);
        var canOpenDm = Chatbox.CanOpenConversationWith(name, world);
        var canTranslate = ManualTranslationReady(message);

        var count = 2;
        if (canReply) count++;
        if (canOpenDm) count++;
        if (canTranslate) count++;

        var width = count * size + (count - 1) * spacing + 2f * pad;

        var height = size + 2f * pad;
        var top = MathF.Max(MathF.Min(rowMin.Y, rowMax.Y - height), ImGui.GetWindowPos().Y);
        var panelMin = new Vector2(rowMax.X - width, top);
        var panelMax = new Vector2(rowMax.X, top + height);
        _toolbarDrawn = (message.Seq, panelMin, panelMax);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(panelMin, panelMax, ImGui.GetColorU32(_theme.PanelBg), _theme.Radius(0.7f));
        draw.AddRect(panelMin, panelMax, ImGui.GetColorU32(_theme.Border), _theme.Radius(0.7f));

        var cursor = panelMin + new Vector2(pad, pad);

        if (canReply)
        {
            var tooltip = ChatTypes.IsTell(replyType)
                ? $"Reply to {name}"
                : $"Reply in {ChatboxService.LabelFor(replyType)}";

            if (_theme.IconAction("chatbox-reply", cursor, FontAwesomeIcon.Reply, _theme.Accent, tooltip, size, size))
                ReplyTo(message, replyType);

            cursor.X += size + spacing;
        }

        if (canOpenDm)
        {
            var tooltip = Chatbox.ConversationsInOwnWindow
                ? $"Open the DM with {name} in a window"
                : $"Open the DM with {name} in the chatbox";

            if (_theme.IconAction(
                    "chatbox-open-dm", cursor, FontAwesomeIcon.CommentDots, _theme.Accent, tooltip, size, size))
                Chatbox.OpenConversationFor(name, world);

            cursor.X += size + spacing;
        }

        if (canTranslate)
        {
            var translated = message.HasTranslation;
            var tooltip = translated
                ? "Translate again - pick the language this message is written in"
                : "Translate this message";

            if (_theme.IconAction(
                    "chatbox-translate-message", cursor, FontAwesomeIcon.Language, _theme.Accent,
                    tooltip, size, size))
            {
                if (translated) OpenMessageLanguageMenu(message, cursor, cursor + new Vector2(size, size));
                else RequestTranslation(message);
            }

            cursor.X += size + spacing;
        }

        if (_theme.IconAction("chatbox-copy", cursor, FontAwesomeIcon.Copy, _theme.Accent, "Copy message", size, size))
            ImGui.SetClipboardText(message.RawContent);

        cursor.X += size + spacing;

        if (_theme.IconAction(
                "chatbox-copy-full", cursor, FontAwesomeIcon.FileAlt, _theme.Accent,
                "Copy with name, time and channel", size, size))
            ImGui.SetClipboardText(DescribeMessage(message));

        ImGui.SetCursorScreenPos(saved);
    }

    private static (string Name, string World) Counterpart(ChatboxMessage message)
    {
        if (message.TellTarget.Length > 0)
        {
            var at = message.TellTarget.IndexOf('@');

            return at > 0
                ? (message.TellTarget[..at], message.TellTarget[(at + 1)..])
                : (message.TellTarget, string.Empty);
        }

        return (message.AuthorName, message.AuthorWorld);
    }

    private static XivChatType ReplyChatType(ChatboxMessage message)
    {
        var type = message.GameChatType;

        if (ChatTypes.IsTell(type)) return XivChatType.TellOutgoing;

        if (type == XivChatType.CrossParty) type = XivChatType.Party;

        return ChatboxService.IsSendTargetAvailable(type) ? type : XivChatType.None;
    }

    private void ReplyTo(ChatboxMessage message, XivChatType type)
    {
        if (ChatTypes.IsTell(type))
        {
            var (name, world) = Counterpart(message);
            if (name.Length == 0) return;

            InsertText(world.Length > 0 ? $"/tell {name}@{world} " : $"/tell {name} ");
            _focusInput = true;
            return;
        }

        Config.LastSendChatType = type;
        _plugin.Config.RequestSave();
        _focusInput = true;
    }

    private string DescribeMessage(ChatboxMessage message)
    {
        var author = message.AuthorWorld.Length > 0
            ? $"{message.AuthorName}@{message.AuthorWorld}"
            : message.AuthorName;

        var channel = Chatbox.ChannelDisplayName(message.ChannelId);

        return author.Length > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"[{message.Timestamp:yyyy-MM-dd HH:mm:ss}] [{channel}] {author}: {message.RawContent}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"[{message.Timestamp:yyyy-MM-dd HH:mm:ss}] [{channel}] {message.RawContent}");
    }
}
