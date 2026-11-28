# Third-party notices

Drumpilot is licensed under the [GNU General Public License, version 3 or later](LICENSE) (GPL-3.0-or-later). It ships the
components below, each under its own licence; all of them can be combined with GPL-3.0. Their licence texts and notices are in
the [licenses](licenses/) folder, which is installed next to `Drumpilot.exe`; `tools/licenses/Update-ThirdPartyLicenses.ps1`
collects them from the projects' sources. The policy for new dependencies is
[ADR-0006](docs/decisions/ADR-0006-license-policy.md).

## Shipped with the app

| Component | Licence | Copyright | Licence files | Source |
|---|---|---|---|---|
| .NET runtime (self-contained), System.Speech, Microsoft.Extensions.*, System.Text.Json and the other runtime libraries | MIT | .NET Foundation and Contributors | `dotnet-runtime.*` | https://github.com/dotnet/runtime |
| MsQuic (part of the .NET runtime) | MIT | Microsoft Corporation | `msquic.*` | https://github.com/microsoft/msquic |
| Entity Framework Core, Microsoft.Data.Sqlite | MIT | .NET Foundation and Contributors | `efcore.LICENSE.txt` | https://github.com/dotnet/efcore |
| SQLitePCLRaw | Apache-2.0 | Eric Sink | `sqlitepclraw.*`, `Apache-2.0.txt` | https://github.com/ericsink/SQLitePCL.raw |
| SQLite (`e_sqlite3.dll`) | Public domain | (none) | (none needed) | https://www.sqlite.org |
| Avalonia | MIT | AvaloniaUI OÜ | `avalonia.*` | https://github.com/AvaloniaUI/Avalonia |
| MicroCom.Runtime (Avalonia) | MIT | Nikita Tsukanov | `microcom.LICENSE.txt` | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol (Avalonia) | MIT | Alp Toker, Tom Deseyn and contributors | `tmds-dbus.LICENSE.txt` | https://github.com/tmds/Tmds.DBus |
| ANGLE (`av_libglesv2.dll`, Avalonia) | BSD-3-Clause | The ANGLE Project Authors | `angle.LICENSE.txt` | https://chromium.googlesource.com/angle/angle |
| SkiaSharp and HarfBuzzSharp, with Skia, HarfBuzz and their own third-party code | MIT; Skia BSD-3-Clause | Microsoft Corporation; Google; others as listed | `skiasharp.*`, `harfbuzzsharp.LICENSE.txt`, `skia.LICENSE.txt` | https://github.com/mono/SkiaSharp |
| Inter typeface (Avalonia.Fonts.Inter) | SIL Open Font License 1.1 | The Inter Project Authors | `inter-font.OFL.txt` | https://github.com/rsms/inter |
| CommunityToolkit.Mvvm | MIT | .NET Foundation and Contributors | `communitytoolkit.*` | https://github.com/CommunityToolkit/dotnet |
| alphaTab 1.8.4 | MPL-2.0 | Daniel Kuschny and Contributors | `alphatab.MPL-2.0.txt` | https://github.com/CoderLine/alphaTab/tree/v1.8.4 |
| AlphaSkia (with Skia) | BSD-3-Clause | Daniel Kuschny; Google | `alphaskia.LICENSE.txt`, `skia.LICENSE.txt` | https://github.com/CoderLine/alphaSkia |
| Bravura music font (embedded in alphaTab) | SIL Open Font License 1.1 | Steinberg Media Technologies GmbH | `bravura-font.OFL.txt` | https://github.com/steinbergmedia/bravura |
| NAudio | MIT | Mark Heath | `naudio.LICENSE.txt` | https://github.com/naudio/NAudio |
| SoundTouch.Net 2.3.2 | LGPL-2.1-or-later | Olaf Woudenberg; SoundTouch by Olli Parviainen | `soundtouch-net.LGPL-2.1.txt` | https://github.com/owoudenberg/soundtouch.net/tree/2.3.2 |
| VST 3 SDK hosting classes (in `vsthost.dll`) | MIT | Steinberg Media Technologies GmbH | `vst3sdk.LICENSE.txt` | https://github.com/steinbergmedia/vst3sdk |
| PDFium (`pdfium.dll`), with abseil, agg, dragonbox, fast_float, FreeType, HarfBuzz, highway, ICU, lcms, libjpeg-turbo, OpenJPEG, libpng, llvm-libc, simdutf, zlib | BSD-3-Clause and Apache-2.0; the libraries under their own licences | The PDFium Authors; the libraries' authors | `pdfium/*` | https://pdfium.googlesource.com/pdfium, https://github.com/bblanchon/pdfium-binaries |
| ONNX Runtime, with its own third-party code | MIT | Microsoft Corporation | `onnxruntime.*` | https://github.com/microsoft/onnxruntime |
| Spleeter 4stems model weights (Deezer), as an ONNX export whose graph comes from sherpa-onnx | MIT (weights), Apache-2.0 (graph) | Deezer; Xiaomi Corporation (sherpa-onnx) | `spleeter.LICENSE.txt`, `sherpa-onnx.LICENSE.txt` | https://github.com/deezer/spleeter, https://github.com/k2-fsa/sherpa-onnx |
| Model Context Protocol C# SDK (the MCP server, `mcp\Drumpilot.Mcp.exe`) | Apache-2.0 (parts still MIT) | Model Context Protocol a Series of LF Projects, LLC | `mcp-csharp-sdk.*`, `Apache-2.0.txt` | https://github.com/modelcontextprotocol/csharp-sdk |
| Sonivox SoundFont (`SoundFonts\sonivox.sf2`) | Apache-2.0 | Sonic Network Inc. | `sonivox.*` | https://github.com/EmbeddedSynth/sonivox |
| Naked Drums by Wilkinson Audio, SFZ by kinwie (the built-in kit, changed) | CC BY 4.0 | Wilkinson Audio | `naked-drums.CC-BY-4.0.txt`, `Kits\NakedDrums\LICENSE.txt` | https://github.com/sfzinstruments/WilkinsonAudio.NakedDrums |

