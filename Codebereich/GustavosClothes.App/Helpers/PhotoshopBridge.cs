using System.Diagnostics;
using System.IO;
using CodeWalker.GameFiles;
using CodeWalker.Utils;
using ImageMagick;

namespace GustavosClothes.App.Helpers;

/// <summary>
/// Photoshop round-trip: export a GTA texture (.ytd) as PNG, open it in the user's image editor,
/// watch for saves, and convert the edited PNG back to DDS into a live-watched folder so the
/// 3D preview updates instantly. The edited PNG is also kept to bake into the final .ytd on export.
/// </summary>
public class PhotoshopBridge : IDisposable
{
    public static readonly string LiveDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes", "live");

    private FileSystemWatcher? _watcher;
    private string? _pngPath;
    private string _baseName = "edit";
    // The live .dds is named after THIS part's render key so the renderer can match it per-part
    // (enables several parts being live-edited at once). Defaults to _baseName when unset.
    private string? _liveKey;
    private DateTime _lastHandled = DateTime.MinValue;

    private static string SafeName(string name)
        => string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-'));

    /// <summary>Raised (on a background thread) after a saved PNG was converted to DDS.</summary>
    public event Action? TextureUpdated;

    public string LiveFolder => LiveDir;

    /// <summary>Export the first texture of a .ytd to PNG and open it in the default editor (Photoshop).
    /// <paramref name="liveKey"/> is the worn drawable's render name — the live .dds is written as
    /// "&lt;liveKey&gt;.dds" so several parts can be edited at the same time without clashing.</summary>
    public string? StartEditing(string ytdPath, string? liveKey = null)
    {
        Directory.CreateDirectory(LiveDir);

        var pngBytes = YtdToPng(ytdPath);
        if (pngBytes == null) return null;

        // Name the working file after the actual texture (not generic "edit")
        _baseName = SafeName(Path.GetFileNameWithoutExtension(ytdPath));
        _liveKey  = string.IsNullOrEmpty(liveKey) ? _baseName : liveKey;
        _pngPath = Path.Combine(LiveDir, _baseName + ".png");
        File.WriteAllBytes(_pngPath, pngBytes);

        // Convert once immediately so the preview shows the current texture as a live texture
        ConvertPngToDds();

        StartWatching();

        // Prefer launching Photoshop directly (no file-association setup needed).
        var ps = FindPhotoshop();
        try
        {
            if (ps != null)
                Process.Start(new ProcessStartInfo(ps, $"\"{_pngPath}\"") { UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo(_pngPath) { UseShellExecute = true }); // fallback: default editor
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo(_pngPath) { UseShellExecute = true }); } catch { }
        }

