#define AppName "AHK Manager"
#define AppVersion "0.1.0-beta.18"
#define AppPublisher "AHK Manager"
#define AppExeName "AHKManager.exe"

[Setup]
AppId={{59DA62AD-3C2A-4C5F-AE47-82B41EB5B36F}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\AHK Manager
DefaultGroupName=AHK Manager
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#AppExeName}
CloseApplications=yes
OutputDir=bin\BetaInstaller
OutputBaseFilename=AHKManager-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "bin\Beta18GitHubPublish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
Root: HKCU; Subkey: "Software\Classes\ahkmanager-auth"; ValueType: string; ValueName: ""; ValueData: "URL:AHK Manager Authentication"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\ahkmanager-auth"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\ahkmanager-auth\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"",0"
Root: HKCU; Subkey: "Software\Classes\ahkmanager-auth\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""

[Icons]
Name: "{autoprograms}\AHK Manager"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\AHK Manager"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,AHK Manager}"; Flags: postinstall nowait skipifsilent
