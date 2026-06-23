// gc_auth.dll — native (hardened) ONLINE license core for GustavosClothes.
//
// Online-only by design: the server (Cloudflare worker) is the sole authority. The client sends
// key+hwid, and the server's verdict comes back as an ECDSA-P256-signed token that THIS DLL verifies
// against the embedded public key (GC_PUBKEY) and binds to this machine + key — so a bare HTTP 200
// from a spoofed/redirected server (e.g. hosts-file or a proxied workers.dev clone) is NOT enough to
// grant a licence. Moving the HWID derivation + HTTP validate + signature check into native code
// raises the reverse-engineering bar (pair with the GustavosProtector obfuscator). If the server is
// unreachable, validation FAILS (no offline fallback — by product decision).
// REQUIRES the worker's SIGNING_KEY secret to be configured (an unsigned response is rejected).
//
// MUST byte-for-byte match the C# HWID or live licenses break:
//   HWID = UPPER(hex(SHA256(UTF8( Win32_Processor.ProcessorId
//                               + Win32_BaseBoard.SerialNumber
//                               + Win32_DiskDrive.SerialNumber ))))[0..32]
//
// Build: x64 DLL. Links bcrypt, winhttp, ole32, oleaut32, wbemuuid, crypt32.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <bcrypt.h>
#include <winhttp.h>
#include <wbemidl.h>
#include <comdef.h>
#include <wincrypt.h>
#include <string>
#include <vector>
#include <ctime>

#pragma comment(lib, "bcrypt.lib")
#pragma comment(lib, "winhttp.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "wbemuuid.lib")
#pragma comment(lib, "crypt32.lib")

#ifndef STATUS_SUCCESS
#define STATUS_SUCCESS ((NTSTATUS)0x00000000L)
#endif

// ---- result struct shared with C# (sequential layout) -------------------------------------------
extern "C" struct GcAuthResult {
    int       isValid;       // 1 = valid
    int       isOffline;     // always 0 (online-only)
    int       tier;          // 0 None, 1 Basic, 2 Pro (C# LicenseTier ordinal)
    long long expiresUnix;   // license expiry, unix seconds (0 = none)
    wchar_t   username[128];
    wchar_t   token[4096];   // server token (unused offline; kept for forward-compat)
    wchar_t   error[256];
};

// ---- helpers ------------------------------------------------------------------------------------
static std::string Trim(const std::string& s) {
    size_t a = s.find_first_not_of(" \t\r\n");
    if (a == std::string::npos) return "";
    size_t b = s.find_last_not_of(" \t\r\n");
    return s.substr(a, b - a + 1);
}
static std::wstring Widen(const std::string& s) {
    if (s.empty()) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), nullptr, 0);
    std::wstring w(n, 0);
    MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), &w[0], n);
    return w;
}
static std::string Narrow(const std::wstring& w) {
    if (w.empty()) return "";
    int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), nullptr, 0, nullptr, nullptr);
    std::string s(n, 0);
    WideCharToMultiByte(CP_UTF8, 0, w.c_str(), (int)w.size(), &s[0], n, nullptr, nullptr);
    return s;
}
static std::string ToUpperHex(const BYTE* p, size_t n) {
    static const char* H = "0123456789ABCDEF";
    std::string out; out.reserve(n * 2);
    for (size_t i = 0; i < n; i++) { out.push_back(H[p[i] >> 4]); out.push_back(H[p[i] & 0xF]); }
    return out;
}
static bool Sha256(const BYTE* data, size_t len, BYTE out[32]) {
    BCRYPT_ALG_HANDLE alg = nullptr; BCRYPT_HASH_HANDLE h = nullptr; bool ok = false;
    if (BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0) == STATUS_SUCCESS) {
        if (BCryptCreateHash(alg, &h, nullptr, 0, nullptr, 0, 0) == STATUS_SUCCESS) {
            if (BCryptHashData(h, (PUCHAR)data, (ULONG)len, 0) == STATUS_SUCCESS &&
                BCryptFinishHash(h, out, 32, 0) == STATUS_SUCCESS) ok = true;
            BCryptDestroyHash(h);
        }
        BCryptCloseAlgorithmProvider(alg, 0);
    }
    return ok;
}

