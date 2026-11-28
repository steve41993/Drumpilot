# Builds the Drumpilot installer (#175) and, with -Upload, publishes it as an asset of a Gitea release.
#
#   tools\release\build-release.ps1            # artifacts\Drumpilot-Setup-<version>.exe
#   tools\release\build-release.ps1 -Upload    # also creates the release v<version> on main and uploads the setup
#
# The version comes from Directory.Build.props. -Upload needs an API token with repository write access in the environment
# variable GITEA_TOKEN; the release is created on the commit main points to (merge the milestone first).
# Needs Inno Setup 6 (ISCC.exe on the PATH or in its default folder), e.g. `winget install JRSoftware.InnoSetup`.
param(
    [switch]$Upload,
    [string]$Origin = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if (-not $version) { throw 'No <Version> in Directory.Build.props.' }

$iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
if (-not $iscc) {
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) was not found: install it, e.g. winget install JRSoftware.InnoSetup' }

$publish = & (Join-Path $PSScriptRoot 'Publish-Win64.ps1') | Select-Object -Last 1
$artifacts = Join-Path $root 'artifacts'
& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$publish" "/DOutputDir=$artifacts" (Join-Path $PSScriptRoot 'Drumpilot.iss')
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }
$setup = Join-Path $artifacts "Drumpilot-Setup-$version.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
Write-Host ("Installer: {0} ({1:N0} MB, SHA-256 {2})" -f $setup, ((Get-Item $setup).Length / 1MB), $hash)
if (-not $Upload) { return }

if (-not $env:GITEA_TOKEN) { throw 'Set GITEA_TOKEN to an API token with write access to the repository.' }
$headers = @{ Authorization = "token $env:GITEA_TOKEN" }
# The Gitea repository: the origin remote (https://<server>/<owner>/<repository>.git) unless -Origin is given.
if (-not $Origin) { $Origin = (& git -C $root remote get-url origin).Trim() }
if ($Origin -notmatch '^(https?://[^/]+)/([^/]+/[^/]+?)(\.git)?$') { throw "Cannot read the Gitea repository from '$Origin'." }
$api = "$($Matches[1])/api/v1/repos/$($Matches[2])"
$tag = "v$version"
$release = try { Invoke-RestMethod "$api/releases/tags/$tag" -Headers $headers } catch { $null }
if (-not $release) {
    $body = @{
        tag_name = $tag; target_commitish = 'main'; name = "Drumpilot $version"
        body = "Installer for Windows 10/11 (x64). Per-user install, no administrator rights or .NET runtime needed. Your library and settings stay when you upgrade or uninstall.`n`nSHA-256: ``$hash``"
    } | ConvertTo-Json
    $release = Invoke-RestMethod "$api/releases" -Method Post -Headers $headers -ContentType 'application/json; charset=utf-8' `
        -Body ([Text.Encoding]::UTF8.GetBytes($body))
}
$name = Split-Path $setup -Leaf
if ($release.assets | Where-Object { $_.name -eq $name }) { throw "Release $tag already has $name." }
# Multipart upload with the curl that ships with Windows (Windows PowerShell 5.1 has no -Form).
curl.exe --fail --silent --show-error -H "Authorization: token $env:GITEA_TOKEN" -F "attachment=@$setup" `
    "$api/releases/$($release.id)/assets?name=$name" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Uploading the installer failed.' }
Write-Host "Uploaded to $($release.html_url)"
