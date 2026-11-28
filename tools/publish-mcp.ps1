# Publishes the Drumpilot MCP server for Claude Code. The build goes to .tools/drumpilot-mcp.next; tools/run-mcp.cmd (started
# via .mcp.json) swaps it in when the server starts. So this works while the server is running: reconnect it (/mcp) afterwards.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$next = Join-Path $root '.tools/drumpilot-mcp.next'
if (Test-Path $next) { Remove-Item -Recurse -Force $next }
dotnet publish "$root/src/Drumpilot.Mcp/Drumpilot.Mcp.csproj" -c Release -o $next --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Publishing the MCP server failed." }
Write-Host "Published to $next. Reconnect the server (/mcp) to load it."
