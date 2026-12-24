using System;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Interface;

namespace Cordi.UI.Tabs;

public partial class ChatboxTab
{
    private static readonly TimeSpan XivimScanLifetime = TimeSpan.FromSeconds(5);

    private DateTime xivimScanStamp = DateTime.MinValue;
    private int xivimLogCount;
    private string xivimFolder = string.Empty;
    private XivimImportResult? xivimShownResult;

    private void DrawConversationImportCard()
    {
        RefreshXivimScan();

        Card.Draw(
            "conversation-xivim",
            innerWidth =>
            {
                DrawInfoRow(
                    "conversation-xivim-status",
                    xivimLogCount > 0 ? FontAwesomeIcon.FolderOpen : FontAwesomeIcon.FolderMinus,
                    xivimLogCount > 0
                        ? $"{xivimLogCount} log file(s) found"
                        : "No XIVInstantMessenger logs found",
                    XivimStatusSubtitle(),
                    innerWidth);

                DrawToggleRow(
                    "conversation-xivim-auto",
                    FontAwesomeIcon.FileImport,
                    "Import when a conversation opens",
                    "The first time a conversation opens, Cordi looks for that person's XIVInstantMessenger log and pulls it in.",
                    innerWidth,
                    () => Ccfg.ImportXivimHistory,
                    SetXivimImportEnabled,
                    UiTheme.TileGreen);

                DrawTextRow(
                    "conversation-xivim-folder",
                    FontAwesomeIcon.Folder,
                    "Log folder",
                    "Leave this empty unless XIVInstantMessenger was pointed at a custom log folder.",
                    innerWidth,
                    () => Ccfg.XivimLogFolder,
                    SetXivimLogFolder,
                    260,
                    plugin.Chatbox.XivimLogs.DefaultFolder());

                if (xivimLogCount == 0 || plugin.Chatbox.XivimProgress != null)
                    return;

                DrawActionRow(
                    "conversation-xivim-run",
                    FontAwesomeIcon.Download,
                    UiTheme.TileBlue,
                    "Import everything now",
                    "Reads every log in the folder and adds the messages to the matching conversation. Running it twice changes nothing. A copy of the ChatBox database is made first.",
                    "Import",
                    innerWidth,
                    RunXivimImport);
            },
            "XIVInstantMessenger");
    }

    private string XivimStatusSubtitle()
    {
        if (plugin.Chatbox.XivimProgress is { } progress) return $"Reading {progress.Read} of {progress.Total} logs";
        if (plugin.Chatbox.LastXivimImport is { } result) return result.Summary;

        return xivimLogCount > 0
            ? $"Imported messages sit in front of Cordi's own history, behind \"Load older\". Reading from {xivimFolder}."
            : $"Nothing to import. Looked in {xivimFolder}.";
    }

    private void SetXivimImportEnabled(bool value)
    {
        Ccfg.ImportXivimHistory = value;
        Save();
    }

    private void SetXivimLogFolder(string value)
    {
        Ccfg.XivimLogFolder = value;
        xivimScanStamp = DateTime.MinValue;
        Save();
    }

    private void RunXivimImport() => _ = plugin.Chatbox.ImportAllXivimHistoryAsync();

    private void RefreshXivimScan()
    {
        if (!ReferenceEquals(xivimShownResult, plugin.Chatbox.LastXivimImport))
        {
            xivimShownResult = plugin.Chatbox.LastXivimImport;
            threadCacheStamp = DateTime.MinValue;
        }

        var now = DateTime.UtcNow;
        if (now - xivimScanStamp < XivimScanLifetime) return;

        xivimScanStamp = now;

        try
        {
            xivimFolder = plugin.Chatbox.XivimLogs.ResolveFolder();
            xivimLogCount = plugin.Chatbox.XivimLogs.FindLogFiles(out _).Count;
        }
        catch (Exception ex)
        {
            xivimLogCount = 0;
            plugin.LogService.Error("UI", "Failed to scan for XIVInstantMessenger logs.", ex);
        }
    }
}
