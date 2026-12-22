; Inno Setup script for the NEXUS setup program.
; Compile with scripts/build-installer.ps1, or directly:
;   ISCC.exe /DAppVersion=1.1.0 /DDistDirectory=C:\path\to\dist installer\NEXUS.iss
;
; The setup program installs per user by default (no administrator rights needed), adds
; NEXUS to the Start menu and registers an uninstaller. An administrator can choose
; "install for all users" on the first page.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

#ifndef DistDirectory
  #define DistDirectory "..\dist"
#endif

#define AppName "NEXUS"
#define AppPublisher "MEX-creator"
#define AppURL "https://github.com/MEX-creator/NEXUS"
#define AppId "{{B6E3B0F2-4C1D-4E8A-9F3A-7D2C5A1E9B41}"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}/issues
AppUpdatesURL={#AppURL}/releases
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} setup program
DefaultDirName={autopf}\NEXUS
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts
OutputBaseFilename=NEXUS-{#AppVersion}-setup-x64
SetupIconFile=..\src\NEXUS.App\Assets\NEXUS.ico
UninstallDisplayIcon={app}\NEXUS.App.exe
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Published application output only; symbols and docs that no user needs are left out.
Source: "{#DistDirectory}\*"; Excludes: "*.pdb,*.xml,*.lib,*.exp,*.ilk"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\INSTALL.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\NEXUS"; Filename: "{app}\NEXUS.App.exe"; WorkingDir: "{app}"; Comment: "NEXUS - Gaming, Network and System"
Name: "{autoprograms}\Uninstall NEXUS"; Filename: "{uninstallexe}"; Comment: "Remove NEXUS"
Name: "{autodesktop}\NEXUS"; Filename: "{app}\NEXUS.App.exe"; WorkingDir: "{app}"; Comment: "NEXUS"; Tasks: desktopicon

[Run]
Filename: "{app}\NEXUS.App.exe"; Description: "{cm:LaunchProgram,NEXUS}"; Flags: nowait postinstall skipifsilent
