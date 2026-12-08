using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WeChatOllamaAutoReply;

public sealed partial class VisualWeChatClient
{
    private bool _pilotWindowCapture;
    private Task<Bitmap?>? _windowCaptureTask;
    private DateTime _windowCaptureStarted;
    private string? _pilotCapturePath;

    private Bitmap? TryCaptureUncoveredWindow(IntPtr handle, Rectangle visibleBounds)
    {
        if (_windowCaptureTask is null)
        {
            _windowCaptureStarted = DateTime.UtcNow;
            _windowCaptureTask = Task.Run(() => RenderWindow(handle, visibleBounds));
        }
        // PrintWindow is synchronous. A hung WeChat must not hang the polling loop.
        if (!_windowCaptureTask.Wait(150)) return null;
        var task = _windowCaptureTask;
        _windowCaptureTask = null;
        var result = task.GetAwaiter().GetResult();
        if (result is not null && (result.Size != visibleBounds.Size || DateTime.UtcNow - _windowCaptureStarted > TimeSpan.FromMilliseconds(450)))
        {
            result.Dispose();
            return null;
        }
        return result;
    }

    private static Bitmap? RenderWindow(IntPtr handle, Rectangle visibleBounds)
    {
        try
        {
            if (!GetWindowRect(handle, out var rect)) return null;
            var fullBounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            if (fullBounds.Width <= 0 || fullBounds.Height <= 0 || fullBounds.Width > 4096 || fullBounds.Height > 4096) return null;
            var crop = new Rectangle(visibleBounds.Left - fullBounds.Left, visibleBounds.Top - fullBounds.Top,
                visibleBounds.Width, visibleBounds.Height);
            if (!new Rectangle(Point.Empty, fullBounds.Size).Contains(crop)) return null;
            using var full = new Bitmap(fullBounds.Width, fullBounds.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(full))
            {
                var hdc = graphics.GetHdc();
                try { if (!PrintWindow(handle, hdc, 2)) return null; }
                finally { graphics.ReleaseHdc(hdc); }
            }
            var result = full.Clone(crop, PixelFormat.Format24bppRgb);
            var min = 255;
            var max = 0;
            for (var y = 30; y < result.Height; y += 37)
                for (var x = 20; x < result.Width; x += 31)
                {
                    var color = result.GetPixel(x, y);
                    var value = (color.R + color.G + color.B) / 3;
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                }
            if (max - min >= 30) return result;
            result.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException) { return null; }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
}
