# GustavosClothes — Signing Key Pair Generator (ECDSA P-256)
# Erzeugt EINMALIG ein Schlüsselpaar für die offline-fähige, fälschungssichere Lizenzprüfung.
#
#   PRIVATE KEY  -> als Cloudflare-Secret "SIGNING_KEY" hinterlegen (NUR Server, GEHEIM!)
#   PUBLIC KEY   -> als rohe X||Y-Bytes (64) in den nativen Client einbetten:
#                   native/gc_auth/gc_auth.cpp -> GC_PUBKEY. Danach gc_auth.dll neu bauen. Nicht geheim.
#
# Ausführen:  .\generate-keypair.ps1

Add-Type -AssemblyName System.Security

$ec = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve]::CreateFromFriendlyName("nistP256"))

$privPkcs8 = $ec.ExportPkcs8PrivateKey()
$pubSpki   = $ec.ExportSubjectPublicKeyInfo()

$privB64 = [Convert]::ToBase64String($privPkcs8)
$pubB64  = [Convert]::ToBase64String($pubSpki)

Write-Host ""
Write-Host "================ PRIVATE KEY (Cloudflare Secret 'SIGNING_KEY') ================" -ForegroundColor Yellow
Write-Host $privB64 -ForegroundColor Red
Write-Host ""
Write-Host "================ PUBLIC KEY (in LicenseService.cs -> PublicKeyB64) ============" -ForegroundColor Yellow
Write-Host $pubB64 -ForegroundColor Cyan
Write-Host ""
Write-Host "WICHTIG: Den PRIVATE KEY niemals teilen oder ins Repo committen." -ForegroundColor Yellow