// ---- token signature verification (ECDSA P-256) -------------------------------------------------
// Embedded SERVER public key (raw X||Y, 64 bytes). The Cloudflare worker signs every verdict with
// the matching SIGNING_KEY private key; the client verifies it here. Public key only → not secret.
// Derived from Backend/SIGNING_KEY.private.txt — regenerate BOTH together (generate-keypair.ps1).
static const BYTE GC_PUBKEY[64] = {
    // X
    0x4D, 0xF1, 0xD2, 0x4F, 0xC8, 0x8E, 0x2F, 0x53, 0x5A, 0xE3, 0xC2, 0x0A, 0x91, 0xF4, 0xC7, 0x4A,
    0x20, 0x4F, 0x1E, 0x01, 0xCF, 0xAF, 0x98, 0x95, 0xFD, 0x5D, 0xAA, 0x95, 0x5B, 0x37, 0x56, 0xE8,
    // Y
    0x39, 0xD0, 0x44, 0xF4, 0xF3, 0x57, 0x10, 0x74, 0xB0, 0x22, 0x6F, 0x14, 0x02, 0x7D, 0x6D, 0x4C,
    0xD9, 0x67, 0x01, 0x7F, 0x9B, 0x44, 0x3F, 0xFF, 0x31, 0xAB, 0xA8, 0xC6, 0x70, 0x25, 0x1B, 0x1D,
};

// base64url (RFC 4648 §5, no padding) → bytes. Returns false on any invalid character.
static bool B64UrlDecode(const std::string& in, std::vector<BYTE>& out) {
    auto val = [](char c) -> int {
        if (c >= 'A' && c <= 'Z') return c - 'A';
        if (c >= 'a' && c <= 'z') return c - 'a' + 26;
        if (c >= '0' && c <= '9') return c - '0' + 52;
        if (c == '-') return 62;
        if (c == '_') return 63;
        return -1;
    };
    out.clear();
    int buf = 0, bits = 0;
    for (char c : in) {
        if (c == '=') break;            // tolerate stray padding
        int v = val(c);
        if (v < 0) return false;
        buf = (buf << 6) | v; bits += 6;
        if (bits >= 8) { bits -= 8; out.push_back((BYTE)((buf >> bits) & 0xFF)); }
    }
    return true;
}

// Verify an ECDSA P-256 signature (raw r||s, 64 bytes) over hash32 using the embedded public key.
static bool EccVerifyP256(const BYTE* hash32, const BYTE* sig64) {
    struct { BCRYPT_ECCKEY_BLOB hdr; BYTE xy[64]; } blob;
    blob.hdr.dwMagic = BCRYPT_ECDSA_PUBLIC_P256_MAGIC;
    blob.hdr.cbKey   = 32;
    memcpy(blob.xy, GC_PUBKEY, 64);
    BCRYPT_ALG_HANDLE alg = nullptr; BCRYPT_KEY_HANDLE key = nullptr; bool ok = false;
    if (BCryptOpenAlgorithmProvider(&alg, BCRYPT_ECDSA_P256_ALGORITHM, nullptr, 0) == STATUS_SUCCESS) {
        if (BCryptImportKeyPair(alg, nullptr, BCRYPT_ECCPUBLIC_BLOB, &key,
                                (PUCHAR)&blob, sizeof(blob), 0) == STATUS_SUCCESS) {
            ok = BCryptVerifySignature(key, nullptr, (PUCHAR)hash32, 32,
                                       (PUCHAR)sig64, 64, 0) == STATUS_SUCCESS;
            BCryptDestroyKey(key);
        }
        BCryptCloseAlgorithmProvider(alg, 0);
    }
    return ok;
}

// Verify a server token "base64url(payloadJson).base64url(rawSig)". On success returns the decoded
// payload JSON so the caller can read the SIGNED verdict (tier/expiry/hwid/key/product).
static bool VerifyToken(const std::string& token, std::string& payloadJsonOut) {
    size_t dot = token.find('.');
    if (dot == std::string::npos || dot == 0 || dot + 1 >= token.size()) return false;
    std::vector<BYTE> payload, sig;
    if (!B64UrlDecode(token.substr(0, dot), payload)) return false;
    if (!B64UrlDecode(token.substr(dot + 1), sig))    return false;
    if (payload.empty() || sig.size() != 64) return false;
    BYTE hash[32];
    if (!Sha256(payload.data(), payload.size(), hash)) return false;
    if (!EccVerifyP256(hash, sig.data())) return false;
    payloadJsonOut.assign((const char*)payload.data(), payload.size());
    return true;
}

