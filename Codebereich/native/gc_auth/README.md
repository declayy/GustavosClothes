# gc_auth — native hardened ONLINE license core

Moves the security-critical auth into native C++ (gc_auth.dll) so it can't be patched in IL.
**Online-only by design** — the server (Cloudflare worker) is the sole authority; there is **no
offline token** to forge. The C# (`GustavosClothes.License`) calls it via P/Invoke and falls back to
the managed online check if the DLL is missing/errors, so the app is never bricked.

## What's native
- **HWID** — `SHA256(Win32_Processor.ProcessorId + Win32_BaseBoard.SerialNumber + Win32_DiskDrive.SerialNumber)` → upper-hex[0..32] (WMI via COM). Byte-for-byte identical to the C# `HwidProvider`.
- **Online validate** — WinHTTP POST `{apiBase}/api/license/validate` `{key,hwid,product}`; the verdict must arrive as an **ECDSA-P256-signed token** which is verified against the embedded public key (`GC_PUBKEY`) and bound to this machine + key. A bare HTTP 200 from a spoofed/redirected server is rejected. If the server is unreachable, validation **fails** (no offline fallback).

## Build (needs VS Build Tools "Desktop development with C++" + CMake)
```powershell
cd native/gc_auth
powershell -ExecutionPolicy Bypass -File build.ps1
```
Builds `gc_auth.dll` (x64, static CRT — no VC++ redist) and copies it next to the app. The release
builder (`Tools/build_release.ps1`) ships it next to `GustavosClothes.exe`.

To rebuild manually:
```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe" -S native\gc_auth -B native\gc_auth\build -G "Visual Studio 17 2022" -A x64
cmake --build native\gc_auth\build --config Release
```

## Verified (2026-06-14, on this machine)
- HWID `gc_get_hwid` == C# algorithm exactly → existing licenses keep working.
- `gc_validate` with a dummy key reached the real worker and returned `Invalid license key.` (no crash → WinHTTP + JSON + struct/ABI all correct).
- App launches + logs in through the native path.
- Exports: `gc_get_hwid`, `gc_validate`.

## Hardening: remove the managed fallback (after a REAL key validates online)
The managed fallback keeps an HTTP validate in IL. Once native is proven on a real key, you can make
`gc_auth.dll` mandatory (fail closed if `NativeLicense.Available` is false) so ONLY native decides.
Then obfuscate with GustavosProtector. NOTE: native still returns a bool to C#; for real strength,
also gate something functional on it (e.g. decrypt a required asset only when valid).

## Secrets
The DLL embeds only the **public** key (`GC_PUBKEY`, not secret) to verify the server's signature.
The matching **private** key lives only as the worker's `SIGNING_KEY` secret. Two hard requirements:
- The worker's `SIGNING_KEY` **must** be set — without it the server returns an unsigned response and
  the client rejects every login.
- If you ever regenerate the key pair (`generate-keypair.ps1`), update **both** the worker secret
  **and** `GC_PUBKEY` in `gc_auth.cpp`, then rebuild the DLL.
