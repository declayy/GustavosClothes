using System.Runtime.InteropServices;
using System.Windows.Interop;
using CodeWalker;
using CodeWalker.GameFiles;
using WinForms = System.Windows.Forms;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Embeds CodeWalker's CustomPedsForm into the WPF visual tree, on the SAME UI thread,
/// via Win32 SetParent.
///
/// Why this finally works (after many failed approaches):
///  - The form stays a TOP-LEVEL WinForms form (TopLevel=true). We never set TopLevel=false,
///    so WinForms never calls RecreateHandle() → the HWND value is stable → the DirectX
///    swapchain (created in the form's Load event) stays bound to a valid window.
///  - SetParent merely re-parents that same HWND into the WPF host; it does NOT recreate it.
///  - Everything runs on the WPF UI thread → no cross-thread input-queue attachment → no freeze.
///  - The host WPF window must NOT use AllowsTransparency (layered windows can't show child HWNDs).
/// </summary>
public class PedPreviewHost : HwndHost
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    private const int GWL_STYLE   = -16;
    private const int WS_CHILD    = 0x40000000;
    private const int WS_VISIBLE  = 0x10000000;
    private const int WS_POPUP    = unchecked((int)0x80000000);

    // Process-wide singleton: one form / DX device / render loop, reused across navigations.
    private static CustomPedsForm? s_form;

    private readonly GameFileCache? _sharedCache;
    private int _width = 1000, _height = 800;

    public static CustomPedsForm? FormInstance => s_form;
    public CustomPedsForm? Form => s_form;

    public PedPreviewHost(GameFileCache? sharedCache) => _sharedCache = sharedCache;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // Reuse the existing singleton form — just re-parent it into this host
        if (s_form is { IsDisposed: false })
        {
            var h = s_form.Handle;
            SetParent(h, hwndParent.Handle);
            MoveWindow(h, 0, 0, _width, _height, true);
            return new HandleRef(this, h);
        }

        CustomPedsForm.SharedCache = _sharedCache;

        // Create as a normal TOP-LEVEL form (do NOT set TopLevel=false → no handle recreation)
        s_form = new CustomPedsForm
        {
            FormBorderStyle = WinForms.FormBorderStyle.None,
            StartPosition   = WinForms.FormStartPosition.Manual,
            ShowInTaskbar   = false,
            Width           = _width,
            Height          = _height,
        };

        var handle = s_form.Handle; // stable handle

        // Re-parent into WPF host WITHOUT WinForms recreating the handle
        int style = GetWindowLong(handle, GWL_STYLE);
        style = (style & ~WS_POPUP) | WS_CHILD | WS_VISIBLE;
        SetWindowLong(handle, GWL_STYLE, style);
        SetParent(handle, hwndParent.Handle);
        MoveWindow(handle, 0, 0, _width, _height, true);

        s_form.Show(); // Load → Renderer.Init() binds swapchain to this stable child handle

        return new HandleRef(this, handle);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        // Keep the singleton form alive; just detach it from this host.
        try { if (s_form is { IsDisposed: false }) SetParent(s_form.Handle, IntPtr.Zero); }
        catch { }
    }

    /// <summary>
    /// Closes and disposes the singleton preview form (and its DirectX render loop).
    /// Must be called on application exit, otherwise the WinForms/DX render thread keeps
    /// the process alive after the WPF window closes ("preview/process stays open").
    /// </summary>
    public static void Shutdown()
    {
        var f = s_form;
        s_form = null;
        if (f is null || f.IsDisposed) return;
        try
        {
            if (f.InvokeRequired)
                f.Invoke(new Action(() => { try { f.Close(); f.Dispose(); } catch { } }));
            else { f.Close(); f.Dispose(); }
        }
        catch { }
    }

    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        _width = width; _height = height;
        if (s_form is { IsDisposed: false })
        {
            try { MoveWindow(s_form.Handle, 0, 0, width, height, true); } catch { }
        }
    }
}
