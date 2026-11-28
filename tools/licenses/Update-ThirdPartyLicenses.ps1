# Collects the licence texts and notices of everything Drumpilot ships (#81) into licenses\, which is copied next to the exe and
# so into the installer. Run it again when a shipped dependency is added or updated, then review the diff.
#
#   tools\licenses\Update-ThirdPartyLicenses.ps1
#
# Sources: the projects' own repositories (raw files from their default branch, fetched byte for byte), the NuGet packages in the
# local cache (the versions Drumpilot is built with), and the licences folder of the PDFium build (pdfium-binaries release), which
# lists every library compiled into pdfium.dll. THIRD-PARTY-NOTICES.md lists the components and says which file belongs to which.
param([string]$PdfiumRelease = 'chromium/8125')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'licenses'
$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
if (Test-Path $out) { Get-ChildItem $out -File | Remove-Item -Force; Get-ChildItem $out -Directory | Remove-Item -Recurse -Force }
New-Item -ItemType Directory $out -Force | Out-Null

function Get-Raw([string]$repo, [string]$path, [string]$name) {
    Invoke-WebRequest "https://raw.githubusercontent.com/$repo/HEAD/$path" -OutFile (Join-Path $out $name) -UseBasicParsing
}
function Copy-Package([string]$package, [string]$path, [string]$name) {
    $dir = Get-ChildItem (Join-Path $nuget $package) -Directory | Sort-Object { [version]($_.Name -replace '[^0-9.].*$', '') } | Select-Object -Last 1
    Copy-Item (Join-Path $dir.FullName $path) (Join-Path $out $name)
}

# .NET runtime (self-contained), System.Speech, Microsoft.Extensions.*, Microsoft.Data.Sqlite, EF Core
Get-Raw 'dotnet/runtime' 'LICENSE.TXT' 'dotnet-runtime.LICENSE.txt'
Get-Raw 'dotnet/runtime' 'THIRD-PARTY-NOTICES.TXT' 'dotnet-runtime.THIRD-PARTY-NOTICES.txt'
Get-Raw 'dotnet/efcore' 'LICENSE.txt' 'efcore.LICENSE.txt'
Get-Raw 'microsoft/msquic' 'LICENSE' 'msquic.LICENSE.txt'
Get-Raw 'microsoft/msquic' 'THIRD-PARTY-NOTICES' 'msquic.THIRD-PARTY-NOTICES.txt'
# UI
Get-Raw 'AvaloniaUI/Avalonia' 'licence.md' 'avalonia.LICENSE.md'
Get-Raw 'AvaloniaUI/Avalonia' 'NOTICE.md' 'avalonia.NOTICE.md'
Copy-Package 'avalonia.angle.windows.natives' 'LICENSE' 'angle.LICENSE.txt'
Get-Raw 'tmds/Tmds.DBus' 'COPYING' 'tmds-dbus.LICENSE.txt'
Get-Raw 'rsms/inter' 'LICENSE.txt' 'inter-font.OFL.txt'
Copy-Package 'skiasharp' 'LICENSE.txt' 'skiasharp.LICENSE.txt'
Copy-Package 'skiasharp.nativeassets.win32' 'THIRD-PARTY-NOTICES.txt' 'skiasharp.THIRD-PARTY-NOTICES.txt'
Copy-Package 'harfbuzzsharp' 'LICENSE.txt' 'harfbuzzsharp.LICENSE.txt'
Get-Raw 'CommunityToolkit/dotnet' 'License.md' 'communitytoolkit.LICENSE.md'
Get-Raw 'CommunityToolkit/dotnet' 'ThirdPartyNotices.txt' 'communitytoolkit.THIRD-PARTY-NOTICES.txt'
# Notation
Get-Raw 'CoderLine/alphaTab' 'LICENSE' 'alphatab.MPL-2.0.txt'
Get-Raw 'CoderLine/alphaSkia' 'LICENSE' 'alphaskia.LICENSE.txt'
Get-Raw 'google/skia' 'LICENSE' 'skia.LICENSE.txt'
Get-Raw 'steinbergmedia/bravura' 'LICENSE.txt' 'bravura-font.OFL.txt'
# Audio and MIDI
Get-Raw 'naudio/NAudio' 'LICENSE' 'naudio.LICENSE.txt'
Copy-Package 'soundtouch.net' 'LICENSE\LICENSE' 'soundtouch-net.LGPL-2.1.txt'
Get-Raw 'steinbergmedia/vst3sdk' 'LICENSE.txt' 'vst3sdk.LICENSE.txt'
Get-Raw 'EmbeddedSynth/sonivox' 'LICENSE' 'sonivox.LICENSE.txt'
Get-Raw 'EmbeddedSynth/sonivox' 'NOTICE' 'sonivox.NOTICE.txt'
Get-Raw 'sfzinstruments/WilkinsonAudio.NakedDrums' 'LICENSE' 'naked-drums.CC-BY-4.0.txt'
# Drum removal
Copy-Package 'microsoft.ml.onnxruntime' 'LICENSE' 'onnxruntime.LICENSE.txt'
Copy-Package 'microsoft.ml.onnxruntime' 'ThirdPartyNotices.txt' 'onnxruntime.THIRD-PARTY-NOTICES.txt'
Get-Raw 'deezer/spleeter' 'LICENSE' 'spleeter.LICENSE.txt'
Get-Raw 'k2-fsa/sherpa-onnx' 'LICENSE' 'sherpa-onnx.LICENSE.txt'
# Library database
Get-Raw 'ericsink/SQLitePCL.raw' 'LICENSE.TXT' 'sqlitepclraw.LICENSE.txt'
Get-Raw 'ericsink/SQLitePCL.raw' 'NOTICE.TXT' 'sqlitepclraw.NOTICE.txt'
# The MCP server
Get-Raw 'modelcontextprotocol/csharp-sdk' 'LICENSE' 'mcp-csharp-sdk.LICENSE.txt'
Get-Raw 'modelcontextprotocol/csharp-sdk' 'THIRD-PARTY-NOTICES.txt' 'mcp-csharp-sdk.THIRD-PARTY-NOTICES.txt'
# Full texts of the licences that the files above only name
Invoke-WebRequest 'https://www.apache.org/licenses/LICENSE-2.0.txt' -OutFile (Join-Path $out 'Apache-2.0.txt') -UseBasicParsing

