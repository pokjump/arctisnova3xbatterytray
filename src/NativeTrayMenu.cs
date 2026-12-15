using System.Runtime.InteropServices;

namespace ArctisBatteryTray;

// The tray's right-click menu as a real Win32 popup menu (TrackPopupMenuEx), the same kind the
// system's own tray icons use: Windows 11 rounded corners, native font and spacing, light or dark
// to match the taskbar, and placed against the taskbar edge instead of over it.
internal static class NativeTrayMenu
{
    internal readonly record struct Item(int Id, string? Text, bool Enabled = true, bool Checked = false)
    {
        public static Item Separator => new(0, null);
        public bool IsSeparator => Text is null;
    }

    // Shows the menu next to the cursor and blocks until it closes.
    // Returns the chosen item's Id, or 0 when the menu was dismissed.
    public static int Show(IntPtr owner, IReadOnlyList<Item> items, bool darkTheme)
    {
        ApplyTheme(owner, darkTheme);

        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return 0;
        try
        {
            foreach (var item in items)
            {
                if (item.IsSeparator)
                {
                    AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
                    continue;
                }
                uint flags = MF_STRING;
                if (!item.Enabled) flags |= MF_GRAYED;
                if (item.Checked) flags |= MF_CHECKED;
                AppendMenuW(menu, flags, (UIntPtr)(uint)item.Id, item.Text);
            }

            GetCursorPos(out var pt);
            var screen = Screen.FromPoint(new Point(pt.X, pt.Y));
            var bounds = screen.Bounds;
            var work = screen.WorkingArea;

            // Anchor the menu on the taskbar's edge: above a bottom taskbar, below a top one,
            // beside a left/right one -- the way the system tray's own menus open.
            uint flagsTpm = TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY | TPM_VERTICAL;
            int x = pt.X, y = pt.Y;
            if (work.Top > bounds.Top)                 // taskbar at the top
            {
                y = Math.Max(y, work.Top);
                flagsTpm |= TPM_TOPALIGN;
            }
            else                                       // bottom (default), left or right
            {
                y = Math.Min(y, work.Bottom);
                flagsTpm |= TPM_BOTTOMALIGN;
            }
            if (work.Left > bounds.Left) x = Math.Max(x, work.Left);
            if (work.Right < bounds.Right) x = Math.Min(x, work.Right);
            flagsTpm |= GetSystemMetrics(SM_MENUDROPALIGNMENT) != 0 ? TPM_RIGHTALIGN : TPM_LEFTALIGN;

            // Never cover the taskbar itself.
            var tpm = new TPMPARAMS { cbSize = Marshal.SizeOf<TPMPARAMS>(), rcExclude = TaskbarRect(bounds, work) };

            // Required so the menu closes when the user clicks elsewhere (documented
            // Shell_NotifyIcon pattern), followed by WM_NULL after it returns.
            SetForegroundWindow(owner);
            int id = TrackPopupMenuEx(menu, flagsTpm, x, y, owner, ref tpm);
            PostMessage(owner, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            return id;
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static RECT TaskbarRect(Rectangle bounds, Rectangle work)
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        if (SHAppBarMessage(ABM_GETTASKBARPOS, ref data) != IntPtr.Zero)
            return data.rc;

        // Fallback: the strip of the screen outside the working area.
        if (work.Bottom < bounds.Bottom) return new RECT(bounds.Left, work.Bottom, bounds.Right, bounds.Bottom);
        if (work.Top > bounds.Top) return new RECT(bounds.Left, bounds.Top, bounds.Right, work.Top);
        if (work.Left > bounds.Left) return new RECT(bounds.Left, bounds.Top, work.Left, bounds.Bottom);
        if (work.Right < bounds.Right) return new RECT(work.Right, bounds.Top, bounds.Right, bounds.Bottom);
        return default;
    }

    // Win32 popup menus only go dark through uxtheme's (undocumented but stable since 1903)
    // SetPreferredAppMode / FlushMenuThemes -- the same calls Explorer-style apps use.
    private static void ApplyTheme(IntPtr owner, bool dark)
    {
        try
        {
            SetPreferredAppMode(dark ? AppModeForceDark : AppModeForceLight);
            AllowDarkModeForWindow(owner, dark);
            FlushMenuThemes();
        }
        catch (Exception ex)
        {
            Logger.Debug($"NativeTrayMenu theme: {ex.Message}");
        }
    }

    private const uint MF_STRING = 0x0000, MF_GRAYED = 0x0001, MF_CHECKED = 0x0008, MF_SEPARATOR = 0x0800;
    private const uint TPM_LEFTALIGN = 0x0000, TPM_RIGHTALIGN = 0x0008, TPM_TOPALIGN = 0x0000, TPM_BOTTOMALIGN = 0x0020,
                       TPM_VERTICAL = 0x0040, TPM_NONOTIFY = 0x0080, TPM_RETURNCMD = 0x0100, TPM_RIGHTBUTTON = 0x0002;
    private const int SM_MENUDROPALIGNMENT = 40;
    private const uint WM_NULL = 0x0000;
    private const uint ABM_GETTASKBARPOS = 0x00000005;
    private const int AppModeForceDark = 2, AppModeForceLight = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public RECT(int l, int t, int r, int b) { Left = l; Top = t; Right = r; Bottom = b; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TPMPARAMS { public int cbSize; public RECT rcExclude; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr hMenu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr hMenu, uint flags, int x, int y, IntPtr hwnd, ref TPMPARAMS tpm);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);

    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#133")] private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();
}
