$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$outDir = Join-Path $root 'assets\7zip'

if ((Test-Path (Join-Path $outDir '7z.exe')) -and (Test-Path (Join-Path $outDir '7z.dll'))) {
    Write-Host "7-Zip binaries already present in $outDir"
    exit 0
}

$dlDir = Join-Path $env:TEMP ("fzip_7z_dl_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force -Path $dlDir, $outDir | Out-Null

try {
    $versionTag = '26.06'
    $installerName = '7z2606-x64.exe'
    $baseUrl = "https://github.com/ip7z/7zip/releases/download/$versionTag"

    Write-Host "Downloading official 7-Zip $versionTag binaries..."
    Invoke-WebRequest -Uri "$baseUrl/7zr.exe" -OutFile (Join-Path $dlDir '7zr.exe')
    Invoke-WebRequest -Uri "$baseUrl/$installerName" -OutFile (Join-Path $dlDir $installerName)

    & (Join-Path $dlDir '7zr.exe') e (Join-Path $dlDir $installerName) "-o$outDir" 7z.exe 7z.dll License.txt -y | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract 7-Zip binaries" }

    Get-ChildItem $outDir | Select-Object Name, Length
}
finally {
    if (Test-Path $dlDir) { Remove-Item $dlDir -Recurse -Force -ErrorAction SilentlyContinue }
}