### Notices the licences ask for

- **alphaTab** (MPL-2.0) is used unmodified, as its published NuGet package. Its source code is at the link above.
- **SoundTouch.Net** (LGPL-2.1-or-later) is used unmodified and ships as its own file, `SoundTouch.Net.dll`, next to
  `Drumpilot.exe`. You may replace it with your own build of the library. Its source code for the shipped version is attached to
  each Drumpilot release on GitHub (`SoundTouch.Net-2.3.2-source.zip`) and is at the link above.
- **Naked Drums** © Wilkinson Audio 2016, licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Drumpilot
  ships a changed version: mixed to stereo, shortened, levelled and encoded as FLAC. `Kits\NakedDrums\LICENSE.txt` lists the
  changes. Wilkinson Audio does not endorse Drumpilot.
- **Sonivox** © 2004–2006 Sonic Network Inc., licensed under the Apache License 2.0.
- Portions of this software are copyright © The FreeType Project (www.freetype.org). All rights reserved.
- This software is based in part on the work of the Independent JPEG Group.

## The source code of Drumpilot

Each release on GitHub has Drumpilot's complete source code for that version: the repository at the release's tag and the
"Source code" archives of the release. It includes the build scripts (`tools/`) and the source of `vsthost.dll`
(`native/vsthost`).

## Trademarks

VST and ASIO are trademarks of Steinberg Media Technologies GmbH. Guitar Pro is a trademark of Arobas Music. Windows is a
trademark of Microsoft Corporation. Names of drum modules, plug-ins and their makers are trademarks of their owners. Drumpilot
uses these names only to say what it works with; it is not affiliated with or endorsed by their owners.

## Used to build, not shipped

| Tool | Licence |
|---|---|
| Inno Setup 6 (the installer) | Inno Setup licence |
| Krafs.Publicizer | MIT |
| Markdig (the help pages) | BSD-2-Clause |
| xUnit v3, Shouldly (tests) | Apache-2.0, BSD-3-Clause |

## Not shipped: what you add yourself

VST3 plug-ins, SoundFonts, SFZ kits and drum-removal models that you choose in the settings stay under their own licences. The
app never downloads or ships them.