static bool EqualsIgnoreCase(const std::string& a, const std::string& b) {
    if (a.size() != b.size()) return false;
    for (size_t i = 0; i < a.size(); i++)
        if (tolower((unsigned char)a[i]) != tolower((unsigned char)b[i])) return false;
    return true;
}

// ---- HWID (WMI) — must match C# HwidProvider exactly ---------------------------------------------
static std::string WmiFirst(IWbemServices* svc, const wchar_t* cls, const wchar_t* prop) {
    std::wstring query = std::wstring(L"SELECT ") + prop + L" FROM " + cls;
    IEnumWbemClassObject* en = nullptr;
    std::string result;
    if (SUCCEEDED(svc->ExecQuery(_bstr_t(L"WQL"), _bstr_t(query.c_str()),
        WBEM_FLAG_FORWARD_ONLY | WBEM_FLAG_RETURN_IMMEDIATELY, nullptr, &en)) && en) {
        IWbemClassObject* obj = nullptr; ULONG ret = 0;
        if (en->Next(WBEM_INFINITE, 1, &obj, &ret) == S_OK && obj) {
            VARIANT v; VariantInit(&v);
            if (SUCCEEDED(obj->Get(prop, 0, &v, nullptr, nullptr)) && v.vt == VT_BSTR && v.bstrVal)
                result = Trim(Narrow(v.bstrVal));
            VariantClear(&v);
            obj->Release();
        }
        en->Release();
    }
    return result;
}
static std::string GetHwidNarrow() {
    std::string raw;
    bool didInit = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
    CoInitializeSecurity(nullptr, -1, nullptr, nullptr, RPC_C_AUTHN_LEVEL_DEFAULT,
        RPC_C_IMP_LEVEL_IMPERSONATE, nullptr, EOAC_NONE, nullptr);
    IWbemLocator* loc = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_WbemLocator, nullptr, CLSCTX_INPROC_SERVER,
        IID_IWbemLocator, (LPVOID*)&loc)) && loc) {
        IWbemServices* svc = nullptr;
        if (SUCCEEDED(loc->ConnectServer(_bstr_t(L"ROOT\\CIMV2"), nullptr, nullptr, nullptr,
            0, nullptr, nullptr, &svc)) && svc) {
            CoSetProxyBlanket(svc, RPC_C_AUTHN_WINNT, RPC_C_AUTHZ_NONE, nullptr,
                RPC_C_AUTHN_LEVEL_CALL, RPC_C_IMP_LEVEL_IMPERSONATE, nullptr, EOAC_NONE);
            raw += WmiFirst(svc, L"Win32_Processor", L"ProcessorId");
            raw += WmiFirst(svc, L"Win32_BaseBoard", L"SerialNumber");
            raw += WmiFirst(svc, L"Win32_DiskDrive", L"SerialNumber");
            svc->Release();
        }
        loc->Release();
    }
    if (didInit) CoUninitialize();
    BYTE digest[32];
    if (!Sha256((const BYTE*)raw.data(), raw.size(), digest)) return "";
    return ToUpperHex(digest, 32).substr(0, 32);
}

// ---- minimal JSON string-field extraction (server response is a flat object) --------------------
static std::string JsonStr(const std::string& json, const char* key) {
    std::string needle = std::string("\"") + key + "\"";
    size_t k = json.find(needle);
    if (k == std::string::npos) return "";
    size_t c = json.find(':', k + needle.size());
    if (c == std::string::npos) return "";
    size_t i = c + 1;
    while (i < json.size() && (json[i] == ' ' || json[i] == '\t')) i++;
    if (i >= json.size()) return "";
    if (json[i] == '"') {
        size_t end = json.find('"', i + 1);
        if (end == std::string::npos) return "";
        return json.substr(i + 1, end - i - 1);
    }
    if (json.compare(i, 4, "null") == 0) return "";
    size_t end = json.find_first_of(",}", i);
    return Trim(json.substr(i, (end == std::string::npos ? json.size() : end) - i));
}

