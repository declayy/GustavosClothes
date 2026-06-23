# Build gc_auth.dll (x64) and copy it next to the app.
# Requires: VS Build Tools with "Desktop development with C++" (or full Visual Studio) + CMake.
# Run from this folder:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$build = Join-Path $here "build"
New-Item -ItemType Directory -Force -Path $build | Out-Null

cmake -S $here -B $build -G "Visual Studio 17 2022" -A x64
cmake --build $build --config Release

$dll = Join-Path $build "Release\gc_auth.dll"
if (-not (Test-Path $dll)) { throw "Build produced no gc_auth.dll at $dll" }

# Copy to the app's Debug + Release output so P/Invoke finds it.
$app = Resolve-Path (Join-Path $here "..\..\GustavosClothes.App")
$targets = @(
  (Join-Path $app "bin\Debug\net10.0-windows"),
  (Join-Path $app "bin\Release\net10.0-windows\win-x64")
)
foreach ($t in $targets) {
  if (Test-Path $t) { Copy-Item $dll (Join-Path $t "gc_auth.dll") -Force; Write-Host "Copied -> $t" }
}
Write-Host "Done. gc_auth.dll built and deployed."
