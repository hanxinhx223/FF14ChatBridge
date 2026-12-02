$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "FF14ChatBridge\FF14ChatBridge.csproj"
$dist = Join-Path $root "dist"
$stage = Join-Path $dist "stage"
$zipPath = Join-Path $dist "FF14ChatBridge.zip"

Write-Host "Building Release (x64, no PDB)..."
dotnet build $proj -c Release -p:Platform=x64 --nologo

$outDir = Join-Path $root "FF14ChatBridge\bin\x64\Release"
if (!(Test-Path (Join-Path $outDir "FF14ChatBridge.dll"))) {
    throw "Release DLL not found at $outDir"
}

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path (Join-Path $stage "Data") -Force | Out-Null

Copy-Item (Join-Path $outDir "FF14ChatBridge.dll") $stage
Copy-Item (Join-Path $outDir "FF14ChatBridge.json") $stage
Copy-Item (Join-Path $outDir "Data\glossary.json") (Join-Path $stage "Data")

Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zipPath -Force
Remove-Item $stage -Recurse -Force

Write-Host "Release package ready: $zipPath"
