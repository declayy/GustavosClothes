using System.Reflection;
using System.Runtime.InteropServices;

namespace GustavosClothes.License;

/// <summary>
/// Thin P/Invoke wrapper around the native hardened auth core (gc_auth.dll). The native code does the
/// HWID derivation and the online HTTP validate — i.e. the parts an attacker would patch in IL.
/// gc_auth.dll is embedded as a resource in THIS assembly and extracted+loaded at runtime (see the
/// static ctor / DllImportResolver), so it ships inside the single-file exe and can't be swapped. If
/// it is missing/errors, the methods return null and validation is fail-closed (no managed fallback).
/// </summary>
internal static class NativeLicense
{
    // ── Single-file loading ────────────────────────────────────────────────────
    // gc_auth.dll is embedded as a resource in THIS assembly (see the .csproj) so it travels
    // inside the single-file exe instead of sitting loose on disk. On the first P/Invoke we extract
    // it to a private temp folder and load it. Embedded-only on purpose: there is no "load a
    // gc_auth.dll sitting next to the exe" path, so the auth core can't be swapped for a stub.
    static NativeLicense()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeLicense).Assembly, ResolveNative);
    }

    private static IntPtr _nativeHandle;
    private static readonly object _loadGate = new();

    private static IntPtr ResolveNative(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.StartsWith("gc_auth", StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero; // not ours → default resolution
        lock (_loadGate)
        {
            if (_nativeHandle != IntPtr.Zero) return _nativeHandle;
            _nativeHandle = LoadEmbeddedNative();
            return _nativeHandle;
        }
    }

    private static IntPtr LoadEmbeddedNative()
    {
        try
        {
            var asm = typeof(NativeLicense).Assembly;
            // Prefer the named resource; fall back to scanning for a PE ("MZ") resource so this keeps
            // working even if the obfuscator renames the resource.
            byte[]? dll = ReadResource(asm, "gc_auth.dll") ?? ScanForPeResource(asm);
            if (dll == null || dll.Length < 1024) return IntPtr.Zero;

            var dir = Path.Combine(Path.GetTempPath(), "gc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "gc_auth.dll");
            File.WriteAllBytes(file, dll);
            var handle = NativeLibrary.Load(file);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(dir, true); } catch { } };
            return handle;
        }
        catch { return IntPtr.Zero; }
    }

    private static byte[]? ReadResource(Assembly asm, string suffix)
    {
        var name = Array.Find(asm.GetManifestResourceNames(),
            n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        if (name == null) return null;
        using var s = asm.GetManifestResourceStream(name);
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static byte[]? ScanForPeResource(Assembly asm)
    {
        foreach (var name in asm.GetManifestResourceNames())
        {
            using var s = asm.GetManifestResourceStream(name);
            if (s == null) continue;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes.Length > 1024 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z')
                return bytes;
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct GcAuthResult
    {
        public int isValid;
        public int isOffline;
        public int tier;
        public long expiresUnix;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string username;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 4096)] public string token;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string error;
    }

    [DllImport("gc_auth.dll", CharSet = CharSet.Unicode)]
    private static extern int gc_get_hwid([Out] char[] buffer, int len);

    [DllImport("gc_auth.dll", CharSet = CharSet.Unicode)]
    private static extern int gc_validate(string licenseKey, string? cachedToken, string apiBase,
                                          string? product, out GcAuthResult result);

    [DllImport("gc_auth.dll", CharSet = CharSet.Unicode)]
    private static extern int gc_unlock(string token, [Out] char[] buffer, int len);

    /// <summary>True if gc_auth.dll loaded and answered. Cached after the first probe.</summary>
    private static bool? _available;
    public static bool Available
    {
        get
        {
            if (_available is { } v) return v;
            try { var b = new char[33]; gc_get_hwid(b, b.Length); _available = true; }
            catch { _available = false; }
            return _available.Value;
        }
    }

    public static string? GetHwid()
    {
        if (!Available) return null;
        try { var b = new char[64]; int n = gc_get_hwid(b, b.Length); return n > 0 ? new string(b, 0, System.Math.Min(n, 64)).TrimEnd('\0') : null; }
        catch { return null; }
    }

    /// <summary>Native validate (online + offline fallback). Null = native unavailable → use C#.</summary>
    public static LicenseResult? Validate(string licenseKey, string? cachedToken, string apiBase, string? product)
    {
        if (!Available) return null;
        try
        {
            if (gc_validate(licenseKey, cachedToken, apiBase, product, out var r) != 0) return null;
            return Map(r);
        }
        catch { return null; }
    }

    /// <summary>
    /// Build-unlock: hands back the seal key carried in the signed <paramref name="token"/>, but ONLY
    /// after the native core re-verifies the token's signature. Returns null if the token isn't
    /// authentic or the native core is unavailable. The managed build can't fabricate this — that's the
    /// point of the gate (see <c>GustavosClothes.Builder.BuildSeal</c>).
    /// </summary>
    public static string? Unlock(string? token)
    {
        if (string.IsNullOrEmpty(token) || !Available) return null;
        try
        {
            var b = new char[128];
            int n = gc_unlock(token, b, b.Length);
            return n > 0 ? new string(b, 0, System.Math.Min(n, b.Length)).TrimEnd('\0') : null;
        }
        catch { return null; }
    }

    private static LicenseResult Map(GcAuthResult r)
    {
        if (r.isValid == 0)
            return LicenseResult.Failure(string.IsNullOrEmpty(r.error) ? "Lizenz ungültig." : r.error.TrimEnd('\0'));

        // r.tier is the LicenseTier ordinal: 0 None, 1 Basic, 2 Pro (set by gc_auth's TierToInt).
        var tier = r.tier is >= 0 and <= 2 ? (LicenseTier)r.tier : LicenseTier.None;
        DateTime? expires = r.expiresUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(r.expiresUnix).UtcDateTime : null;
        return LicenseResult.Success(tier, (r.username ?? "").TrimEnd('\0'), expires,
            (r.token ?? "").TrimEnd('\0'), isOffline: r.isOffline != 0);
    }
}
