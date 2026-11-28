using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Cordi.Services.Features;

public class ScreenshotService(CordiLogService log)
{
    private const string LogSource = "Screenshot";

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    public MemoryStream? CaptureGameWindow()
    {
        try
        {
            var hwnd = GetGameWindowHandle();
            if (hwnd == IntPtr.Zero)
            {
                log.Warning(LogSource, "Could not find the game window");
                return null;
            }

            if (!GetClientRect(hwnd, out var clientRect))
            {
                log.Warning(LogSource, "Failed to read the game window size");
                return null;
            }

            int width = clientRect.Right - clientRect.Left;
            int height = clientRect.Bottom - clientRect.Top;

            if (width <= 0 || height <= 0)
            {
                log.Warning(LogSource, $"Invalid window dimensions: {width}x{height}");
                return null;
            }

            var topLeft = new POINT { X = 0, Y = 0 };
            ClientToScreen(hwnd, ref topLeft);

            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(topLeft.X, topLeft.Y, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);

            var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            stream.Position = 0;

            log.Info(LogSource, $"Captured screenshot: {width}x{height}");
            return stream;
        }
        catch (Exception ex)
        {
            log.Error(LogSource, "Failed to capture the screenshot", ex);
            return null;
        }
    }

    private static IntPtr GetGameWindowHandle()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();

        if (process.MainWindowHandle != IntPtr.Zero)
            return process.MainWindowHandle;

        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return IntPtr.Zero;

        GetWindowThreadProcessId(foreground, out var pid);
        return pid == (uint)process.Id ? foreground : IntPtr.Zero;
    }
}
