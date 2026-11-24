using System.IO;

namespace GustavosClothes.App.Settings;

/// <summary>
/// Single source of truth for the app's network/identity constants. Previously the license API URL
/// was hardcoded in three places (LoginWindow, SettingsPage, scripts) and the update repo in the
/// Updater — any drift silently changed behavior. Every consumer must read from here.
/// </summary>
public static class AppConfig
{
    // ── License / backend ──────────────────────────────────────────────────────
    /// <summary>Cloudflare Worker that validates licenses and signs the verdict token.</summary>
    public const string LicenseApiBase = "https://broken-shape-80af.declay.workers.dev";

    /// <summary>Product tag the license is bound to (rejects keys issued for other products).</summary>
    public const string Product = "GustavosClothes";

    /// <summary>Where a new license can be bought.</summary>
    public const string BuyUrl = "https://discord.gg/DwJjpTYjBZ";

    // ── Update / GitHub releases ───────────────────────────────────────────────
    // Built from parts so the repo isn't an obvious plaintext string in the binary (the obfuscator
    // also encrypts string constants on release builds).
    public static string UpdateOwner => string.Concat("decl", "ayy");
    public static string UpdateRepo  => string.Concat("Gustavos", "Clothes");

    // True only once a real owner is filled in — avoids a pointless network call every launch.
    public static bool UpdatesConfigured =>
        UpdateOwner != "YOUR_GITHUB_USERNAME" && !string.IsNullOrWhiteSpace(UpdateOwner);

    // ── Local application data root ─────────────────────────────────────────────
    public static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GustavosClothes");
}