// ISO-8601 → unix seconds UTC (0 if empty/unparseable). For the expiry display only.
static long long IsoToUnix(const std::string& s) {
    if (s.size() < 19) return 0;
    int Y, M, D, h, m, sec;
    if (sscanf_s(s.c_str(), "%d-%d-%dT%d:%d:%d", &Y, &M, &D, &h, &m, &sec) != 6) return 0;
    std::tm t = {}; t.tm_year = Y - 1900; t.tm_mon = M - 1; t.tm_mday = D;
    t.tm_hour = h; t.tm_min = m; t.tm_sec = sec;
    return (long long)_mkgmtime(&t);
}

// ---- tier mapping → C# LicenseTier ordinal (None=0, Basic=1, Pro=2) ------------------------------
static int TierToInt(const std::string& tier) {
    std::string t = tier; for (auto& c : t) c = (char)tolower(c);
    if (t == "pro" || t == "lifetime") return 2;   // "lifetime" = Pro with no expiry
    if (t == "basic") return 1;
    return 0;
}
static void SetError(GcAuthResult* r, const wchar_t* msg) {
    if (!r) return; r->isValid = 0; wcsncpy_s(r->error, msg, _TRUNCATE);
}
static std::string JsonEscape(const std::string& s) {
    std::string o; for (char c : s) { if (c == '"' || c == '\\') o.push_back('\\'); o.push_back(c); }
    return o;
}

// ---- WinHTTP POST JSON --------------------------------------------------------------------------
static bool HttpPostJson(const std::wstring& url, const std::string& body,
                         std::string& outBody, DWORD& outStatus) {
    URL_COMPONENTS uc = {}; uc.dwStructSize = sizeof(uc);
    wchar_t host[256] = {0}, path[2048] = {0};
    uc.lpszHostName = host; uc.dwHostNameLength = 255;
    uc.lpszUrlPath  = path; uc.dwUrlPathLength  = 2047;
    if (!WinHttpCrackUrl(url.c_str(), 0, 0, &uc)) return false;
    bool https = (uc.nScheme == INTERNET_SCHEME_HTTPS);
    HINTERNET hs = WinHttpOpen(L"GustavosClothes/1.0", WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
        WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!hs) return false;
    bool ok = false;
    if (HINTERNET hc = WinHttpConnect(hs, host, uc.nPort, 0)) {
        if (HINTERNET hr = WinHttpOpenRequest(hc, L"POST", path, nullptr, WINHTTP_NO_REFERER,
            WINHTTP_DEFAULT_ACCEPT_TYPES, https ? WINHTTP_FLAG_SECURE : 0)) {
            const wchar_t* hdr = L"Content-Type: application/json\r\n";
            if (WinHttpSendRequest(hr, hdr, (DWORD)-1, (LPVOID)body.data(), (DWORD)body.size(),
                                   (DWORD)body.size(), 0) &&
                WinHttpReceiveResponse(hr, nullptr)) {
                DWORD sc = 0, scl = sizeof(sc);
                WinHttpQueryHeaders(hr, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                    WINHTTP_HEADER_NAME_BY_INDEX, &sc, &scl, WINHTTP_NO_HEADER_INDEX);
                outStatus = sc;
                DWORD avail = 0;
                do {
                    avail = 0; WinHttpQueryDataAvailable(hr, &avail);
                    if (avail) {
                        std::vector<char> buf(avail + 1, 0); DWORD read = 0;
                        if (WinHttpReadData(hr, buf.data(), avail, &read)) outBody.append(buf.data(), read);
                    }
                } while (avail > 0);
                ok = true;
            }
            WinHttpCloseHandle(hr);
        }
        WinHttpCloseHandle(hc);
    }
    WinHttpCloseHandle(hs);
    return ok;
}

// ---- exported API -------------------------------------------------------------------------------
extern "C" __declspec(dllexport) int gc_get_hwid(wchar_t* out, int outLen) {
    std::wstring h = Widen(GetHwidNarrow());
    if (out && outLen > 0) wcsncpy_s(out, outLen, h.c_str(), _TRUNCATE);
    return (int)h.size();
}

