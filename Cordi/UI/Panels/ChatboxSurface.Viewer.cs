using System;
using System.IO;
using Cordi.Services.Chatbox;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace Cordi.UI.Panels;

public sealed partial class ChatboxSurface
{
    private const string ImageViewerPopupId = "##chatbox-image-viewer";

    private string? _viewerUrl;
    private string _viewerLink = string.Empty;
    private bool _viewerRequested;

    private void OpenImageViewer(string imageUrl, string link)
    {
        _viewerUrl = imageUrl;
        _viewerLink = link;
        _viewerRequested = true;
    }

    private void DrawImageViewer()
    {
        if (_viewerUrl == null) return;

        if (_viewerRequested)
        {
            _viewerRequested = false;
            ImGui.OpenPopup(ImageViewerPopupId);
        }

        var url = _viewerUrl;
        var texture = Chatbox.ImageCache.Get(url);

        var open = _theme.ImageViewer(ImageViewerPopupId, texture, ViewerFileName(url), width =>
        {
            var spacing = _theme.Gap(0.4f);
            var buttons = IconButtonWidth(FontAwesomeIcon.ExternalLinkAlt)
                          + IconButtonWidth(FontAwesomeIcon.Link)
                          + IconButtonWidth(FontAwesomeIcon.Download)
                          + spacing * 2f;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, width - buttons));

            if (_theme.IconButton("##viewer-open", FontAwesomeIcon.ExternalLinkAlt, "Open in browser")) OpenLink(_viewerLink);

            ImGui.SameLine(0, spacing);
            if (_theme.IconButton("##viewer-copy", FontAwesomeIcon.Link, "Copy link")) ImGui.SetClipboardText(_viewerLink);

            ImGui.SameLine(0, spacing);
            if (_theme.IconButton("##viewer-save", FontAwesomeIcon.Download, "Save image")) SaveViewerImage(url);
        });

        if (!open && !ImGui.IsPopupOpen(ImageViewerPopupId)) _viewerUrl = null;
    }

    private void SaveViewerImage(string url)
    {
        var bytes = Chatbox.ImageCache.StoredBytes(url);

        if (bytes == null || bytes.Length == 0)
        {
            OpenLink(url);
            return;
        }

        ChatboxFilePicker.SaveImage(ViewerFileName(url), bytes);
    }

    private static string ViewerFileName(string url)
    {
        var name = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.AbsolutePath) : string.Empty;

        return string.IsNullOrWhiteSpace(name) ? "image.png" : name;
    }
}
