# Publishes Drumpilot (Release) for daily use to %LOCALAPPDATA%\Programs\Drumpilot and puts a "Drumpilot" shortcut on the
# desktop. The dev builds (bin\Debug, used by the MCP dev tools) stay separate, so they can be rebuilt while this one runs.
# Run again to update; Drumpilot must be closed. Settings and the library are in the user profile and stay.
# The same clean win-x64 build as the installer (#175, tools/installer): the folder is mirrored, so files of older builds go.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $env:LOCALAPPDATA 'Programs\Drumpilot'
$exe = Join-Path $target 'Drumpilot.exe'
# The setup (#175) installs into the same folder and keeps an uninstall log: a mirrored build over it would leave the installed version
# and the uninstaller wrong. Install a newer setup instead (tools/installer/build-release.ps1), or uninstall Drumpilot first.
if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6496F40A-860B-421A-9442-C8908D0B250F}_is1') {
    throw "Drumpilot is installed with its setup in ${target}: install a newer setup instead, or uninstall it first."
}
if (Get-Process Drumpilot -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    throw 'Drumpilot is running from the installed folder: close it first.'
}
$publish = & (Join-Path $PSScriptRoot 'installer\Publish-Win64.ps1') | Select-Object -Last 1
robocopy $publish $target /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying to $target failed (robocopy $LASTEXITCODE)." }

$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Drumpilot.lnk'))
$link.TargetPath = $exe
$link.WorkingDirectory = $target
$link.IconLocation = "$exe,0"
$link.Description = 'Drumpilot'
$link.Save()
$commit = git -C $root log -1 --format='%h %s'
Write-Host "Published to $target ($commit); desktop shortcut updated."
