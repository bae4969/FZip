$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$shellSrc = $PSScriptRoot
$outDir = Join-Path $root 'assets\shell'
$stageDir = Join-Path $env:TEMP ("fzip_msix_stage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))

New-Item -ItemType Directory -Force -Path $outDir, $stageDir | Out-Null

try {
    # Locate Windows SDK tools (local NuGet cache or installed Windows Kits on CI/dev PC)
    $sdkRoots = @(
        (Join-Path $root 'temp\scratch\tools\winsdk'),
        'C:\Program Files (x86)\Windows Kits\10\bin'
    ) | Where-Object { Test-Path $_ }

    $makeappx = $sdkRoots | ForEach-Object {
        Get-ChildItem $_ -Recurse -Filter 'makeappx.exe' -ErrorAction SilentlyContinue
    } | Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName

    $signtool = $sdkRoots | ForEach-Object {
        Get-ChildItem $_ -Recurse -Filter 'signtool.exe' -ErrorAction SilentlyContinue
    } | Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName

    if (-not $makeappx) { throw "makeappx.exe not found" }
    if (-not $signtool) { throw "signtool.exe not found" }

    $dllOut = Join-Path $outDir 'FZipShell.dll'
    $cppFile = Join-Path $shellSrc 'FZipShell.cpp'
    $defFile = Join-Path $shellSrc 'FZipShell.def'

    # Prefer MSVC cl.exe when available (GitHub Actions windows-latest), otherwise local Zig
    $clCmd = Get-Command 'cl.exe' -ErrorAction SilentlyContinue
    $zigExe = $null
    $zigRoot = Join-Path $root 'temp\scratch\tools\zig'
    if (Test-Path $zigRoot) {
        $zigExe = Get-ChildItem $zigRoot -Recurse -Filter 'zig.exe' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
    }

    if ($clCmd) {
        Write-Host "[1/4] Compiling FZipShell.dll (x64 COM IExplorerCommand) with MSVC..."
        $objDir = Join-Path $stageDir 'obj'
        New-Item -ItemType Directory -Force -Path $objDir | Out-Null
        & $clCmd.Source /nologo /utf-8 /LD /O2 /MT /std:c++17 /EHsc `
            "/Fo$objDir\" $cppFile `
            /link "/DEF:$defFile" "/OUT:$dllOut" "/IMPLIB:$objDir\FZipShell.lib" `
            ole32.lib shell32.lib shlwapi.lib advapi32.lib uuid.lib
        if ($LASTEXITCODE -ne 0) { throw "MSVC compile failed" }
    } elseif ($zigExe) {
        Write-Host "[1/4] Compiling FZipShell.dll (x64 COM IExplorerCommand) with Zig..."
        & $zigExe c++ -shared -target x86_64-windows-gnu -Os -s `
            -fno-exceptions -fno-rtti `
            $cppFile $defFile `
            -lole32 -lshell32 -lshlwapi -ladvapi32 -luuid `
            -o $dllOut
        if ($LASTEXITCODE -ne 0) { throw "Zig compile failed" }
    } else {
        throw "Neither MSVC cl.exe nor Zig compiler found."
    }

    Write-Host "[2/4] Preparing Sparse MSIX staging folder..."
    $msixContentDir = Join-Path $stageDir 'pkg'
    New-Item -ItemType Directory -Force -Path (Join-Path $msixContentDir 'Assets') | Out-Null
    Copy-Item (Join-Path $shellSrc 'AppxManifest.xml') (Join-Path $msixContentDir 'AppxManifest.xml') -Force
    Copy-Item (Join-Path $shellSrc 'AppxManifest.xml') (Join-Path $outDir 'AppxManifest.xml') -Force
    Copy-Item (Join-Path $shellSrc 'Assets\*.png') (Join-Path $msixContentDir 'Assets\') -Force

    Write-Host "[3/4] Packing Sparse MSIX with makeappx.exe..."
    $msixOut = Join-Path $outDir 'FZipShell.msix'
    & $makeappx pack /d $msixContentDir /p $msixOut /nv /o
    if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed" }

    Write-Host "[4/4] Creating/reusing self-signed CodeSigning certificate & signing MSIX..."
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq 'CN=FZip Portable Shell' } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=FZip Portable Shell' `
            -KeyUsage DigitalSignature -FriendlyName 'FZip Portable Shell' `
            -CertStoreLocation 'Cert:\CurrentUser\My' `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    }

    $cerOut = Join-Path $outDir 'FZipShell.cer'
    Export-Certificate -Cert $cert -FilePath $cerOut -Force | Out-Null

    & $signtool sign /fd SHA256 /s My /sha1 $cert.Thumbprint $msixOut
    if ($LASTEXITCODE -ne 0) { throw "signtool sign failed" }

    Write-Host "Done! Built Win11 Shell Extension artifacts:"
    Get-ChildItem $outDir | Select-Object Name, Length
}
finally {
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue }
}
