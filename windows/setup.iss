; The installer: one file for every Windows PC, whichever processor it has. It needs no administrator and asks nothing.
; Inno Setup makes it from what package.ps1 made on both kinds of PC:
;   ISCC /DVersion=1.0 /DFrom=<folder with an x64 and an arm64 folder> windows\setup.iss
; setup.ps1 does that.
#define Name "simple_video_editor"
#define Page "https://github.com/lowkeyspectator/simple_video_editor"

[Setup]
; Never change this: it is how a newer version finds the older one.
AppId={{C16E2285-1FA9-40A3-B6F5-1A3636144B6C}
AppName={#Name}
AppVersion={#Version}
AppPublisher=lowkeyspectator
AppPublisherURL={#Page}
AppSupportURL={#Page}/issues
AppUpdatesURL={#Page}/releases
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#Name}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
ArchitecturesAllowed=x64compatible or arm64
ArchitecturesInstallIn64BitMode=x64compatible or arm64
; Windows 10 version 2004
MinVersion=10.0.19041
WizardStyle=modern dynamic windows11
SetupIconFile=App\Assets\icon.ico
UninstallDisplayIcon={app}\{#Name}.exe
Compression=lzma2/max
SolidCompression=yes
OutputDir=artifacts\package
OutputBaseFilename={#Name}-{#Version}-windows-setup

[Files]
Source: "{#From}\arm64\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion; Check: IsArm64
Source: "{#From}\x64\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion solidbreak; Check: not IsArm64

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Name}.exe"

; Offers the app under "Open with" for videos. What opens them by itself stays as it is.
[Registry]
#define Entry "Software\Classes\Applications\" + Name + ".exe"
Root: HKA; Subkey: "{#Entry}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#Name}"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#Entry}\shell\open\command"; ValueType: string; ValueData: """{app}\{#Name}.exe"" ""%1"""
#dim Kinds[10] {".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi", ".wmv", ".mts", ".m2ts", ".3gp"}
#define I
#sub Kind
Root: HKA; Subkey: "{#Entry}\SupportedTypes"; ValueType: string; ValueName: "{#Kinds[I]}"; ValueData: ""
#endsub
#for {I = 0; I < DimOf(Kinds); I++} Kind

[Run]
Filename: "{app}\{#Name}.exe"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent

; Only what can be made again. The highlights, their footage and the settings stay.
[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\{#Name}\Cache"
