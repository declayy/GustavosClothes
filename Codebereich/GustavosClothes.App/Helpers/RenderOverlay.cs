using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CodeWalker;
using Point = System.Windows.Point;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Shared ownership + positioning for the single CodeWalker render window (a borderless top-level
/// form pinned over a WPF region — "airspace"). Only ONE page may drive it at a time, otherwise two
/// sync loops fight over Show/Hide every tick. A page claims it while visible and releases on unload;
/// the Anprobe page is the implicit default owner (Owner == null).
/// </summary>
public static class RenderOverlay
{
    /// <summary>The page currently driving the 3D form. null = the clothing Anprobe page.</summary>
    public static object? Owner;

    public static bool OwnedBy(object page) => Owner == null || ReferenceEquals(Owner, page);
    public static void Claim(object page) => Owner = page;
    public static void Release(object page) { if (ReferenceEquals(Owner, page)) Owner = null; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>
    /// Pin <paramref name="form"/> over <paramref name="host"/>. Hides it when the region isn't
    /// visible, the window is minimized, one of our modal dialogs is up, or another APP is in front
    /// (the topmost overlay would otherwise bleed over that app).
    /// </summary>
    public static void Sync(CustomPedsForm? form, FrameworkElement? host, Window? win)
    {
        if (form is not { IsDisposed: false } || host == null) return;
        try
        {
            var mainHwnd = win != null ? new WindowInteropHelper(win).Handle : IntPtr.Zero;
            bool onPage = host.IsVisible && host.ActualWidth > 10
                       && win != null && win.WindowState != WindowState.Minimized;
            if (!onPage) { if (form.Visible) form.Hide(); return; }

            var tl = host.PointToScreen(new Point(0, 0));
            var br = host.PointToScreen(new Point(host.ActualWidth, host.ActualHeight));
            int x = (int)tl.X, y = (int)tl.Y;
            int w = Math.Max(1, (int)(br.X - tl.X));
            int h = Math.Max(1, (int)(br.Y - tl.Y));

            bool modalOpen = mainHwnd != IntPtr.Zero && !IsWindowEnabled(mainHwnd);
            // Keep the ped visible even when the app loses focus — only hide it when a modal dialog is
            // open, or when a DIFFERENT app's foreground window actually OVERLAPS the ped's rectangle
            // (the airspace-bleed case). Tabbing to another monitor/window no longer makes it vanish.
            if (modalOpen || ForegroundAppOverlaps(mainHwnd, form, x, y, w, h))
            { if (form.Visible) form.Hide(); return; }

            if (!form.Visible) form.Show();
            if (form.Location.X != x || form.Location.Y != y)
                form.Location = new System.Drawing.Point(x, y);
            if (form.Width != w || form.Height != h)
                form.Size = new System.Drawing.Size(w, h);
        }
        catch { }
    }

    // True only when a DIFFERENT application's foreground window overlaps the ped rectangle — the one
    // case where the topmost overlay would bleed over another app. Any window of our own process (our
    // dialogs) never counts, so the ped never hides mid-action; and a foreground app that doesn't cover
    // the ped (another monitor, a small window elsewhere) leaves it visible.
    private static bool ForegroundAppOverlaps(IntPtr mainHwnd, CustomPedsForm form, int x, int y, int w, int h)
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == mainHwnd || fg == form.Handle) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;   // our own window
            if (!GetWindowRect(fg, out var r)) return true;         // unknown → hide to be safe
            return r.Left < x + w && r.Right > x && r.Top < y + h && r.Bottom > y;
        }
        catch { return false; }
    }
}
