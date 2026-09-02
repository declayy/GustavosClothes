# GustavosClothes — obfuscated single-file build (GC only).
# Mirrors Tools\build_release.ps1 Build-One, scoped to GustavosClothes.App. All paths resolve from
# this script so the protected release cannot silently build from a stale developer drive.
$ErrorActionPreference = "Stop"
$root    = (Resolve-Path (Join-Path $PSScriptRoot "..\")).Path
$cli     = "$root\Tools\ConfuserEx\Confuser.CLI.exe"
# Aelteres, SELBST-ENTHALTENES GustavosCrypt (kein GustavosCrypt.Runtime-Dep -> single-file-tauglich).
# Das neuere aus GustavosProtector injiziert eine externe GustavosCrypt.Runtime.dll, die in einer
# Single-File-Exe fehlt -> FileNotFoundException beim Start. Token-Verschluesselung kann beide.
$gcrypt  = "$root\Tools\GustavosCrypt\GustavosCrypt.dll"
$dotnet  = "dotnet"
$release = Join-Path (Split-Path $root -Parent) "ProductionReady"
$rid     = "win-x64"
$kw      = "license,licence,valid,verify,activate,key,hwid,token,sign,auth,check"

$Proj        = "$root\GustavosClothes.App\GustavosClothes.App.csproj"
$Crproj      = "$root\Tools\GC_bin.generated.crproj"
$ConfusedDir = "$root\Tools\ConfusedBin"
$OutName     = "GustavosClothes.exe"

$projDir = Split-Path $Proj
$binDir  = "$projDir\bin\Release\net10.0-windows\$rid"

if (-not (Test-Path $release)) { New-Item -ItemType Directory -Path $release | Out-Null }

Write-Host "=== [0/5] Generate token literal from release.token ===" -ForegroundColor Cyan
$placeholder = "PASTE_FINE_GRAINED_READONLY_PAT_HERE"
$tokenFile   = "$projDir\Updater\release.token"
$genFile     = "$projDir\Updater\ReleaseTokenValue.g.cs"
$tok = $placeholder
if (Test-Path $tokenFile) {
    $raw = (Get-Content $tokenFile -Raw).Trim()
    if ($raw -and $raw -ne $placeholder) { $tok = $raw }
}
$tokEsc = $tok -replace '\\', '\\' -replace '"', '\"'
$gen = @"
// AUTO-GENERATED from Updater\release.token at build time - do not edit by hand.
namespace GustavosClothes.App.Updater;

internal static partial class ReleaseToken
{
    public const string Value = "$tokEsc";
}
"@
Set-Content -Path $genFile -Value $gen -Encoding UTF8
$mode = if ($tok -eq $placeholder) { "PLACEHOLDER -> public mode" } else { "real token -> will be obfuscated" }
Write-Host "  token literal generated (length $($tok.Length), $mode)"

Write-Host "=== [1/5] Clean + build self-contained ===" -ForegroundColor Cyan
foreach ($d in @("$projDir\bin\Release", "$projDir\obj\Release")) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue }
}
dotnet build $Proj -c Release -r $rid --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true | Out-Null
if ($LASTEXITCODE -ne 0) { throw "build failed" }

Write-Host "=== [2/5] ConfuserEx ===" -ForegroundColor Cyan
if (Test-Path $ConfusedDir) { Remove-Item "$ConfusedDir\*" -Recurse -Force -ErrorAction SilentlyContinue }
$crprojText = @"
<?xml version="1.0" encoding="utf-8"?>
<project outputDir="$ConfusedDir" baseDir="$binDir" xmlns="http://confuser.codeplex.com">
  <rule pattern="true" preset="none" inherit="false">
    <protection id="anti ildasm" />
    <protection id="ctrl flow"><argument name="type" value="Switch" /><argument name="predicate" value="Normal" /><argument name="intensity" value="80" /><argument name="depth" value="8" /></protection>
  </rule>
  <module path="GustavosClothes.App.dll" />
  <module path="GustavosClothes.License.dll" />
</project>
"@
Set-Content -Path $Crproj -Value $crprojText -Encoding UTF8
$before = Get-Date
try { & $cli $Crproj } catch {} finally { Remove-Item $Crproj -Force -ErrorAction SilentlyContinue }
Start-Sleep -Milliseconds 300
$fresh = Get-ChildItem "$ConfusedDir\*.dll" -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $before.AddMinutes(-5) }
if (-not $fresh) { throw "confuser produced no fresh output" }
Write-Host ("  ConfusedBin: " + (($fresh | ForEach-Object { $_.Name }) -join ', '))

Write-Host "=== [3/5] GustavosCrypt passes ===" -ForegroundColor Cyan
Get-ChildItem "$ConfusedDir\*.dll" | ForEach-Object {
    $orig = Join-Path $binDir $_.Name
    $gcOut = & $dotnet $gcrypt $_.FullName $_.FullName --only-original $orig --antidebug --antitamper --protect-keywords $kw 2>&1
    if ($LASTEXITCODE -ne 0) { Write-Host ($gcOut | Out-String); throw "GustavosCrypt failed on $($_.Name)" }
    Write-Host "  GustavosCrypt $($_.Name): ok"
}

Write-Host "=== [4/5] Copy protected DLLs over bin + obj ===" -ForegroundColor Cyan
$objDir = $binDir -replace '\\bin\\', '\obj\'
Get-ChildItem "$ConfusedDir\*.dll" | ForEach-Object {
    Copy-Item $_.FullName -Destination (Join-Path $binDir $_.Name) -Force
    $od = Join-Path $objDir $_.Name
    if (Test-Path $od) { Copy-Item $_.FullName -Destination $od -Force }
}

Write-Host "=== [5/5] Publish single-file (no rebuild) ===" -ForegroundColor Cyan
if (Test-Path "$binDir\publish") { Remove-Item "$binDir\publish" -Recurse -Force }
dotnet publish $Proj -c Release -r $rid --self-contained --no-build -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true | Out-Null
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

$exe = Get-ChildItem "$binDir\publish\*.exe" | Sort-Object Length -Descending | Select-Object -First 1
if (-not $exe) { throw "no exe found in publish" }
Copy-Item $exe.FullName -Destination (Join-Path $release $OutName) -Force
Write-Host ("DONE -> $release\$OutName ({0} MB)" -f [math]::Round($exe.Length/1MB)) -ForegroundColor Green
