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

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonConvert.DeserializeObject<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch { }
        return new AppSettings();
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
