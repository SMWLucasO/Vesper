; A stable per-user identity lets Windows upgrade Vesper in place.
[Setup]
AppId={{4F05286A-5AAB-460F-A110-3B836C42EE99}
AppName=Vesper
AppVersion={#AppVersion}
AppVerName=Vesper {#AppVersion}
AppPublisher=SMWLucasO
AppPublisherURL=https://github.com/SMWLucasO/Vesper
AppSupportURL=https://github.com/SMWLucasO/Vesper/issues
AppUpdatesURL=https://github.com/SMWLucasO/Vesper/releases/latest
DefaultDirName={localappdata}\Programs\Vesper
DefaultGroupName=Vesper
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\..\src\Vesper\Vesper.ico
UninstallDisplayIcon={app}\Vesper.exe
UninstallDisplayName=Vesper
VersionInfoVersion={#FileVersion}
VersionInfoProductVersion={#FileVersion}
VersionInfoDescription=Vesper for Windows
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
OutputDir={#ReleaseDir}
OutputBaseFilename={#OutputName}

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\Vesper"; Filename: "{app}\Vesper.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Vesper"; Filename: "{app}\Vesper.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Vesper.exe"; Description: "{cm:LaunchProgram,Vesper}"; Flags: nowait postinstall skipifsilent
