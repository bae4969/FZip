$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$publishDir = Join-Path $root 'dist'

Write-Host "=== [0/3] Ensuring 7-Zip Engine Binaries ==="
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts\fetch_7zip.ps1')
if ($LASTEXITCODE -ne 0) { throw "Failed to fetch 7-Zip binaries" }

Write-Host "=== [1/3] Building Win11 Shell Extension (if tools present) ==="
$shellScript = Join-Path $root 'src\FZip.Shell\build_shell.ps1'
if ((Test-Path (Join-Path $root 'temp\scratch\tools\zig')) -and (Test-Path $shellScript)) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $shellScript
    if ($LASTEXITCODE -ne 0) { throw "Shell build failed" }
}

Write-Host "=== [2/3] Running Core Tests ==="
dotnet test (Join-Path $root 'tests\FZip.Tests\FZip.Tests.csproj') -c Release --verbosity minimal
if ($LASTEXITCODE -ne 0) { throw "Tests failed" }

Write-Host "=== [3/3] Publishing Self-Contained Single-File FZip.exe ==="
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

dotnet publish (Join-Path $root 'src\FZip.App\FZip.App.csproj') `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

Write-Host "`nPublished artifacts:"
Get-ChildItem $publishDir | Select-Object Name, @{N='SizeMB';E={[Math]::Round($_.Length/1MB, 2)}}
