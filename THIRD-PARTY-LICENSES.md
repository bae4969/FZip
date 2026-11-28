# Third-Party Licenses

FZip itself is licensed under the MIT License (see `LICENSE`).
FZip distributes or uses the following third-party components, all of which permit free personal and commercial/corporate internal use:

## 1. 7-Zip (`7z.exe`, `7z.dll`)
- **Author**: Igor Pavlov
- **Website**: https://www.7-zip.org/
- **License**: GNU LGPL v2.1 + unRAR restriction (see `assets/7zip/License.txt`)
- **Compliance Note**:
  - FZip does not statically link 7-Zip. At runtime, FZip extracts `7z.exe` and `7z.dll` as separate replaceable binaries under `%LocalAppData%\FZip\engine\` (or uses a user-configured external `7z.exe` path in `FZip.json`) and invokes it as an external process.
  - Users may replace `7z.exe` / `7z.dll` with their own compatible 7-Zip build at any time.
  - The unRAR restriction only prohibits using unRAR source code to recreate the RAR compression algorithm; extracting RAR archives is free for personal and commercial use.

## 2. .NET Runtime & WPF (`Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App`)
- **Author**: Microsoft Corporation & .NET Foundation
- **License**: MIT License
- **Website**: https://github.com/dotnet/runtime
