# Publishes Drumpilot (Release) for win-x64, self-contained (no .NET runtime needed on the target PC), into a clean folder
# without .pdb and .lib files (#175). Used by tools/installer/build-release.ps1 and tools/publish-app.ps1. Returns the folder.
param(
    [string]$Output = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'artifacts\publish\win-x64')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
dotnet publish "$root/src/Drumpilot.App/Drumpilot.App.csproj" -c Release -r win-x64 --self-contained true `
    -p:DebugType=none -p:DebugSymbols=false -o $Output --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publishing Drumpilot failed.' }
# #195: the MCP server for an AI assistant, in its own folder (its own runtime and packages; one compressed exe).
dotnet publish "$root/src/Drumpilot.Mcp/Drumpilot.Mcp.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -p:DebugSymbols=false -o (Join-Path $Output 'mcp') --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publishing the MCP server failed.' }
# Native packages bring their own symbols and import libraries; the app needs neither.
Get-ChildItem $Output -Recurse -Include *.pdb, *.lib | Remove-Item -Force
$size = (Get-ChildItem $Output -Recurse | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("Published to {0} ({1:N0} MB)" -f $Output, $size)
$Output
