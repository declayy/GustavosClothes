# GustavosClothes — License Generator
# Erzeugt einen oder mehrere Lizenz-Keys über den geschützten Worker-Endpoint.
#
# Einrichtung (einmalig):
#   1. Setze unten $AdminSecret auf denselben Wert wie das ADMIN_SECRET im Cloudflare Worker.
#      (Besser: als Umgebungsvariable GC_ADMIN_SECRET setzen, dann musst du ihn hier nicht eintragen.)
#   2. Falls deine Worker-URL abweicht, $ApiBase anpassen.
#
# Aufruf-Beispiele:
#   .\new-license.ps1                              -> 1x pro, lifetime
#   .\new-license.ps1 -Tier basic -Count 5         -> 5x basic, lifetime
#   .\new-license.ps1 -Username "Max" -ExpiresAt "2027-06-06"

param(
    [ValidateSet("basic", "pro")]
    [string]$Tier = "pro",
    [string]$Username = "",
    [string]$ExpiresAt = "",      # leer = lifetime, sonst z.B. 2027-06-06
    [int]$Count = 1
)

$ApiBase = "https://broken-shape-80af.declay.workers.dev"

# Admin-Secret: bevorzugt aus Umgebungsvariable, sonst hier eintragen.
$AdminSecret = $env:GC_ADMIN_SECRET
if ([string]::IsNullOrEmpty($AdminSecret)) {
    $AdminSecret = "HIER_DEIN_ADMIN_SECRET_EINTRAGEN"
}

if ($AdminSecret -eq "HIER_DEIN_ADMIN_SECRET_EINTRAGEN") {
    Write-Host "FEHLER: Admin-Secret nicht gesetzt. Trage es im Skript ein oder setze die Umgebungsvariable GC_ADMIN_SECRET." -ForegroundColor Red
    exit 1
}

$payload = @{
    tier  = $Tier
    count = $Count
}
# username immer mitschicken: die Spalte ist in Supabase NOT NULL. Fehlte sie im
# Payload, wies Postgres die Zeile ab und der Worker meldete nur "Failed to create".
$payload.username = if ([string]::IsNullOrEmpty($Username)) { "unbenannt" } else { $Username }
if (-not [string]::IsNullOrEmpty($ExpiresAt)) { $payload.expiresAt = $ExpiresAt }

try {
    $response = Invoke-RestMethod -Uri "$ApiBase/api/license/create" -Method Post `
        -Headers @{ "X-Admin-Secret" = $AdminSecret; "Content-Type" = "application/json" } `
        -Body ($payload | ConvertTo-Json)

    if ($response.success) {
        Write-Host ""
        Write-Host "Erstellt ($Tier, $(if($ExpiresAt){"bis $ExpiresAt"}else{"lifetime"})):" -ForegroundColor Green
        foreach ($k in $response.keys) { Write-Host "  $k" -ForegroundColor Cyan }
        Write-Host ""
    }
    else {
        Write-Host "Antwort: $($response | ConvertTo-Json)" -ForegroundColor Yellow
    }
}
catch {
    Write-Host "FEHLER beim Erstellen: $($_.Exception.Message)" -ForegroundColor Red
    if ($_.ErrorDetails.Message) { Write-Host $_.ErrorDetails.Message -ForegroundColor Red }
}
