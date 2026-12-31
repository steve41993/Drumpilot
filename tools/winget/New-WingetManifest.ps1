# The winget manifest of a release (#176): the three files winget-pkgs expects (version, installer, default locale), written to
# artifacts\winget\manifests\s\steve41993\Drumpilot\<version>, then checked with `winget validate`.
#
#   tools\winget\New-WingetManifest.ps1     # for the version in Directory.Build.props and its installer in artifacts
#
# The installer is the Inno Setup per-user setup of tools\installer\build-release.ps1 (self-contained: no .NET dependency), downloaded
# from the GitHub release that tools\installer\publish-github.ps1 creates. Submitting the manifest to microsoft/winget-pkgs is a
# pull request from the owner's GitHub account (docs/workflow.md).
param(
    [string]$Repository = 'steve41993/Drumpilot',
    [string]$ManifestVersion = '1.28.0'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
$setup = Join-Path $root "artifacts\Drumpilot-Setup-$version.exe"
if (-not (Test-Path $setup)) { throw "$setup not found: build it with tools\installer\build-release.ps1." }
$sha = (Get-FileHash $setup -Algorithm SHA256).Hash

$id = 'steve41993.Drumpilot'
$publisher = "Stefan H$([char]0xE4)rer" # the a-umlaut as a code: Windows PowerShell 5.1 reads a script without BOM as ANSI
$github = "https://github.com/$Repository"
$url = "$github/releases/download/v$version/Drumpilot-Setup-$version.exe"
# The Inno Setup AppId of tools\installer\Drumpilot.iss, as Windows lists the installation (with Inno's "_is1").
$productCode = '{6496F40A-860B-421A-9442-C8908D0B250F}_is1'
$schema = "https://aka.ms/winget-manifest"

$dir = Join-Path $root "artifacts\winget\manifests\s\steve41993\Drumpilot\$version"
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
New-Item -ItemType Directory $dir -Force | Out-Null

$files = @{
    "$id.yaml" = @"
# yaml-language-server: `$schema=$schema.version.$ManifestVersion.schema.json
PackageIdentifier: $id
PackageVersion: $version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $ManifestVersion
"@
    "$id.installer.yaml" = @"
# yaml-language-server: `$schema=$schema.installer.$ManifestVersion.schema.json
PackageIdentifier: $id
PackageVersion: $version
InstallerType: inno
Scope: user
InstallModes:
- interactive
- silent
- silentWithProgress
UpgradeBehavior: install
ElevationRequirement: elevationProhibited
ProductCode: '$productCode'
ReleaseDate: $(Get-Date -Format 'yyyy-MM-dd')
AppsAndFeaturesEntries:
- DisplayName: Drumpilot
  Publisher: Drumpilot
  ProductCode: '$productCode'
Installers:
- Architecture: x64
  InstallerUrl: $url
  InstallerSha256: $sha
ManifestType: installer
ManifestVersion: $ManifestVersion
"@
    "$id.locale.en-US.yaml" = @"
# yaml-language-server: `$schema=$schema.defaultLocale.$ManifestVersion.schema.json
PackageIdentifier: $id
PackageVersion: $version
PackageLocale: en-US
Publisher: $publisher
PublisherUrl: https://github.com/steve41993
PublisherSupportUrl: $github/issues
PrivacyUrl: $github/blob/main/PRIVACY.md
PackageName: Drumpilot
PackageUrl: $github
License: GPL-3.0-or-later
LicenseUrl: $github/blob/main/LICENSE
Copyright: Copyright (c) 2026 $publisher
ShortDescription: Practice app for electronic drum kits with live feedback on the notation.
Description: |-
  Drumpilot is a practice app for electronic drum kits. Connect your drum module via MIDI and play along with the notation:
  every note shows live whether you hit it perfectly, too early, too late or not at all, and how hard. Practise techniques with a
  tempo trainer, follow courses, perform songs for a grade, import Guitar Pro, MusicXML, MIDI and PDF, and see your progress in
  the statistics.
Moniker: drumpilot
Tags:
- drums
- e-drums
- midi
- music
- practice
- education
- metronome
ReleaseNotesUrl: $github/releases/tag/v$version
ManifestType: defaultLocale
ManifestVersion: $ManifestVersion
"@
}
# UTF-8 without BOM, LF line ends, as in winget-pkgs.
$utf8 = New-Object System.Text.UTF8Encoding $false
foreach ($name in $files.Keys) {
    [IO.File]::WriteAllText((Join-Path $dir $name), ($files[$name] -replace "`r`n", "`n") + "`n", $utf8)
}
Write-Host "Manifest: $dir (installer SHA-256 $sha)"
& winget validate --manifest $dir
if ($LASTEXITCODE -ne 0) { throw "winget validate failed ($LASTEXITCODE)." }
