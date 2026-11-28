; Drumpilot installer (#175), built by tools/installer/build-release.ps1 with Inno Setup 6:
;   ISCC.exe /DAppVersion=0.1.13 /DSourceDir=<publish folder> Drumpilot.iss
; A per-user install (no admin rights) to %LOCALAPPDATA%\Programs\Drumpilot, a Start menu entry, an optional desktop shortcut,
; upgrade in place and an uninstaller. The library, settings and media live in %LOCALAPPDATA%\Drumpilot and are never touched.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts"
#endif

[Setup]
; The AppId identifies the installation for upgrades and the uninstaller: never change it.
AppId={{6496F40A-860B-421A-9442-C8908D0B250F}
AppName=Drumpilot
AppVersion={#AppVersion}
AppVerName=Drumpilot {#AppVersion}
AppPublisher=Drumpilot
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Drumpilot
; The folder is fixed: an upgrade clears it (see [InstallDelete]), which must never hit a folder the user chose for other things.
DisableDirPage=yes
; #218: an install from before the rename lived in Programs\DrumTrainer; the upgrade goes to the new folder, not the previous one.
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Drumpilot-Setup-{#AppVersion}
SetupIconFile=..\..\src\Drumpilot.App\Assets\drumpilot.ico
UninstallDisplayIcon={app}\Drumpilot.exe
UninstallDisplayName=Drumpilot
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; An open Drumpilot is asked to close before its files are replaced.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Upgrade in place without files left over from an older version (only the program folder; the user data is elsewhere).
Type: filesandordirs; Name: "{app}\*"
; #218: the program folder and shortcuts of the versions before the rename (0.1.14.2 and older); the data moves with the app.
Type: filesandordirs; Name: "{localappdata}\Programs\DrumTrainer"
Type: files; Name: "{autoprograms}\DrumTrainer.lnk"
Type: files; Name: "{autodesktop}\DrumTrainer.lnk"

[UninstallDelete]
; The upgrade above clears the uninstall log as well, so the new log does not know it created the folder: remove it when empty.
Type: dirifempty; Name: "{app}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Drumpilot"; Filename: "{app}\Drumpilot.exe"
Name: "{autodesktop}\Drumpilot"; Filename: "{app}\Drumpilot.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Drumpilot.exe"; Description: "{cm:LaunchProgram,Drumpilot}"; Flags: nowait postinstall skipifsilent
