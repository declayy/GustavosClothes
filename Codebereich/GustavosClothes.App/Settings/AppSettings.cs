using Newtonsoft.Json;

namespace GustavosClothes.App.Settings;

public class AppSettings
{
    public string? LicenseKey { get; set; }
    public string? LicenseToken { get; set; }   // signed offline token (refreshed on each online check)
    public string? LastProjectPath { get; set; }
    public bool RememberLastProject { get; set; } = true;
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public bool ShowHwidOnLogin { get; set; } = false;
    public string DefaultPlatform { get; set; } = "FiveM";
    public bool AutoSplit { get; set; } = true;
    public bool OptimizeTextures { get; set; } = true;
    public int MaxTextureSize { get; set; } = 2048;   // 1024 / 2048 / 4096
    // Cap for the normal/spec maps embedded INSIDE the models. Far lower than the diffuse cap on
    // purpose: they carry much less visible detail (512 is the vanilla-GTA norm) and they are the
    // biggest single contributor to pack size when a pack ships them at 2048.
    public int MaxEmbeddedTextureSize { get; set; } = 512;   // 256 / 512 / 1024 / 2048 (= aus)
    public bool GenerateManifest { get; set; } = true;
    public bool GenerateLods { get; set; } = false;    // opt-in: build lower LODs for server FPS
    public bool AskBuildNames { get; set; } = true;    // prompt per-part naming before each build
    public string? LastOutputDirectory { get; set; }
    public string? GtaVFolder { get; set; }
    public string? TestServerLocalDir { get; set; }   // GSM's resources/[local] for direct-deploy
    public bool DeployToTestServer { get; set; }       // copy built packs there after a build
    public bool FirstRunDone { get; set; }             // one-time onboarding hint shown
    public List<string> BuildList { get; set; } = new();           // persisted build-list (file paths)
    public Dictionary<string, int> BuildVariants { get; set; } = new();  // per-item chosen colour variant
    public Dictionary<string, string> BuildVariantTextures { get; set; } = new();  // per-item chosen texture PATH (robust pin)
    public double WindowWidth { get; set; } = 1660;
    public double WindowHeight { get; set; } = 1040;
    public bool WindowMaximized { get; set; }

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes",
        "settings.json"
    );

    /// <summary>Populated when loading failed — the UI can surface it instead of silently losing
    /// the user's settings (previous builds swallowed the exception and reset everything).</summary>
    public static string? LastLoadError { get; private set; }

    public static AppSettings Load()
    {
        LastLoadError = null;
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var parsed = JsonConvert.DeserializeObject<AppSettings>(json);
                if (parsed is null)
                {
                    LastLoadError = "Einstellungsdatei enthält keine gültigen Daten.";
                    BackUpCorrupt();
                    return new AppSettings();
                }
                return parsed;
            }
        }
        catch (Exception ex)
        {
            LastLoadError = $"Einstellungsdatei konnte nicht gelesen werden: {ex.Message}";
            BackUpCorrupt();
        }
        return new AppSettings();
    }

    private static void BackUpCorrupt()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var backup = SettingsPath + $".korrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Move(SettingsPath, backup);   // never silently destroy the user's data
        }
        catch { }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonConvert.SerializeObject(this, Formatting.Indented));
        }
        catch { }
    }
}
