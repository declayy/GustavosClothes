# GustavosClothes — full obfuscated single-file release builder
# Builds GC, GL, GSM as standalone obfuscated single-file .exe and copies them to the release folder.
$ErrorActionPreference = "Stop"
$root    = "C:\Users\Decla\Downloads\GustavosClothes"
$cli     = "$root\Tools\ConfuserEx\Confuser.CLI.exe"
$gcrypt  = "$root\GustavosCrypt\bin\Release\net10.0\GustavosCrypt.dll"   # our own passes
$dotnet  = "dotnet"
$release = "C:\Users\Decla\Downloads\GustavosClothes_Release"
$rid     = "win-x64"
$kw      = "license,licence,valid,verify,activate,key,hwid,token,sign,auth,check"  # anti-tamper targets

function Build-One {
    param(
        [string]$Proj,        # path to .csproj
        [string]$Crproj,      # ConfuserEx project
        [string]$ConfusedDir, # ConfuserEx output dir
        [string]$ExeName,     # final exe name (e.g. GustavosClothes.exe)
        [string]$OutName      # name to copy into release folder
    )
    Write-Host "=== Building $ExeName ===" -ForegroundColor Cyan
    $projDir = Split-Path $Proj
    $binDir  = "$projDir\bin\Release\net10.0-windows\$rid"

    # 0) CLEAN compile every run. The pipeline obfuscates DLLs in place (bin + obj overwrite), so an
    #    incremental rebuild would silently reuse a previous run's already-obfuscated assemblies
    #    (double-processing / stale entry assembly). Deleting bin+obj guarantees fresh originals.
    foreach ($d in @("$projDir\bin\Release", "$projDir\obj\Release")) {
        if (Test-Path $d) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue }
    }

    # 1) Build self-contained (generates singlefilehost + all managed/native DLLs)
    dotnet build $Proj -c Release -r $rid --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "build failed: $Proj" }

    # 2) Obfuscate the managed DLLs in-place (ConfuserEx reads from $binDir, writes to $ConfusedDir)
    #    Clean $ConfusedDir first — it is not cleaned by ConfuserEx, so stale DLLs from previous runs
    #    would otherwise be picked up by the GustavosCrypt loop (and break with a missing original).
    if (Test-Path $ConfusedDir) { Remove-Item "$ConfusedDir\*" -Recurse -Force -ErrorAction SilentlyContinue }
    #    NOTE: Confuser.CLI ends with Console.ReadKey ("Press any key") which throws in a
    #    non-interactive shell and returns exit 1 even on success — so we ignore the exit code
    #    and instead verify the output DLLs were freshly written.
    $before = Get-Date
    try { & $cli $Crproj } catch {}
    Start-Sleep -Milliseconds 200
    $fresh = Get-ChildItem "$ConfusedDir\*.dll" -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $before.AddMinutes(-5) }
    if (-not $fresh) { throw "confuser produced no fresh output: $Crproj" }

    # 2b) Our own technique (GustavosCrypt) as final passes, on each obfuscated DLL:
    #     string encryption (de4dot-proof, restricted to original methods) + runtime anti-tamper.
    #     The original (pre-ConfuserEx) DLL still sits in $binDir at this point — used as the allowlist.
    Get-ChildItem "$ConfusedDir\*.dll" | ForEach-Object {
        $orig = Join-Path $binDir $_.Name
        # Capture stderr into the output stream so it can't trip $ErrorActionPreference; gate on exit code.
        # Virtualization is available in the tool, but this codebase has no eligible pure-integer
        # methods (license/HWID logic uses strings/crypto, not bare int math), so it is not in the
        # product pipeline. Re-add --virtualize here if integer-heavy methods are introduced.
        $gcOut = & $dotnet $gcrypt $_.FullName $_.FullName --only-original $orig --antidebug --antitamper --protect-keywords $kw 2>&1
        if ($LASTEXITCODE -ne 0) { Write-Host ($gcOut | Out-String); throw "GustavosCrypt failed on $($_.Name)" }
        Write-Host "  GustavosCrypt $($_.Name): $($gcOut -join ' | ')"
    }

    # 3) Copy protected DLLs back over the build output AND the obj copy.
    #    CRITICAL: .NET single-file bundles the ENTRY assembly from obj\, not bin\ — the obj overwrite
    #    is what actually gets the obfuscated entry assembly (and its active anti-debug/anti-tamper)
    #    into the shipped exe. Now safe because the crprojs no longer use ConfuserEx native protections
    #    (anti-dump/anti-debug) that crashed single-file.
    $objDir = $binDir -replace '\\bin\\', '\obj\'
    Get-ChildItem "$ConfusedDir\*.dll" | ForEach-Object {
        Copy-Item $_.FullName -Destination (Join-Path $binDir $_.Name) -Force
        $od = Join-Path $objDir $_.Name
        if (Test-Path $od) { Copy-Item $_.FullName -Destination $od -Force }
    }

    # 4) Bundle into single exe (no rebuild → keeps obfuscated DLLs).
    if (Test-Path "$binDir\publish") { Remove-Item "$binDir\publish" -Recurse -Force }
    dotnet publish $Proj -c Release -r $rid --self-contained --no-build -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $Proj" }

    # 5) Copy final exe to release folder (locate the single published exe automatically)
    $exe = Get-ChildItem "$binDir\publish\*.exe" | Sort-Object Length -Descending | Select-Object -First 1
    if (-not $exe) { throw "no exe found in $binDir\publish" }
    Copy-Item $exe.FullName -Destination (Join-Path $release $OutName) -Force
    Write-Host "OK -> $release\$OutName ($([math]::Round($exe.Length/1MB)) MB)" -ForegroundColor Green
}

if (-not (Test-Path $release)) { New-Item -ItemType Directory -Path $release | Out-Null }

Build-One -Proj "$root\GustavosClothes.App\GustavosClothes.App.csproj" `
          -Crproj "$root\Tools\GC_bin.crproj" -ConfusedDir "$root\Tools\ConfusedBin" `
          -ExeName "GustavosClothes.exe" -OutName "GustavosClothes.exe"

# gc_auth.dll is no longer shipped loose — it is EMBEDDED in GustavosClothes.License and extracted
# at runtime, so the published GustavosClothes.exe stays truly single-file. Just make sure the DLL
# was built (the License .csproj embeds it on Exists); warn if it is missing.
if (-not (Test-Path "$root\native\gc_auth\build\Release\gc_auth.dll")) {
    Write-Host "WARN: gc_auth.dll not built — run native\gc_auth\build.ps1 first, else login fails closed." -ForegroundColor Yellow
}

Build-One -Proj "$root\LicenseGen\LicenseGen.csproj" `
          -Crproj "$root\Tools\LicenseGen.crproj" -ConfusedDir "$root\Tools\ConfusedLic" `
          -ExeName "GustavosLicences.exe" -OutName "GustavosLicences.exe"

Build-One -Proj "$root\TestServerManager\TestServerManager.csproj" `
          -Crproj "$root\Tools\TSM.crproj" -ConfusedDir "$root\Tools\ConfusedTSM" `
          -ExeName "GustavosServerManager.exe" -OutName "GustavosServerManager.exe"

Write-Host "`nAll three built and copied to $release" -ForegroundColor Green
