using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;

namespace GustavosClothes.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Catch unhandled exceptions from CodeWalker internals gracefully
        // WinForms thread exceptions (CodeWalker runs on WinForms)
        System.Windows.Forms.Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        System.Windows.Forms.Application.ThreadException += OnWinFormsThreadException;

        // WPF dispatcher exceptions
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        // Reclaim disk: the texture-optimiser cache grows with every large build.
        Helpers.CacheMaintenance.PruneInBackground();

        // Restore the persisted build list so the user's "Auf Build-Liste" additions survive a restart.
        Settings.AppState.LoadBuildList();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Persist any pending (coalesced) archive-manifest edits before we hard-exit below, or the
        // last metadata toggles made within the debounce window would be lost.
        try { Helpers.ArchiveService.Flush(); } catch { }

        // Tear down the 3D preview (CodeWalker form + DirectX render thread) so the process
        // actually exits instead of lingering in the background after the window closes.
        // The live form is owned by PreviewPage (PedPreviewHost was a superseded approach whose
        // Shutdown targeted a singleton that is never created — i.e. a silent no-op).
        try { Views.Pages.PreviewPage.ShutdownPreview(); } catch { }
        base.OnExit(e);
        // Guarantee termination even if a foreground render/native thread is still alive.
        try { Environment.Exit(e.ApplicationExitCode); } catch { }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Swallow known CodeWalker internal UI exceptions silently
        if (IsCodeWalkerInternal(e.Exception))
        {
            e.Handled = true;
            return;
        }

        // For everything else show a friendly message and continue
        MessageBox.Show(
            $"Ein unerwarteter Fehler ist aufgetreten:\n{e.Exception.Message}\n\nDetails findest du im Log (Einstellungen → Logs).",
            "GustavosClothes — Fehler",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnWinFormsThreadException(object sender, System.Threading.ThreadExceptionEventArgs e)
    {
        // Silently swallow CodeWalker internal crashes
        if (!IsCodeWalkerInternal(e.Exception))
        {
            MessageBox.Show($"Ein Fehler ist aufgetreten:\n{e.Exception.Message}\n\nDetails findest du im Log (Einstellungen → Logs).",
                "GustavosClothes — Fehler", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex && IsCodeWalkerInternal(ex))
            return;
    }

    private static bool IsCodeWalkerInternal(Exception ex)
    {
        LogCrash(ex); // always log so we can diagnose
        var stack = ex.StackTrace ?? string.Empty;
        return stack.Contains("CodeWalker.CustomPedsForm")
            || stack.Contains("CodeWalker.Rendering")
            || stack.Contains("OptionsComponent_UpDown")
            || stack.Contains("SetComponentDrawable")
            || ex is ArgumentOutOfRangeException && stack.Contains("CodeWalker");
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GustavosClothes", "logs");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, $"crash_{DateTime.Now:yyyy-MM-dd}.log");
            var sb = new System.Text.StringBuilder();
            // Walk the inner-exception chain — CodeWalker/IO errors are usually wrapped, and the real
            // cause sits in the innermost one. Without this the log only showed the outer wrapper.
            Exception? cur = ex;
            for (int depth = 0; cur != null && depth < 6; depth++, cur = cur.InnerException)
                sb.AppendLine($"[{DateTime.Now:HH:mm:ss}] {(depth == 0 ? "" : "  ↳ inner: ")}{cur.GetType().Name}: {cur.Message}\n{cur.StackTrace}");
            sb.AppendLine();
            System.IO.File.AppendAllText(path, sb.ToString());
        }
        catch { }
    }
}
