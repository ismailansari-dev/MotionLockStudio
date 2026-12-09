; MotionLock Studio 1.0 — Inno Setup Installer Script
; Safe per-user install (no admin required, no SYSTEM services, no LogonUI/LockApp hooks)

#define MyAppName "MotionLock Studio"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MyProductVersion
  #define MyProductVersion "1.0.0"
#endif
#ifndef MyFileVersion
  #define MyFileVersion "1.0.0.0"
#endif
#define MyAppPublisher "MotionLock Studio Contributors"
#define MyAppExeName "MotionLockStudio.exe"
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

[Setup]
AppId={{7E8A4E61-4C5A-4E91-9A2D-1F7C9E6C1001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyFileVersion}
VersionInfoProductVersion={#MyProductVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\MotionLockStudio
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
AppMutex=Local\MotionLockStudio_SingleInstance_Mutex
CloseApplications=yes
CloseApplicationsFilter=MotionLockStudio.exe,MotionLockStudio.scr
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=MotionLockStudio-Setup-{#MyAppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "libvlc\win-arm64\*,libvlc\win-x86\*,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
  AppExe: String;
begin
  AppExe := ExpandConstant('{app}\{#MyAppExeName}');
  if FileExists(AppExe) then
  begin
    Exec(AppExe, '--stop-all', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(400);
  end;
  Result := True;
end;
