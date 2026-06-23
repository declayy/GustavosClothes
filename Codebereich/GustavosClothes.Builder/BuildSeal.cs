using System.Security.Cryptography;
using System.Text;

namespace GustavosClothes.Builder;

/// <summary>
/// Functional anti-crack gate for the build. A small "seal" ships ENCRYPTED (AES-256-GCM) inside this
/// assembly. The AES key never appears anywhere in the binary — it only exists inside a genuinely
/// server-signed licence token, and is released by the native core (gc_auth.dll → gc_unlock) ONLY
/// after it re-verifies the token's signature. So: no valid licence → no key → the seal won't decrypt
/// → the build refuses to run. Patching the managed login check is pointless because there is no key
/// to fabricate, and the check is real cryptography, not a boolean.
///
/// If no seal resource is embedded the gate is inert (<see cref="IsSealed"/> = false), so unsealed dev
/// builds keep working. Seal layout: nonce(12) || tag(16) || ciphertext.
/// </summary>
public static class BuildSeal
{
    private const string ResourceSuffix = "build.seal";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("GCBUILD-OK-v1");

    /// <summary>True when a seal is embedded — i.e. this build enforces the licence gate.</summary>
    public static bool IsSealed => ReadSeal() != null;

    /// <summary>
    /// True if <paramref name="unlockKeyHex"/> (from the native core via the licence token) decrypts the
    /// embedded seal and the magic matches. False on any failure — wrong/absent key or a tampered seal.
    /// An unsealed build returns true (nothing to gate).
    /// </summary>
    public static bool TryUnlock(string? unlockKeyHex)
    {
        var seal = ReadSeal();
        if (seal == null) return true;                       // not sealed → nothing to gate
        if (string.IsNullOrWhiteSpace(unlockKeyHex)) return false;

        try
        {
            var key = Convert.FromHexString(unlockKeyHex.Trim());
            if (key.Length != 32 || seal.Length < 12 + 16 + Magic.Length) return false;

            var nonce = seal.AsSpan(0, 12).ToArray();
            var tag   = seal.AsSpan(12, 16).ToArray();
            var ct    = seal.AsSpan(28).ToArray();
            var pt    = new byte[ct.Length];

            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, ct, tag, pt);                 // throws on auth failure (wrong key/tampered)

            if (pt.Length < Magic.Length) return false;
            for (int i = 0; i < Magic.Length; i++) if (pt[i] != Magic[i]) return false;
            return true;
        }
        catch { return false; }
    }

    private static byte[]? ReadSeal()
    {
        var asm = typeof(BuildSeal).Assembly;
        var name = Array.Find(asm.GetManifestResourceNames(),
            n => n.EndsWith(ResourceSuffix, StringComparison.OrdinalIgnoreCase));
        if (name == null) return null;
        using var s = asm.GetManifestResourceStream(name);
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var b = ms.ToArray();
        return b.Length > 0 ? b : null;
    }
}
