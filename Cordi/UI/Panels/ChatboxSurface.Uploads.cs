using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Cordi.Configuration;
using Cordi.Services.Chatbox;
using Cordi.UI.Themes;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private const string UploadDragLabel = "CordiChatboxUpload";
    private const string UploadUnmapped = "Images need a chat that is mapped to a Discord channel.";

    private sealed class PendingUpload
    {
        public required ChatboxUpload File { get; init; }
        public IDalamudTextureWrap? Preview;
        public volatile bool Removed;
    }

    private readonly List<PendingUpload> _uploads = new();
    private readonly ConcurrentQueue<(ChatboxChannelState Channel, ChatboxUpload File)> _loadedUploads = new();
    private int _pasteRunning;

    private string _meterInput = string.Empty;
    private int _meterLength;
    private int _meterParts;
    private int _meterUploads = -1;
    private long _meterReplySeq;
    private string _meterChannel = string.Empty;

    private void AddUpload(ChatboxChannelState channel, string fileName, byte[] bytes)
    {
        if (!Chatbox.CanUpload(channel))
        {
            Chatbox.PostSystemMessage(channel.Id, UploadUnmapped);
            return;
        }

        if (!ChatboxService.IsUploadFile(fileName))
        {
            Chatbox.PostSystemMessage(channel.Id, $"{fileName} is not a png, jpg, gif or webp image.");
            return;
        }

        if (bytes.Length == 0 || bytes.Length > ChatboxService.MaxUploadBytes)
        {
            Chatbox.PostSystemMessage(channel.Id, $"{fileName} is larger than Discord's 10 MB upload limit.");
            return;
        }

        if (_uploads.Count >= ChatboxService.MaxUploads)
        {
            Chatbox.PostSystemMessage(channel.Id, $"A message can carry up to {ChatboxService.MaxUploads} images.");
            return;
        }

        var pending = new PendingUpload { File = new ChatboxUpload(fileName, bytes) };
        _uploads.Add(pending);
        _focusInput = true;
        _silentFocus = true;

        _ = Chatbox.ImageCache.CreatePreviewAsync(bytes).ContinueWith(task =>
        {
            if (!task.IsCompletedSuccessfully || task.Result == null) return;

            pending.Preview = task.Result;
            if (pending.Removed && Interlocked.Exchange(ref pending.Preview, null) is { } late) late.Dispose();
        });
    }

    private void LoadUploadsFromPaths(ChatboxChannelState channel, IReadOnlyList<string> paths)
    {
        var log = _plugin.LogService;

        _ = Task.Run(async () =>
        {
            foreach (var path in paths)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;

                    var bytes = info.Length > ChatboxService.MaxUploadBytes
                        ? Array.Empty<byte>()
                        : await File.ReadAllBytesAsync(path).ConfigureAwait(false);

                    _loadedUploads.Enqueue((channel, new ChatboxUpload(info.Name, bytes)));
                }
                catch (Exception ex)
                {
                    log.Warning("Chatbox", $"Could not read {path}: {ex.Message}");
                }
            }
        });
    }

    private void PasteUploads(ChatboxChannelState channel)
    {
        if (Interlocked.Exchange(ref _pasteRunning, 1) == 1) return;

        _ = Task.Run(() =>
        {
            try
            {
                foreach (var upload in ChatboxClipboardImages.Read())
                    _loadedUploads.Enqueue((channel, upload));
            }
            finally
            {
                Interlocked.Exchange(ref _pasteRunning, 0);
            }
        });
    }

    private void DrainLoadedUploads()
    {
        while (_loadedUploads.TryDequeue(out var loaded))
            AddUpload(loaded.Channel, loaded.File.FileName, loaded.File.Bytes);
    }

    private void RemoveUpload(PendingUpload upload)
    {
        upload.Removed = true;
        Interlocked.Exchange(ref upload.Preview, null)?.Dispose();
        _uploads.Remove(upload);
    }

    private void ClearUploads()
    {
        foreach (var upload in _uploads.ToArray())
            RemoveUpload(upload);
    }

    private IReadOnlyList<ChatboxUpload>? TakeUploads()
    {
        if (_uploads.Count == 0) return null;

        var files = _uploads.Select(upload => upload.File).ToList();
        ClearUploads();

        return files;
    }

    private void DrawUploadButton(ChatboxChannelState channel, float spacing)
    {
        var allowed = Chatbox.CanUpload(channel);

        ImGui.SameLine(0, spacing);

        using (ImRaii.Disabled(!allowed))
        {
            if (_theme.IconButton("##chatbox-attach", FontAwesomeIcon.Paperclip))
            {
                ChatboxFilePicker.PickImages(paths => LoadUploadsFromPaths(channel, paths));
            }
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            _theme.Tooltip(allowed ? "Attach images. You can also paste or drop them here." : UploadUnmapped);
    }

    private void OfferUploadDrop()
    {
        if (!Chatbox.UploadsConnected || !Service.DragDrop.ServiceAvailable) return;

        Service.DragDrop.CreateImGuiSource(
            UploadDragLabel,
            manager => manager.Files.Any(ChatboxService.IsUploadFile),
            _ =>
            {
                ImGui.TextUnformatted("Drop to attach to your message");
                return true;
            });
    }

    private void AcceptUploadDrop(ChatboxChannelState channel)
    {
        if (!Chatbox.UploadsConnected || !Service.DragDrop.ServiceAvailable) return;
        if (!Service.DragDrop.CreateImGuiTarget(UploadDragLabel, out var files, out _)) return;

        LoadUploadsFromPaths(channel, files.Where(ChatboxService.IsUploadFile).ToList());
    }

    private void DrawUploadStrip()
    {
        var size = _theme.Scaled(UiTheme.UploadThumbSize);
        var gap = _theme.Gap(0.4f);
        var closeSize = _theme.Scaled(16f);
        var origin = ImGui.GetCursorScreenPos();
        PendingUpload? removed = null;

        for (var i = 0; i < _uploads.Count; i++)
        {
            var upload = _uploads[i];
            var min = origin + new Vector2(i * (size + gap), 0f);
            var max = min + new Vector2(size, size);

            _theme.Thumbnail(min, max, upload.Preview);

            if (ImGui.IsMouseHoveringRect(min, max))
                _theme.Tooltip($"{upload.File.FileName}, {upload.File.Bytes.Length / 1024f:0} KB");

            if (_theme.IconAction(
                    $"chatbox-upload-remove-{i}",
                    new Vector2(max.X - closeSize, min.Y),
                    FontAwesomeIcon.Times,
                    _theme.Accent,
                    "Remove",
                    closeSize,
                    closeSize))
                removed = upload;
        }

        if (removed != null) RemoveUpload(removed);

        ImGui.SetCursorScreenPos(new Vector2(origin.X, origin.Y + size + _theme.Gap(0.3f)));
    }

    private void DrawInputMeter(ChatboxChannelState channel, Vector2 inputMin, Vector2 inputMax)
    {
        var replySeq = _replyTarget?.Seq ?? 0;

        if (!string.Equals(_meterInput, _input, StringComparison.Ordinal)
            || _meterReplySeq != replySeq
            || _meterChannel != channel.Id
            || _meterUploads != _uploads.Count)
        {
            _meterInput = _input;
            _meterReplySeq = replySeq;
            _meterChannel = channel.Id;
            _meterUploads = _uploads.Count;

            var expanded = _fonts.Expand(_input);
            _meterLength = Chatbox.OutgoingLength(channel, expanded, _replyTarget);
            _meterParts = Chatbox.OutgoingParts(channel, expanded, _replyTarget, _uploads.Count);
        }

        const int limit = ChatboxConfig.MaxMessageLength;

        var length = _meterLength;
        if (_uploads.Count > 0)
            length += _uploads.Count * ChatboxService.UploadLinkLength + (length > 0 ? _uploads.Count : _uploads.Count - 1);

        var fraction = length / (float)limit;
        var color = fraction > 1f ? UiTheme.TileRed : fraction >= 0.85f ? UiTheme.TileAmber : _theme.Accent;

        var gap = _theme.Gap(0.2f);
        var height = _theme.Scaled(UiTheme.InputMeterHeight);
        var min = new Vector2(inputMin.X, inputMax.Y + gap);
        var max = new Vector2(inputMax.X, min.Y + height);

        _theme.Meter(min, max, fraction, color);

        if (_meterParts > 1) _theme.InputBadge(inputMin, inputMax, $"{_meterParts} parts", color);

        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, inputMax.Y));
        ImGui.Dummy(new Vector2(0f, gap * 2f + height));

        if (!ImGui.IsMouseHoveringRect(new Vector2(min.X, inputMax.Y), new Vector2(max.X, max.Y + gap))) return;

        var summary = $"{length} of {limit} characters";

        if (_uploads.Count > 0)
            summary += $"\nIncludes about {ChatboxService.UploadLinkLength} characters for each image link.";

        if (_meterParts > 1)
            summary += $"\nGoes out as {_meterParts} messages.";
        else if (length > limit)
            summary += "\nToo long for one message, so the end is cut off.";

        _theme.Tooltip(summary);
    }
}
