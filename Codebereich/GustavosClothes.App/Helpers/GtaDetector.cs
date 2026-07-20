using CodeWalker;
using GustavosClothes.App.Settings;
using Microsoft.Win32;

namespace GustavosClothes.App.Helpers;

public static class GtaDetector
{
    private static readonly string[] KnownPaths =
    {
        // Steam default
        @"C:\Program Files (x86)\Steam\steamapps\common\Grand Theft Auto V",
        @"C:\Program Files\Steam\steamapps\common\Grand Theft Auto V",
        // Epic Games
        @"C:\Program Files\Epic Games\GTAV",
        @"C:\Program Files (x86)\Epic Games\GTAV",
        // Rockstar Games Launcher
        @"C:\Program Files\Rockstar Games\Grand Theft Auto V",
        @"C:\Program Files (x86)\Rockstar Games\Grand Theft Auto V",
        // Common alternative drives
        @"D:\SteamLibrary\steamapps\common\Grand Theft Auto V",
        @"D:\Steam\steamapps\common\Grand Theft Auto V",
        @"D:\Games\Grand Theft Auto V",
        @"E:\SteamLibrary\steamapps\common\Grand Theft Auto V",
        @"E:\Games\Grand Theft Auto V",
    };

    public static string? Detect()
    {
        // 1. Already saved in settings
        var saved = AppState.Settings.GtaVFolder;
        if (!string.IsNullOrEmpty(saved) && IsValid(saved))
            return saved;

        // 2. CodeWalker auto-detect
        var cw = GTAFolder.AutoDetectFolder();
        if (cw != null && IsValid(cw))
            return Save(cw);

        // 3. Steam (registry + library folders)
        var steam = FindViaSteamRegistry();
        if (steam != null && IsValid(steam))
            return Save(steam);

        // 4. Epic Games Launcher manifests
        var epic = FindViaEpicManifests();
        if (epic != null && IsValid(epic))
            return Save(epic);

        // 5. Rockstar Games Launcher registry
        var rockstar = FindViaRockstarRegistry();
        if (rockstar != null && IsValid(rockstar))
            return Save(rockstar);

        // 6. Scan known paths
        foreach (var path in KnownPaths)
            if (IsValid(path))
                return Save(path);

        // 7. Scan all drive roots
        foreach (var drive in DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed))
        {
            var candidates = new[]
            {
                Path.Combine(drive.Name, @"SteamLibrary\steamapps\common\Grand Theft Auto V"),
                Path.Combine(drive.Name, @"Steam\steamapps\common\Grand Theft Auto V"),
                Path.Combine(drive.Name, @"Games\Grand Theft Auto V"),
                Path.Combine(drive.Name, @"Rockstar Games\Grand Theft Auto V"),
                Path.Combine(drive.Name, @"Epic Games\GTAV"),
            };
            foreach (var c in candidates)
                if (IsValid(c))
                    return Save(c);
        }

        return null;
    }

    private static string? FindViaSteamRegistry()
    {
        try
        {
            // Steam app ID for GTA V is 271590
            var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 271590");
            var path = key?.GetValue("InstallLocation") as string;
            // Only trust the uninstall path if it still exists — otherwise a STALE entry (game
            // moved to another library) would short-circuit the reliable libraryfolders.vdf scan.
            if (!string.IsNullOrEmpty(path) && IsValid(path)) return path;

            // Also check Steam library folders via libraryfolders.vdf
            var steamKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")
                        ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
            var steamPath = steamKey?.GetValue("InstallPath") as string;
            if (string.IsNullOrEmpty(steamPath)) return null;

            var vdf = Path.Combine(steamPath, @"steamapps\libraryfolders.vdf");
            if (!File.Exists(vdf)) return null;

            foreach (var line in File.ReadAllLines(vdf))
            {
                var trimmed = line.Trim();
                if (!trimmed.StartsWith("\"path\"")) continue;
                var libPath = trimmed.Split('"').ElementAtOrDefault(3)?.Replace(@"\\", @"\");
                if (string.IsNullOrEmpty(libPath)) continue;
                var candidate = Path.Combine(libPath, @"steamapps\common\Grand Theft Auto V");
                if (IsValid(candidate)) return candidate;
            }

            return null;
        }
        catch { return null; }
    }

    private static string? FindViaEpicManifests()
    {
        try
        {
            // Epic stores manifests in ProgramData
            var manifestDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Epic\EpicGamesLauncher\Data\Manifests");

            if (!Directory.Exists(manifestDir)) return null;

            foreach (var file in Directory.GetFiles(manifestDir, "*.item"))
            {
                var json = File.ReadAllText(file);
                // GTA V on Epic: DisplayName contains "Grand Theft Auto"
                if (!json.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase)) continue;

                // Extract InstallLocation from JSON without extra dependencies
                var match = System.Text.RegularExpressions.Regex.Match(
                    json, @"""InstallLocation""\s*:\s*""([^""]+)""");
                if (!match.Success) continue;

                var path = match.Groups[1].Value.Replace(@"\\", @"\");
                if (IsValid(path)) return path;
            }

            return null;
        }
        catch { return null; }
    }

    private static string? FindViaRockstarRegistry()
    {
        try
        {
            var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\WOW6432Node\Rockstar Games\Grand Theft Auto V")
                ?? Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Rockstar Games\Grand Theft Auto V");
            var path = key?.GetValue("InstallFolder") as string;
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch { return null; }
    }

    public static bool IsValid(string path)
        => !string.IsNullOrEmpty(path)
        && Directory.Exists(path)
        && File.Exists(Path.Combine(path, "GTA5.exe"));

    // Returns the folder where RPF files actually live (Epic vs Steam differ)
    public static string GetRpfFolder(string gtaRoot)
    {
        var updateFolder = Path.Combine(gtaRoot, "update");
        return File.Exists(Path.Combine(updateFolder, "x64v.rpf"))
            ? updateFolder
            : gtaRoot;
    }

    private static string Save(string path)
    {
        GTAFolder.SetGTAFolder(path);
        AppState.Settings.GtaVFolder = path;
        AppState.SaveSettings();
        return path;
    }
}
