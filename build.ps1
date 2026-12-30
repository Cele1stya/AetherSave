$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "Built-in Windows C# compiler not found at $csc"
}

$outExe = Join-Path $dist "AetherSave.exe"
$sources = Get-ChildItem -Path (Join-Path $root "src") -Filter "*.cs" -Recurse | ForEach-Object { $_.FullName }

Write-Host "[AetherSave] Compiling native x64 executable -> $outExe ..." -ForegroundColor Cyan

& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    "/out:$outExe" `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Xml.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    $sources

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

# Copy runtime assets next to dist/AetherSave.exe for standalone portable distribution
Copy-Item -Path (Join-Path $root "profiles") -Destination (Join-Path $dist "profiles") -Recurse -Force
New-Item -ItemType Directory -Force -Path (Join-Path $dist "src") | Out-Null
Copy-Item -Path (Join-Path $root "src\UI") -Destination (Join-Path $dist "src\UI") -Recurse -Force

Write-Host "[AetherSave] Build succeeded! Binary size: $((Get-Item $outExe).Length) bytes" -ForegroundColor Green