        return _pngPath;
    }

    private void StartWatching()
    {
        if (_pngPath == null) return;
        _watcher?.Dispose();
        // Watch ONLY THIS part's png (filter by its own filename) so concurrent edit sessions
        // for other parts don't trigger this bridge. Editors save via temp+rename, hence the
        // broad NotifyFilter below.
        _watcher = new FileSystemWatcher(LiveDir, _baseName + ".png")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
                         | NotifyFilters.FileName | NotifyFilters.CreationTime,
            // Bigger buffer → far less chance the OS drops events under heavy editing IO. If it still
            // overflows, Error fires and we re-arm (without that, the watcher dies silently and "saving
            // the texture stopped updating the preview" after a long editing session).
            InternalBufferSize = 64 * 1024,
            EnableRaisingEvents = true
        };
        _watcher.Changed += OnPngChanged;
        _watcher.Created += OnPngChanged;
        _watcher.Renamed += OnPngChanged;
        _watcher.Error   += OnWatcherError;
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        // Buffer overflow / lost events → the watcher stops raising. Re-create it so live updates keep
        // working, and do one immediate conversion in case we missed the latest save.
        try { StartWatching(); } catch { }
        _ = ConvertWithRetryAsync();
    }

    private System.Threading.Timer? _debounce;
    private readonly object _debounceGate = new();

    private void OnPngChanged(object sender, FileSystemEventArgs e)
    {
        // TRAILING-edge debounce: restart the timer on every event and only convert once the editor
        // has stopped writing for ~350ms. A leading-edge debounce would drop the final save event.
        // FileSystemWatcher raises events on threadpool threads, so guard the dispose/recreate against
        // a race (two near-simultaneous saves could otherwise leak a timer or fire twice).
        lock (_debounceGate)
        {
            _debounce?.Dispose();
            _debounce = new System.Threading.Timer(_ => _ = ConvertWithRetryAsync(), null, 350, System.Threading.Timeout.Infinite);
        }
    }

    // The PNG is often still locked by the editor right after a save; retry a few times. Uses
    // await Task.Delay (NOT Thread.Sleep) so it does NOT hold a thread-pool thread during the waits —
    // editing many parts used to block several pool threads ~1.8s each, starving the pool and making the
    // whole app sluggish ("nach viel Arbeit fängt es an zu spacken").
    private async Task ConvertWithRetryAsync()
    {
        for (int i = 0; i < 10; i++)
        {
            if (ConvertPngToDds()) { TextureUpdated?.Invoke(); return; }
            await Task.Delay(180).ConfigureAwait(false);
        }
    }

    /// <summary>Convert the edited PNG to a DDS in the live folder → CodeWalker live-reloads it.
    /// Returns false if the PNG couldn't be read/converted yet (e.g. still locked) so the caller retries.</summary>
    private bool ConvertPngToDds()
    {
        try
        {
            if (_pngPath == null || !File.Exists(_pngPath)) return false;
            var dds = BuildBgraDds(_pngPath);
            if (dds == null || dds.Length == 0) return false;
            File.WriteAllBytes(Path.Combine(LiveDir, (_liveKey ?? _baseName) + ".dds"), dds);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Bake the current edited PNG back into a .ytd file (for the final export).</summary>
    public bool SaveBackToYtd(string targetYtdPath, string textureName)
    {
        if (_pngPath == null || !File.Exists(_pngPath)) return false;

        try
        {
            var ddsBytes = BuildBgraDds(_pngPath);
            if (ddsBytes == null) return false;

            var tex = DDSIO.GetTexture(ddsBytes);
            tex.Name = textureName;
            tex.NameHash = JenkHash.GenHash(textureName.ToLowerInvariant());

            MergeTextureIntoYtd(targetYtdPath, tex, textureName);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Write a texture into a .ytd, preserving any OTHER textures already in the target dictionary
    /// (normal/specular maps etc.). Replaces the texture with the matching name, or — if there is
    /// no match — the sole/first texture, so additional maps are never silently dropped.
    /// </summary>
    private static void MergeTextureIntoYtd(string targetYtdPath, Texture tex, string textureName)
    {
        List<Texture> list = new();

        if (File.Exists(targetYtdPath))
        {
            try
            {
                var existing = new YtdFile();
                existing.Load(File.ReadAllBytes(targetYtdPath));
                var items = existing.TextureDict?.Textures?.data_items;
                if (items != null) list = items.ToList();
            }
            catch { list = new(); }
        }

        if (list.Count == 0)
        {
            list.Add(tex);
        }
        else
        {
            int idx = list.FindIndex(t =>
                string.Equals(t.Name, textureName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) list[idx] = tex;          // replace the matching map
            else if (list.Count == 1) list[0] = tex; // single texture → replace it
            else list.Add(tex);                       // multiple, no match → add without clobbering
        }

        var nytd = new YtdFile { TextureDict = new TextureDictionary() };
        nytd.TextureDict.BuildFromTextureList(list);
        File.WriteAllBytes(targetYtdPath, nytd.Save());
    }

    /// <summary>Returns the internal name of the first (diffuse) texture in a .ytd, or null.</summary>
    public static string? GetPrimaryTextureName(string ytdPath)
    {
        try
        {
            if (!File.Exists(ytdPath)) return null;
            var ytd = new YtdFile();
            ytd.Load(File.ReadAllBytes(ytdPath));
            return ytd.TextureDict?.Textures?.data_items?.FirstOrDefault()?.Name;
        }
        catch { return null; }
    }

    /// <summary>Locate Photoshop.exe via registry and common install folders.</summary>
    public static string? FindPhotoshop()
    {
        // 1. App Paths registry key (set by Photoshop installer)
        foreach (var root in new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Photoshop.exe",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\Photoshop.exe",
        })
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root);
                var path = k?.GetValue(null) as string;
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
            }
            catch { }
        }

        // 2. Adobe registry (ApplicationPath + Photoshop.exe)
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            foreach (var basePath in new[] { @"SOFTWARE\Adobe\Photoshop", @"SOFTWARE\WOW6432Node\Adobe\Photoshop" })
            {
                try
                {
                    using var baseKey = hive.OpenSubKey(basePath);
                    if (baseKey == null) continue;
                    foreach (var ver in baseKey.GetSubKeyNames())
                    {
                        using var vk = baseKey.OpenSubKey(ver);
                        var appPath = vk?.GetValue("ApplicationPath") as string;
                        if (string.IsNullOrEmpty(appPath)) continue;
                        var exe = Path.Combine(appPath, "Photoshop.exe");
                        if (File.Exists(exe)) return exe;
                    }
                }
                catch { }
            }
        }

        // 3. Scan common install folders (newest version first)
        foreach (var pf in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        })
        {
            try
            {
                var adobe = Path.Combine(pf, "Adobe");
                if (!Directory.Exists(adobe)) continue;
                var match = Directory.GetDirectories(adobe, "Adobe Photoshop*")
                    .OrderByDescending(d => d)
                    .Select(d => Path.Combine(d, "Photoshop.exe"))
                    .FirstOrDefault(File.Exists);
                if (match != null) return match;
            }
            catch { }
        }

        return null;
    }

    /// <summary>Convert any image (png/jpg/dds) or copy a .ytd into a working-copy .ytd.</summary>
    public static bool ImportTextureToYtd(string sourcePath, string targetYtdPath, string textureName)
    {
        try
        {
            if (Path.GetExtension(sourcePath).Equals(".ytd", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourcePath, targetYtdPath, overwrite: true);
                return true;
            }

            var ddsBytes = BuildBgraDds(sourcePath);
            if (ddsBytes == null) return false;

            var tex = DDSIO.GetTexture(ddsBytes);
            tex.Name = textureName;
            tex.NameHash = JenkHash.GenHash(textureName.ToLowerInvariant());

            MergeTextureIntoYtd(targetYtdPath, tex, textureName);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Build a proper DXT5 DDS (legacy FourCC) that CodeWalker's DDSIO reads — same settings
    /// grzyClothTool uses. Power-of-two sizing + numeric mipmap count (the earlier bug was
    /// passing mipmaps="true" which produced a corrupt DDS that rendered all-white).
    /// </summary>
    public static byte[]? BuildBgraDds(string imagePath)
    {
        try
        {
            using var img = new MagickImage(imagePath);
            img.Alpha(AlphaOption.Set);

            // GTA textures must be power-of-two. Force EXACT dimensions — a plain Resize(w,h)
            // preserves aspect ratio and would yield non-pow2 output for non-matching aspects.
            uint w = NextPow2((int)img.Width), h = NextPow2((int)img.Height);
            if (w != img.Width || h != img.Height)
                img.Resize(new MagickGeometry(w, h) { IgnoreAspectRatio = true });

            // Exact integer log2 — floating-point Math.Log(pow2, 2) is not guaranteed to land on
            // the integer (a known DDS-tooling footgun that silently drops a mip level).
            int mips = Math.Max(1, System.Numerics.BitOperations.Log2(Math.Min(w, h)) - 1);

            img.Format = MagickFormat.Dds;
            img.Settings.SetDefine(MagickFormat.Dds, "compression", "dxt5");
            img.Settings.SetDefine(MagickFormat.Dds, "cluster-fit", "true");
            img.Settings.SetDefine(MagickFormat.Dds, "mipmaps", mips.ToString());
            return img.ToByteArray();
        }
        catch { return null; }
    }

    private static uint NextPow2(int v)
    {
        uint p = 1;
        while (p < v) p <<= 1;
        return p;
    }

    /// <summary>Working canvas size for Photoshop editing. Small source textures (e.g. vanilla 512px)
    /// are upscaled to this so you can paint in high resolution. Note: detail is limited by the source;
    /// upscaling enlarges the canvas, your painted detail is genuinely high-res.</summary>
    public static int EditResolution = 2048;

    private static byte[]? YtdToPng(string ytdPath)
    {
        try
        {
            var ytd = new YtdFile();
            ytd.Load(File.ReadAllBytes(ytdPath));
            var tex = ytd.TextureDict?.Textures?.data_items?.FirstOrDefault();
            if (tex == null) return null;

            var dds = DDSIO.GetDDSFile(tex);
            using var img = new MagickImage(dds);

            // Give a larger working canvas if the source is smaller than EditResolution.
            int maxDim = (int)Math.Max(img.Width, img.Height);
            if (EditResolution > maxDim && maxDim > 0)
            {
                double scale = EditResolution / (double)maxDim;
                img.FilterType = FilterType.Lanczos;   // high-quality upscale
                img.Resize(new MagickGeometry(
                    (uint)Math.Round(img.Width * scale),
                    (uint)Math.Round(img.Height * scale)) { IgnoreAspectRatio = true });
            }

            img.Format = MagickFormat.Png;
            return img.ToByteArray();
        }
        catch { return null; }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcher = null;
        lock (_debounceGate) { _debounce?.Dispose(); _debounce = null; }
        // Remove only THIS session's working files (leave other parts' live edits intact).
        try { if (_pngPath != null && File.Exists(_pngPath)) File.Delete(_pngPath); } catch { }
        try { var d = Path.Combine(LiveDir, (_liveKey ?? _baseName) + ".dds"); if (File.Exists(d)) File.Delete(d); } catch { }
    }
}