// Online validate. apiBase like "https://...workers.dev". Fills *result. Network failure = invalid.
extern "C" __declspec(dllexport) int gc_validate(const wchar_t* licenseKeyW, const wchar_t* /*cachedTokenW*/,
        const wchar_t* apiBaseW, const wchar_t* productW, GcAuthResult* result) {
    if (!result) return -1;
    memset(result, 0, sizeof(GcAuthResult));

    std::string key     = Narrow(licenseKeyW ? licenseKeyW : L"");
    std::string apiBase = Narrow(apiBaseW ? apiBaseW : L"");
    std::string product = Narrow(productW ? productW : L"");
    while (!apiBase.empty() && apiBase.back() == '/') apiBase.pop_back();
    std::string hwid = GetHwidNarrow();

    std::string body = "{\"key\":\"" + JsonEscape(key) + "\",\"hwid\":\"" + JsonEscape(hwid) +
                       "\",\"product\":\"" + JsonEscape(product) + "\"}";
    std::string resp; DWORD status = 0;
    bool sent = HttpPostJson(Widen(apiBase + "/api/license/validate"), body, resp, status);

    if (sent && status >= 200 && status < 300) {
        // INTEGRITY GATE: a 200 is NOT enough — the verdict must be carried by a token whose ECDSA
        // signature verifies against the embedded server public key AND is bound to THIS machine and
        // key. This defeats a spoofed/redirected server (hosts-file, MITM proxy) that just answers 200.
        std::string token = JsonStr(resp, "token");
        std::string payload;
        if (token.empty() || !VerifyToken(token, payload)) {
            SetError(result, L"Lizenz-Signatur ungültig (Server nicht authentisch?).");
            return 0;
        }
        // Bind the signed verdict to the requesting machine + key (anti-replay across devices/keys).
        if (!EqualsIgnoreCase(JsonStr(payload, "hwid"), hwid)) {
            SetError(result, L"Lizenz-Token gehört zu einem anderen Gerät."); return 0;
        }
        if (JsonStr(payload, "key") != key) {
            SetError(result, L"Lizenz-Token passt nicht zum Schlüssel."); return 0;
        }
        std::string tProd = JsonStr(payload, "product");
        if (!product.empty() && !tProd.empty() && tProd != product) {
            SetError(result, L"Lizenz ist nicht für dieses Programm gültig."); return 0;
        }
        // Verdict fields come from the SIGNED payload, never the unauthenticated outer JSON.
        result->expiresUnix = IsoToUnix(JsonStr(payload, "expiresAt"));
        if (result->expiresUnix > 0 && result->expiresUnix < (long long)time(nullptr)) {
            SetError(result, L"Lizenz ist abgelaufen."); return 0;
        }
        result->isValid = 1; result->isOffline = 0;
        result->tier = TierToInt(JsonStr(payload, "tier"));
        wcsncpy_s(result->username, Widen(JsonStr(payload, "username")).c_str(), _TRUNCATE);
        wcsncpy_s(result->token,    Widen(token).c_str(), _TRUNCATE);
        return 0;
    }
    if (sent && status != 0) {
        std::string e = JsonStr(resp, "error");
        SetError(result, Widen(e.empty() ? std::string("Lizenz ungültig.") : e).c_str());
        return 0;
    }
    // No offline fallback (by product decision): unreachable server = not validated.
    SetError(result, L"Lizenzserver nicht erreichbar. Internetverbindung prüfen.");
    return 0;
}

// Build-unlock gate. Given the server token captured at login, RE-VERIFY its ECDSA signature here in
// native code and, only if valid, hand back the embedded "unlock" secret (the AES key for the build
// seal). The managed build uses it to decrypt a sealed resource it needs — so patching the managed
// login check is worthless: without a genuinely server-signed token there is no key, the seal stays
// encrypted, and the build can't run. A forged/edited token fails the signature → returns 0.
extern "C" __declspec(dllexport) int gc_unlock(const wchar_t* tokenW, wchar_t* out, int outLen) {
    if (!out || outLen <= 0) return 0;
    out[0] = 0;
    std::string token = Narrow(tokenW ? tokenW : L"");
    std::string payload;
    if (token.empty() || !VerifyToken(token, payload)) return 0;   // not authentic → no key
    // Bind to THIS machine too: a valid token lifted from another PC must not unlock the build here.
    if (!EqualsIgnoreCase(JsonStr(payload, "hwid"), GetHwidNarrow())) return 0;
    std::string unlock = JsonStr(payload, "unlock");
    if (unlock.empty()) return 0;
    std::wstring w = Widen(unlock);
    wcsncpy_s(out, outLen, w.c_str(), _TRUNCATE);
    return (int)w.size();
}

BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID) { return TRUE; }
