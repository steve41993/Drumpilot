@echo off
rem Starts the Drumpilot MCP server for Claude Code (.mcp.json). A version published by tools/publish-mcp.ps1 waits in
rem .tools\drumpilot-mcp.next (a running server locks its files) and is swapped in here, so a reconnect (/mcp) loads it.
rem The old folder is renamed first: Windows refuses that while a server still uses it, and the old version then runs on.
setlocal
set "TOOLS=%~dp0..\.tools"
if exist "%TOOLS%\drumpilot-mcp.next\Drumpilot.Mcp.dll" (
  rmdir /s /q "%TOOLS%\drumpilot-mcp.old" 2>nul
  if exist "%TOOLS%\drumpilot-mcp" ren "%TOOLS%\drumpilot-mcp" drumpilot-mcp.old 2>nul
  if not exist "%TOOLS%\drumpilot-mcp" move "%TOOLS%\drumpilot-mcp.next" "%TOOLS%\drumpilot-mcp" >nul
)
dotnet "%TOOLS%\drumpilot-mcp\Drumpilot.Mcp.dll"
