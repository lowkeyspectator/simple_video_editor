; The installer: one file for every Windows PC, whichever processor it has. It needs no administrator. One click on
; Install puts the app into the Start menu and opens it.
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
AppVerName={#Name} {#Version}
AppPublisher=lowkeyspectator
AppPublisherURL={#Page}
AppSupportURL={#Page}/issues
AppUpdatesURL={#Page}/releases
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#Name}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableFinishedPage=yes
; Setup closes the app itself, see CloseApp. Windows' Restart Manager would also close every other program that just looks
; into one of the app's files. On GitHub's machines that was the program that runs the tests.
CloseApplications=no
ArchitecturesAllowed=x64compatible or arm64
ArchitecturesInstallIn64BitMode=x64compatible or arm64
; Windows 10 version 2004
MinVersion=10.0.19041
; Windows remembers icons, and what opens which files. This tells it to look again.
ChangesAssociations=yes
WizardStyle=modern dynamic windows11
WizardSizePercent=100
WizardSmallImageFile=setup.png
WizardSmallImageFileDynamicDark=setup.png
SetupIconFile=App\Assets\icon.ico
UninstallDisplayName={#Name}
UninstallDisplayIcon={app}\{#Name}.exe
Compression=lzma2/ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
OutputDir=artifacts\package
OutputBaseFilename={#Name}-{#Version}-windows-setup

[Files]
Source: "{#From}\arm64\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion; Check: IsArm64
Source: "{#From}\x64\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion solidbreak; Check: not IsArm64

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Name}.exe"; Comment: "Keep the best moments of your videos"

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
Filename: "{app}\{#Name}.exe"; Flags: nowait skipifsilent

; Only what can be made again. The highlights, their footage and the settings stay.
[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\{#Name}\Cache"

[Messages]
SetupWindowTitle=%1
SetupAppTitle={#Name}
WizardReady={#Name}
ReadyLabel1=Watch your videos, press one button to keep the best moments, and share them.
ReadyLabel2b=Click Install to add it to the Start menu and open it. You don't need to be an administrator, and you can remove it at any time in Windows Settings, under Apps.%n%nIt is free and open source. It contains parts by Microsoft and others. By installing it you accept their terms, which come with it in the file Licenses.txt.
ConfirmUninstall=Remove %1 from this PC?%n%nYour highlights and their footage stay in your Videos folder.

[Code]
function FindWindowEx(Parent, After: HWND; ClassName: String; Title: UINT_PTR): HWND; external 'FindWindowExW@user32.dll stdcall';
function GetWindowThreadProcessId(Window: HWND; var Id: DWORD): DWORD; external 'GetWindowThreadProcessId@user32.dll stdcall';
function OpenProcess(Rights: DWORD; Inherit: BOOL; Id: DWORD): THandle; external 'OpenProcess@kernel32.dll stdcall';
function QueryFullProcessImageName(Process: THandle; Flags: DWORD; Path: String; var Size: DWORD): Integer; external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function WaitForSingleObject(Process: THandle; Time: DWORD): DWORD; external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Process: THandle): BOOL; external 'CloseHandle@kernel32.dll stdcall';

{ Closes the app the way its own X does. While it exports it asks first, so this gives up after a while. }
function CloseApp: Boolean;
var
  Window: HWND;
  Process: THandle;
  Id, Size: DWORD;
  Path: String;
begin
  Result := True;
  { The name that every app made with this toolkit has for its windows }
  Window := FindWindowEx(0, 0, 'WinUIDesktopWin32WindowClass', 0);
  while Window <> 0 do
  begin
    GetWindowThreadProcessId(Window, Id);
    Process := OpenProcess($101000, False, Id);
    Size := 1000;
    SetLength(Path, Size);
    if (QueryFullProcessImageName(Process, 0, Path, Size) <> 0) and (CompareText(Copy(Path, 1, Size), ExpandConstant('{app}\{#Name}.exe')) = 0) then
    begin
      PostMessage(Window, 16, 0, 0);
      Result := WaitForSingleObject(Process, 10000) = 0;
      if Result then Log('The app has closed.') else Log('The app is still open.');
    end;
    CloseHandle(Process);
    Window := FindWindowEx(0, Window, 'WinUIDesktopWin32WindowClass', 0);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  { Windows names the buttons, "Try again" or "Retry", so the text doesn't }
  while not CloseApp do
    if SuppressibleMsgBox('{#Name} is still open. If it is exporting, let it finish or stop it, and then try again.', mbInformation, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
    begin
      Result := '{#Name} is still open, so nothing was changed.';
      Exit;
    end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then CloseApp;
end;
