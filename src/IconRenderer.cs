using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ArctisBatteryTray;

// Draws a Windows 11-style battery tray icon for the headset: a horizontal battery outline
// with a fill proportional to the charge. Monochrome in the taskbar's theme color
// (white on a dark taskbar, black on a light one); the fill turns red below 20%.
// Charging adds a lightning bolt cut out of the battery, like the system icon.
// Offline / no dongle: a dimmed, empty battery.
// A small headphones glyph is laid over the battery's top-left corner.
internal sealed class IconRenderer : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private const int SM_CXSMICON = 49;
    private const int LowThreshold = 20;

    private static readonly Color LowColor = Color.FromArgb(232, 17, 35);

    private IntPtr _lastHandle = IntPtr.Zero;
    private bool _disposed;

    // Builds an icon for the given status. Returns an Icon ready to assign to a NotifyIcon.
    // Always releases the previous icon's handle (DestroyIcon), otherwise it leaks a GDI object.
    public Icon Build(HeadsetStatus status)
    {
        using var bmp = Render(status, TrayIconSize(), TaskbarIsLight());

        var handle = bmp.GetHicon();
        var icon = Icon.FromHandle(handle);

        // Release the previous handle only after the new one exists (NotifyIcon still uses it until swapped).
        if (_lastHandle != IntPtr.Zero)
            DestroyIcon(_lastHandle);
        _lastHandle = handle;

        return icon;
    }

    // Tray icons are small icons: 16 px at 100% scaling, 20 at 125%, 24 at 150%, 32 at 200%.
    // Drawing at the exact size keeps the 1-px outline sharp instead of letting Windows rescale it.
    private static int TrayIconSize()
    {
        int s = GetSystemMetrics(SM_CXSMICON);
        return s is >= 16 and <= 64 ? s : 16;
    }

    // The tray follows the *system* theme (taskbar), not the apps theme.
    internal static bool TaskbarIsLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
        }
        catch
        {
            return false;
        }
    }

    internal static Bitmap Render(HeadsetStatus status, int size, bool lightTaskbar)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);

        bool offline = status.State is ChargingState.DongleNotFound or ChargingState.HeadsetOffline;
        Color fg = lightTaskbar ? Color.FromArgb(28, 28, 28) : Color.White;
        if (offline)
            fg = Color.FromArgb(lightTaskbar ? 110 : 120, fg);

        // Everything is laid out on a 16-unit grid and snapped to whole pixels.
        float u = size / 16f;
        int P(float units) => (int)MathF.Round(units * u);
        int t = Math.Max(1, P(1));                       // outline thickness

        // Battery body (outer bounds) and the terminal nub on the right.
        int bx = 0, by = P(4), bw = P(14), bh = P(8);
        int nubW = Math.Max(1, P(1.5f));
        int nubH = Math.Max(2, P(3.5f));
        if ((bh - nubH) % 2 != 0) nubH++;                // keep the nub centered on the pixel grid
        int nubY = by + (bh - nubH) / 2;

        using (var fgBrush = new SolidBrush(fg))
        {
            g.SmoothingMode = SmoothingMode.None;
            FillFrame(g, fgBrush, bx, by, bw, bh, t);
            g.FillRectangle(fgBrush, bx + bw, nubY, nubW, nubH);
        }

        // Charge fill, inset one gap from the outline.
        if (!offline && status.BatteryPercent is int pct)
        {
            int gap = Math.Max(1, P(1));
            int fx = bx + t + gap, fy = by + t + gap;
            int fwMax = bw - 2 * (t + gap), fh = bh - 2 * (t + gap);
            int fw = (int)MathF.Round(fwMax * Math.Clamp(pct, 0, 100) / 100f);
            if (pct > 0 && fw == 0) fw = 1;
            if (fw > 0 && fh > 0)
            {
                using var fill = new SolidBrush(pct < LowThreshold ? LowColor : fg);
                g.FillRectangle(fill, fx, fy, fw, fh);
            }
        }

        if (status.State == ChargingState.Charging)
            DrawBolt(g, u, by, bh, fg);

        // Headphones glyph laid over the battery's top-left corner.
        // Full-strength even when the battery is dimmed, so the icon is always recognizable.
        var glyphColor = Color.FromArgb(Math.Max((int)fg.A, 200), fg);
        using (var glyph = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var gg = Graphics.FromImage(glyph))
            {
                gg.Clear(Color.Transparent);
                DrawHeadphones(gg, u, t, glyphColor);
            }
            StampWithHalo(bmp, glyph, t);
        }

        return bmp;
    }

    // Clears every pixel of dst within `halo` px of the glyph (a cut-out outline, like the
    // charging bolt), then draws the glyph on top, so it stays readable over the battery lines.
    private static void StampWithHalo(Bitmap dst, Bitmap glyph, int halo)
    {
        int w = dst.Width, h = dst.Height;
        var cut = new bool[w, h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (glyph.GetPixel(x, y).A < 60) continue;
                for (int dy = -halo; dy <= halo; dy++)
                    for (int dx = -halo; dx <= halo; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 0 && ny >= 0 && nx < w && ny < h) cut[nx, ny] = true;
                    }
            }

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (cut[x, y]) dst.SetPixel(x, y, Color.Transparent);

        using var g = Graphics.FromImage(dst);
        g.DrawImageUnscaled(glyph, 0, 0);
    }

    // Headphones in a 7x5-unit box at the top-left: a headband arc ending in two ear cups.
    // Its bottom row lands on the battery's top edge (unit 4); the halo cuts only the outline
    // there, never the charge fill.
    private static void DrawHeadphones(Graphics g, float u, int t, Color c)
    {
        int P(float units) => (int)MathF.Round(units * u);
        int boxW = P(7), cupW = Math.Max(2, P(2.2f)), cupTop = P(2.2f), cupBottom = P(5);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        float half = t / 2f;
        using var pen = new Pen(c, t);
        // Headband: half-ellipse whose stroke's outer edge spans the box width and touches y 0.
        g.DrawArc(pen, half, half, boxW - t, (cupTop + 1 - half) * 2, 180, 180);

        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        using var brush = new SolidBrush(c);
        g.FillRectangle(brush, 0, cupTop, cupW, cupBottom - cupTop);
        g.FillRectangle(brush, boxW - cupW, cupTop, cupW, cupBottom - cupTop);
    }

    // Draws a rectangular outline of thickness t using filled rects (crisp at any size).
    private static void FillFrame(Graphics g, Brush b, int x, int y, int w, int h, int t)
    {
        g.FillRectangle(b, x, y, w, t);
        g.FillRectangle(b, x, y + h - t, w, t);
        // Side bars stop short of the top/bottom bars so semi-transparent corners don't double up.
        g.FillRectangle(b, x, y + t, t, h - 2 * t);
        g.FillRectangle(b, x + w - t, y + t, t, h - 2 * t);
    }

    // Lightning bolt over the battery's center. A transparent halo is cut first so the bolt
    // stays readable on top of the outline and the fill, the way Windows draws it.
    private static void DrawBolt(Graphics g, float u, int by, int bh, Color fg)
    {
        float cx = 7f * u, cy = by + bh / 2f;
        PointF Pt(float x, float y) => new(cx + x * u, cy + y * u);
        var pts = new[]
        {
            Pt( 1.2f, -5.0f),
            Pt(-2.6f,  0.6f),
            Pt(-0.2f,  0.6f),
            Pt(-1.2f,  5.0f),
            Pt( 2.6f, -0.8f),
            Pt( 0.2f, -0.8f),
        };

        g.SmoothingMode = SmoothingMode.AntiAlias;
        var oldMode = g.CompositingMode;
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var halo = new Pen(Color.Transparent, Math.Max(1.5f, 2f * u)) { LineJoin = LineJoin.Round })
        using (var clear = new SolidBrush(Color.Transparent))
        {
            g.FillPolygon(clear, pts);
            g.DrawPolygon(halo, pts);
        }
        g.CompositingMode = oldMode;

        using var fill = new SolidBrush(Color.FromArgb(255, fg));
        g.FillPolygon(fill, pts);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_lastHandle != IntPtr.Zero)
        {
            DestroyIcon(_lastHandle);
            _lastHandle = IntPtr.Zero;
        }
    }
}
