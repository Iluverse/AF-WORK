; Installeur AF-WORK (Inno Setup 6) — compilé par build.ps1
; Installation par utilisateur (pas de droits administrateur), raccourcis, désinstallation propre.

#define AppName "AF-WORK"
#ifndef AppVersion
  #define AppVersion "0.4.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif

[Setup]
AppId={{B00212A7-9501-4C77-9DB7-56FEC701BD91}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=AF-WORK
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=AF-WORK-Setup-{#AppVersion}
SetupIconFile=..\Assets\af-work.ico
UninstallDisplayIcon={app}\AF-WORK.exe
Compression=lzma2/ultra
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Languages]
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "Créer un raccourci sur le Bureau"; GroupDescription: "Raccourcis :"

[Files]
Source: "{#SourceDir}\AF-WORK.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\AF-WORK.exe"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\AF-WORK.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AF-WORK.exe"; Description: "Lancer AF-WORK"; Flags: nowait postinstall skipifsilent
