using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using Newtonsoft.Json;

namespace GustavosClothes.App.Updater;

public class UpdateInfo
{
    public string Version { get; init; } = string.Empty;
    public string DownloadUrl { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
    public bool IsNewer { get; init; }
}

public static class UpdateChecker
{
    private static readonly HttpClient _http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        // GitHub requires a User-Agent. Set it ONCE (repeated TryAdd would stack duplicates).
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "GustavosClothes");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        // Private repo: authenticate so the API + asset downloads work without the repo being public.
        if (HasToken)
            c.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"Bearer {Token}");
        return c;
    }

    // Fine-grained, READ-ONLY PAT scoped to ONLY the release repo. Lives in ReleaseToken.cs
    // (gitignored — never committed). Empty/placeholder = treat the repo as public (no auth).
    private static string Token    => ReleaseToken.Value;
    private static bool   HasToken => !string.IsNullOrWhiteSpace(Token) && Token != ReleaseToken.Placeholder;

    // ─────────────────────────────────────────────────────────────────────────────────────────────
    // CONFIGURE ME (one-time) to switch updates on. See the step-by-step in the chat / README.
    //   Owner = your GitHub username or org that hosts the releases repo.
    //   Repo  = the public repo you publish GitHub Releases in (just metadata + the .exe asset).
    // Leave Owner as the placeholder to keep updates OFF (no network call on launch).
    // Built from parts so the repo isn't an obvious plaintext string in the binary (the obfuscator
    // also encrypts string constants on release builds, so this URL is not visible in the shipped exe).
    private static readonly string Owner = string.Concat("decl", "ayy");
    private static readonly string Repo  = string.Concat("Gustavos", "Clothes");
    // ─────────────────────────────────────────────────────────────────────────────────────────────

    private static string ApiUrl => $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";

    // True only once a real owner is filled in — avoids a pointless network call every launch.
    private static bool IsConfigured => Owner != "YOUR_GITHUB_USERNAME" && !string.IsNullOrWhiteSpace(Owner);

    // The running app's version — comes from <Version> in GustavosClothes.App.csproj. Bump it per release.
    public static string CurrentVersion
        => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public static async Task<UpdateInfo?> CheckAsync()
    {
        if (!IsConfigured) return null;
        return await CheckCoreAsync(ApiUrl);
    }

    // Core check against an explicit API url — separated so it can be exercised in tests against
    // a real public repo, while CheckAsync() always targets the configured Owner/Repo.
    internal static async Task<UpdateInfo?> CheckCoreAsync(string apiUrl)
    {
        try
        {
            var json = await _http.GetStringAsync(apiUrl);
            var release = JsonConvert.DeserializeObject<GitHubRelease>(json);
            if (release == null || string.IsNullOrEmpty(release.TagName)) return null;

            var latestVersion = release.TagName.TrimStart('v', 'V');

            // DIRECT download of the .exe asset ONLY — never the release page. Pick the asset whose
            // name ends in .exe (robust if extra assets like a changelog/checksum are attached);
            // fall back to the first asset. Private repo (token set): authenticated asset API url.
            // No asset → empty, so the app never opens a browser/page.
            var asset = release.Assets?.FirstOrDefault(a =>
                            a.BrowserDownloadUrl.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        ?? release.Assets?.FirstOrDefault();
            var downloadUrl = asset == null ? string.Empty : (HasToken ? asset.Url : asset.BrowserDownloadUrl);

            return new UpdateInfo
            {
                Version      = latestVersion,
                DownloadUrl  = downloadUrl,
                ReleaseNotes = release.Body ?? string.Empty,
                IsNewer      = IsVersionNewer(latestVersion, CurrentVersion),
            };
        }
        catch
        {
            return null;
        }
    }

    private static bool IsVersionNewer(string latest, string current)
    {
        if (Version.TryParse(latest, out var l) && Version.TryParse(current, out var c))
            return l > c;
        return false;
    }

    /// Downloads the new .exe directly from the release asset into a temp file (no browser, no page).
    /// Returns the local path of the downloaded exe, or null on failure.
    public static async Task<string?> DownloadAsync(
        UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl)) return null;
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "GustavosClothes_update");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, "GustavosClothes.new.exe");

            // Dedicated client with no overall timeout — the exe can be a few hundred MB.
            using var dl = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            dl.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "GustavosClothes");
            // Private repo: the asset API url needs auth + octet-stream to return the binary
            // (GitHub then redirects to a signed URL, which HttpClient follows automatically).
            if (HasToken)
            {
                dl.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", $"Bearer {Token}");
                dl.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/octet-stream");
            }

            using var resp = await dl.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? -1L;

            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var fs  = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long readTotal = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, n), ct);
                readTotal += n;
                if (total > 0) progress?.Report((double)readTotal / total);
            }
            return dest;
        }
        catch { return null; }
    }

    /// Swaps the freshly downloaded exe over the running one and restarts — fully in-app.
    /// A running exe can't overwrite itself, so a tiny script waits for this process to exit,
    /// replaces the file, relaunches it, then deletes itself.
    public static void ApplyAndRestart(string newExePath)
    {
        var current = Environment.ProcessPath;
        if (string.IsNullOrEmpty(current) || !File.Exists(newExePath)) return;

        var pid = Environment.ProcessId;
        var script = Path.Combine(Path.GetTempPath(), "gc_update.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            ":waitloop\r\n" +
            $"tasklist /fi \"PID eq {pid}\" | find \"{pid}\" >nul && (ping -n 2 127.0.0.1 >nul & goto waitloop)\r\n" +
            $"move /y \"{newExePath}\" \"{current}\" >nul\r\n" +
            $"start \"\" \"{current}\"\r\n" +
            "del \"%~f0\"\r\n");

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
        {
            CreateNoWindow  = true,
            UseShellExecute = false,
        });

        System.Windows.Application.Current?.Shutdown();
    }

    private record GitHubAsset(
        [property: JsonProperty("url")]                  string Url,                 // authenticated API url (private repos)
        [property: JsonProperty("browser_download_url")] string BrowserDownloadUrl    // direct url (public repos)
    );

    private record GitHubRelease(
        [property: JsonProperty("tag_name")] string TagName,
        [property: JsonProperty("html_url")]  string HtmlUrl,
        [property: JsonProperty("body")]      string? Body,
        [property: JsonProperty("assets")]    List<GitHubAsset>? Assets
    );
}
