param([string[]]$Only = @())   # e.g. -Only GC  (or GC,SM,GL); empty = build all
function Want($id) { return ($Only.Count -eq 0) -or ($Only -contains $id) }

# GHub obfuscated single-file release builder.
# Builds each INDEPENDENT GHub project (from its own Codebereich) into ITS OWN Productionready folder.
# Shared build infra only: ConfuserEx + GustavosCrypt live here (this is the obfuscation toolchain,
# i.e. GustavosProtector's engine). crproj files are generated on the fly so there are no hardcoded
# paths. ASCII-only on purpose (Windows PowerShell 5.1 reads it without BOM surprises).
$ErrorActionPreference = "Stop"
$tools     = "D:\GHub\GustavosClothes\Codebereich\Tools"
$cli       = "$tools\ConfuserEx\Confuser.CLI.exe"
$gcryptExe = "$tools\GustavosCrypt\GustavosCrypt.exe"
$rid       = "win-x64"
$kw        = "license,licence,valid,verify,activate,key,hwid,token,sign,auth,check"

function Build-One {
    param(
        [string]$Proj,            # full path to the .csproj
        [string[]]$Modules,       # managed DLLs to obfuscate
        [string]$OutDir,          # the project's Productionready folder
        [string]$OutName,         # final exe name
        [string[]]$Extra = @()    # extra publish items to copy alongside (e.g. GustavosMenu folder)
    )
    Write-Host "=== $OutName ===" -ForegroundColor Cyan
    $projDir  = Split-Path $Proj
    $binDir   = "$projDir\bin\Release\net10.0-windows\$rid"
    $objDir   = "$projDir\obj\Release\net10.0-windows\$rid"
    $confused = "$projDir\obj\Confused"

    # 0) clean compile (the pipeline overwrites DLLs in place; stale ones would double-process)
    foreach ($d in @("$projDir\bin\Release", "$projDir\obj\Release")) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
    if (Test-Path $confused) { Remove-Item $confused -Recurse -Force }
    New-Item -ItemType Directory -Path $confused | Out-Null

    # 1) self-contained single-file build
    dotnet build $Proj -c Release -r $rid --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "build failed: $Proj" }

    # 2) generate a crproj (correct baseDir/outputDir/modules) and run ConfuserEx
    $mods = ($Modules | ForEach-Object { "  <module path=`"$_`" />" }) -join "`r`n"
    $crproj = "$confused\gen.crproj"
@"
<?xml version="1.0" encoding="utf-8"?>
<project outputDir="$confused" baseDir="$binDir" xmlns="http://confuser.codeplex.com">
  <rule pattern="true" preset="none" inherit="false">
    <protection id="anti ildasm" />
    <protection id="ctrl flow"><argument name="type" value="Switch" /><argument name="predicate" value="Normal" /><argument name="intensity" value="80" /><argument name="depth" value="8" /></protection>
  </rule>
$mods
</project>
"@ | Out-File $crproj -Encoding utf8

    # Confuser.CLI ends with Console.ReadKey -> throws/exits non-zero in a non-interactive shell even
    # on success, so ignore the exit code and verify fresh output instead.
    $before = Get-Date
    try { & $cli $crproj } catch {}
    Start-Sleep -Milliseconds 200
    $fresh = Get-ChildItem "$confused\*.dll" -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $before.AddMinutes(-5) }
    if (-not $fresh) { throw "confuser produced no fresh output for $OutName" }

    # 2b) GustavosCrypt final passes on each obfuscated DLL (string crypto + runtime anti-tamper/debug)
    Get-ChildItem "$confused\*.dll" | ForEach-Object {
        $orig = Join-Path $binDir $_.Name
        $o = & $gcryptExe $_.FullName $_.FullName --only-original $orig --antidebug --antitamper --protect-keywords $kw 2>&1
        if ($LASTEXITCODE -ne 0) { Write-Host ($o | Out-String); throw "GustavosCrypt failed on $($_.Name)" }
        Write-Host "  GustavosCrypt $($_.Name): $($o -join ' | ')"
    }

    # 3) copy protected DLLs over bin AND obj (single-file bundles the ENTRY assembly from obj\)
    Get-ChildItem "$confused\*.dll" | ForEach-Object {
        Copy-Item $_.FullName (Join-Path $binDir $_.Name) -Force
        $od = Join-Path $objDir $_.Name
        if (Test-Path $od) { Copy-Item $_.FullName $od -Force }
    }

    # 4) bundle into single exe (no rebuild -> keeps obfuscated DLLs)
    if (Test-Path "$binDir\publish") { Remove-Item "$binDir\publish" -Recurse -Force }
    dotnet publish $Proj -c Release -r $rid --self-contained --no-build -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $Proj" }

    # 5) ship to the project's Productionready (clean it first; copy exe + any extras)
    $exe = Get-ChildItem "$binDir\publish\*.exe" | Sort-Object Length -Descending | Select-Object -First 1
    if (-not $exe) { throw "no exe in publish for $OutName" }
    if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }
    try { Get-ChildItem $OutDir -Force | Remove-Item -Recurse -Force -ErrorAction Stop }
    catch { throw "Kann '$OutDir' nicht leeren - laeuft '$OutName' gerade? Bitte schliessen und erneut bauen. ($($_.Exception.Message))" }
    Copy-Item $exe.FullName (Join-Path $OutDir $OutName) -Force
    foreach ($e in $Extra) {
        $srcE = Join-Path "$binDir\publish" $e
        if (Test-Path $srcE) { Copy-Item $srcE (Join-Path $OutDir $e) -Recurse -Force }
    }
    Write-Host "OK -> $OutDir\$OutName ($([math]::Round($exe.Length/1MB)) MB)" -ForegroundColor Green
}

if (-not (Test-Path "$tools\GustavosCrypt\GustavosCrypt.Runtime.dll")) { throw "GustavosCrypt.Runtime.dll missing in toolchain" }

if (Want "GC") {
Build-One -Proj "D:\GHub\GustavosClothes\Codebereich\GustavosClothes.App\GustavosClothes.App.csproj" `
          -Modules @("GustavosClothes.App.dll", "GustavosClothes.License.dll") `
          -OutDir "D:\GHub\GustavosClothes\Productionready" -OutName "GustavosClothes.exe"
}
if (Want "GL") {
Build-One -Proj "D:\GHub\GustavosLicences\Codebereich\LicenseGen\LicenseGen.csproj" `
          -Modules @("GustavosLicences.dll") `
          -OutDir "D:\GHub\GustavosLicences\Productionready" -OutName "GustavosLicences.exe"
}
if (Want "SM") {
Build-One -Proj "D:\GHub\GustavosServerManager\Codebereich\TestServerManager\TestServerManager.csproj" `
          -Modules @("GustavosServerManager.dll", "GustavosClothes.License.dll") `
          -OutDir "D:\GHub\GustavosServerManager\Productionready" -OutName "GustavosServerManager.exe"
}

Write-Host "`nAll GHub Productionready exes rebuilt." -ForegroundColor Green
