using System.Net.Http;
using System.Net.Http.Json;
using Newtonsoft.Json;

namespace GustavosClothes.License;

public class LicenseService
{
    private readonly HttpClient _http;
    private readonly string _apiBase;

    private LicenseResult? _cached;

    public LicenseResult? Current => _cached;

    // The program/product this client represents (e.g. "GustavosClothes"). A license tagged for a
    // different product is rejected. Null = no product check.
    private readonly string? _product;

    public LicenseService(string apiBaseUrl, string? product = null)
    {
        _apiBase = apiBaseUrl.TrimEnd('/');
        _product = product;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    /// <summary>
    /// Validates a license. On a successful online check the returned result carries a fresh signed
    /// token (persist it). If the server is unreachable, a previously stored <paramref name="cachedToken"/>
    /// is verified offline (signature + HWID + grace window) so paying customers aren't locked out.
    /// </summary>
    public async Task<LicenseResult> ValidateAsync(string licenseKey, string? cachedToken = null)
    {
        // HARDENED + FAIL-CLOSED: license validation runs ONLY in the native core (gc_auth.dll) —
        // HWID + the online server check, in native code that can't be patched in IL. There is NO
        // managed validation path to fall back to (deleting the DLL must NOT downgrade to a patchable
        // C# check). If the native core is missing/blocked, validation FAILS — a tampered or
        // incomplete install is never granted a licence. NOTE: "fail-closed" refers to a MISSING/broken
        // native core, NOT to a network blip — when the server is merely unreachable the native core
        // verifies the previously-issued signed token offline (signature + HWID + grace window) and
        // returns isValid with isOffline=1, so paying customers aren't locked out by a transient outage.
        var native = await Task.Run(() => NativeLicense.Validate(licenseKey, cachedToken, _apiBase, _product));
        if (native != null) { _cached = native; return native; }

        _cached = LicenseResult.Failure(
            "Sicherheitskomponente (gc_auth.dll) fehlt oder ist blockiert. Bitte GustavosClothes neu installieren.");
        return _cached;
    }

    /// <summary>
    /// Releases this device's HWID binding on the server so the license can be activated on
    /// another machine. Returns (success, message). On network failure success is false so the
    /// caller can warn the user that the device slot may still be bound server-side.
    /// </summary>
    public async Task<(bool Success, string Message)> DeactivateAsync(string licenseKey)
    {
        // Single source of truth for the HWID: prefer the SAME native derivation the server bound
        // during validation (gc_auth.dll). The managed WMI fallback mirrors it byte-for-byte, so a
        // native-core hiccup still produces the identical value — never a mismatched slot release.
        var hwid = NativeLicense.GetHwid() ?? HwidProvider.GetHwid();
        try
        {
            var response = await _http.PostAsJsonAsync($"{_apiBase}/api/license/deactivate", new
            {
                key = licenseKey,
                hwid
            });

            var body = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode)
                return (true, "License deactivated on this device.");

            // Try to surface the server's error message.
            try
            {
                var err = JsonConvert.DeserializeObject<ErrorDto>(body);
                return (false, err?.Error ?? "Deactivation failed.");
            }
            catch { return (false, "Deactivation failed."); }
        }
        catch (HttpRequestException)
        {
            return (false, "Could not reach license server.");
        }
        catch (TaskCanceledException)
        {
            return (false, "License server timed out.");
        }
    }

    /// <summary>
    /// Build-unlock key for the functional build gate: hands back the seal key carried in the signed
    /// <paramref name="token"/>, but only after the native core re-verifies the token's signature.
    /// Null = native unavailable or token not authentic. The build aborts when this is null on a sealed
    /// build. (Exposed here because <c>NativeLicense</c> is internal to this assembly.)
    /// </summary>
    public static string? GetBuildUnlock(string? token) => NativeLicense.Unlock(token);

    private record ErrorDto(string? Error);
}