# MicroCom.Runtime (Avalonia) has no licence file in its package or repository, only the MIT expression and this copyright.
$mit = @'
MIT License

Copyright 2021 (c) Nikita Tsukanov

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files
(the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify,
merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES
OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
'@
[IO.File]::WriteAllText((Join-Path $out 'microcom.LICENSE.txt'), ($mit -replace "`r`n", "`n") + "`n", (New-Object Text.UTF8Encoding $false))

# PDFium and the libraries compiled into pdfium.dll (FreeType, libjpeg-turbo, zlib, libpng, OpenJPEG, lcms, abseil, ICU, ...):
# the licences folder of the pdfium-binaries build that the bblanchon.PDFium.Win32 package comes from.
$temp = Join-Path ([IO.Path]::GetTempPath()) ('pdfium-licenses-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $temp | Out-Null
try {
    $tgz = Join-Path $temp 'pdfium-win-x64.tgz'
    $tag = [uri]::EscapeDataString($PdfiumRelease)
    Invoke-WebRequest "https://github.com/bblanchon/pdfium-binaries/releases/download/$tag/pdfium-win-x64.tgz" -OutFile $tgz -UseBasicParsing
    & tar -xzf $tgz -C $temp LICENSE licenses
    if ($LASTEXITCODE -ne 0) { throw 'Unpacking the PDFium licences failed.' }
    $pdfium = Join-Path $out 'pdfium'
    New-Item -ItemType Directory $pdfium | Out-Null
    Copy-Item (Join-Path $temp 'LICENSE') (Join-Path $pdfium 'pdfium-binaries.LICENSE.txt')
    Copy-Item (Join-Path $temp 'licenses\*') $pdfium
}
finally { Remove-Item $temp -Recurse -Force }

$files = Get-ChildItem $out -File -Recurse
Write-Host ("{0} licence files in {1}" -f $files.Count, $out)
