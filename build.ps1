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

# Embed all UI assets and built-in game profiles directly inside AetherSave.exe for true 1-file portability!
$resArgs = @()
Get-ChildItem -Path (Join-Path $root "src\UI") -File | ForEach-Object {
    $resArgs += "/resource:$($_.FullName),UI.$($_.Name)"
}
Get-ChildItem -Path (Join-Path $root "profiles") -Filter "*.json" | ForEach-Object {
    $resArgs += "/resource:$($_.FullName),Profile.$($_.Name)"
}

Write-Host "[AetherSave] Compiling standalone single-file x64 executable -> $outExe ..." -ForegroundColor Cyan

$compilerArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/out:$outExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Xml.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.IO.Compression.dll",
    "/r:System.IO.Compression.FileSystem.dll"
) + $resArgs + $sources

& $csc $compilerArgs

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

# Also copy single-file AetherSave.exe to project root for instant 1-click launch
Copy-Item -Path $outExe -Destination (Join-Path $root "AetherSave.exe") -Force

Write-Host "[AetherSave] Single-file build succeeded! Size: $((Get-Item $outExe).Length) bytes" -ForegroundColor Green
