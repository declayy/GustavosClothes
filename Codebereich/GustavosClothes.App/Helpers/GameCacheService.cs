using CodeWalker;
using CodeWalker.GameFiles;
using GustavosClothes.App.Settings;

namespace GustavosClothes.App.Helpers;

public static class GameCacheService
{
    private static GameFileCache? _cache;
    private static Task? _initTask;
    private static readonly SemaphoreSlim _lock = new(1, 1);

    public static GameFileCache? Cache => _cache;
    public static bool IsReady => _cache?.IsInited == true && (_cache.PedDrawableDicts?.Count ?? 0) > 0;

    public static event EventHandler? CacheReady;

    /// <summary>
    /// Initializes the cache. Multiple callers all await the same init task.
    /// Task selection happens UNDER the lock so two concurrent callers can never create two full
    /// RPF scans (the previous check-then-set was not atomic and wasted a full scan).
    /// </summary>
    public static async Task InitializeAsync(IProgress<string>? progress = null)
    {
        if (IsReady) return;

        // No GTA folder yet → don't start AND don't cache a task. (Previously RunInitAsync set
        // _initTask=null for this case, but InitializeAsync immediately overwrote it with the
        // completed task, so a later call — after the user finally set the folder — returned that
        // stale empty task and never actually initialised until an app restart.)
        if (string.IsNullOrEmpty(AppState.Settings.GtaVFolder)) return;

        Task? taskToAwait = null;
        await _lock.WaitAsync();
        try
        {
            if (IsReady) return;
            // If already running, return the same task
            taskToAwait = Volatile.Read(ref _initTask);
            if (taskToAwait == null)
            {
                taskToAwait = RunInitAsync(progress);
                Volatile.Write(ref _initTask, taskToAwait);
            }
        }
        finally
        {
            _lock.Release();
        }
        if (taskToAwait != null)
            await taskToAwait;
    }

    private static void Log(string m) { /* diagnostics disabled for release */ }

    private static async Task RunInitAsync(IProgress<string>? progress)
    {
        var gtaFolder = AppState.Settings.GtaVFolder;
        if (string.IsNullOrEmpty(gtaFolder))
        {
            Log("No GTA folder set");
            // Don't cache this as a "completed" init — once the user sets the folder in
            // Settings, the next InitializeAsync call must actually run (was: stuck until restart).
            _initTask = null;
            return;
        }

        await _lock.WaitAsync();
        try
        {
            if (IsReady) return;
            // The GTA folder may have changed (Settings → Reset) while this task was waiting for the
            // lock. Scanning the OLD folder into a "ready" cache would then shadow the new path.
            var currentFolder = AppState.Settings.GtaVFolder;
            if (!string.Equals(currentFolder, gtaFolder, StringComparison.OrdinalIgnoreCase))
            {
                _initTask = null;   // a fresh InitializeAsync will target the new folder
                return;
            }
            Log("=== Cache init START ===");

            await Task.Run(() =>
            {
                GTAFolder.SetGTAFolder(gtaFolder);
                var folder = GTAFolder.GetCurrentGTAFolderWithTrailingSlash();
                Log($"GTA folder resolved: {folder}");

                // CRITICAL: load crypto keys from gta5.exe before reading any RPF
                GTA5Keys.LoadFromPath(folder, "");
                Log("Crypto keys loaded");

                _cache = new GameFileCache(
                    2147483648L,
                    10.0,
                    folder,
                    "",
                    false,
                    "levels;anim;audio;data;"
                );

                _cache.EnableDlc              = true;  // include all DLC clothing packs
                _cache.EnableMods             = false;
                _cache.LoadPeds               = true;
                // Multi-asset archive: vehicles.meta must be parsed so the AssetCatalog can list
                // cars / planes / boats (VehiclesInitDict). Weapons come from the model dicts directly.
                _cache.LoadVehicles           = true;
                _cache.LoadAudio              = false;
                _cache.LoadArchetypes         = false;
                _cache.BuildExtendedJenkIndex = false;
                _cache.DoFullStringIndex      = false;

                Log("Scanning RPFs (Init)...");
                _cache.Init(
                    s => progress?.Report(s),
                    e => progress?.Report($"[warn] {e}")
                );
                Log($"Init done — AllRpfs={_cache.AllRpfs?.Count ?? -1}");

                Log("InitPeds...");
                _cache.InitPeds();
                Log($"InitPeds done — PedDrawableDicts={_cache.PedDrawableDicts?.Count ?? 0}");
            });

            Log("=== Cache init COMPLETE ===");
            CacheReady?.Invoke(null, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log("EXCEPTION: " + ex);
            _cache = null;
            _initTask = null;   // allow a retry instead of caching a faulted task
        }
        finally
        {
            _lock.Release();
        }
    }

    public static void Reset()
    {
        _cache    = null;
        _initTask = null;
    }
}
