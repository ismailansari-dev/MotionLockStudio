; MotionLock Studio 1.0 — Inno Setup Installer Script
; Safe per-user install (no admin required, no SYSTEM services, no LogonUI/LockApp hooks)

#define MyAppName "MotionLock Studio"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "MotionLock Studio Contributors"
#define MyAppExeName "MotionLockStudio.exe"
#define PublishDir "..\artifacts\publish"

[Setup]
AppId={{7E8A4E61-4C5A-4E91-9A2D-1F7C9E6C1001}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion=1.0.0.0
VersionInfoProductVersion=1.0.0
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\MotionLockStudio
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
AppMutex=Local\MotionLockStudio_SingleInstance_Mutex
LicenseFile=..\LICENSE
OutputDir=..\artifacts\installer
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

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
