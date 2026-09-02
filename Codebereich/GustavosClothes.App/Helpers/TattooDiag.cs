using System.IO;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Lightweight file tracer for diagnosing the tattoo zone-switch hang. Writes timestamped phase
/// markers to %TEMP%\gc_tattoo_diag.log so a freeze can be pinpointed to the exact step even when the
/// UI is unresponsive. Best-effort and swallow-all — never let tracing affect the studio.
/// </summary>
internal static class TattooDiag
{
    private static readonly object _gate = new();
    private static readonly string _path =
        Path.Combine(Path.GetTempPath(), "gc_tattoo_diag.log");

    public static void Log(string message)
    {
        try
        {
            lock (_gate)
                File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss.fff}  {message}{Environment.NewLine}");
        }
        catch { }
    }
}
