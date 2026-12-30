; SPDX-License-Identifier: GPL-3.0-only
; Windows installer for Presenter for Church (Inno Setup 6).
; Built by tools/ci/package.sh on the Windows runner:
;   iscc /DAppVersion=<semver> /DFileVersion=<x.y.z.n> /DSourceDir=<staged files> /DOutputDir=<dist> pfc.iss
; The installer is not code-signed yet, so Windows SmartScreen asks for confirmation on first start.

#ifndef AppVersion
  #define AppVersion "0.0.0-dev"
#endif
#ifndef FileVersion
  #define FileVersion "0.0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir must point at the staged files (dist/pfc-<version>-windows-x64)
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "Presenter for Church"
#define AppExe "pfc-desktop.exe"

[Setup]
; A fixed AppId lets every later installer upgrade this installation in place. Never change it.
AppId={{6F1C2B9E-4D7A-4E3B-9C55-2A8E0F3D1B47}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Presenter for Church contributors
AppPublisherURL=https://github.com/nielsverhoeven/PresenterForChurch
AppSupportURL=https://github.com/nielsverhoeven/PresenterForChurch/issues
AppUpdatesURL=https://github.com/nielsverhoeven/PresenterForChurch/releases
VersionInfoVersion={#FileVersion}
VersionInfoProductVersion={#FileVersion}
; The text form is the same in every binary of a build (code signing checks it).
VersionInfoProductTextVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-machine install by default (needed for the firewall rules); the user may choose a per-user install instead.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
LicenseFile={#SourceDir}\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=pfc-{#AppVersion}-windows-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
UninstallDisplayName={#AppName}
SetupIconFile=..\..\src\dotnet\Pfc.Desktop\Assets\pfc.ico
; The logo in the installer's own windows, in sizes for each display scaling. Made by design/brand/make-installer-images.py.
WizardImageFile=images\wizard-large-*.bmp
WizardSmallImageFile=images\wizard-small-*.bmp
UninstallDisplayIcon={app}\{#AppExe}
; Close a running app before files are replaced (upgrades). "force": pfc-desktop also runs without a window while an AI tool is
; open ("pfc-desktop mcp"); that one has no window to close. The application itself is still asked first.
CloseApplications=force
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
en.FirewallTask=Allow the app, the remote server and NDI output through Windows Firewall (private and domain networks)
nl.FirewallTask=De app, de remote-server en de NDI-uitvoer toestaan in Windows Firewall (privé- en domeinnetwerken)
de.FirewallTask=Die App, den Remote-Server und die NDI-Ausgabe in der Windows-Firewall zulassen (private und Domänennetzwerke)
fr.FirewallTask=Autoriser l'application, le serveur de télécommande et la sortie NDI dans le pare-feu Windows (réseaux privés et de domaine)
en.NdiNote=NDI output needs the free NDI runtime (NDI Tools from ndi.video). It is not included in this installer.
nl.NdiNote=NDI-uitvoer heeft de gratis NDI-runtime nodig (NDI Tools van ndi.video). Die zit niet in deze installer.
de.NdiNote=Die NDI-Ausgabe benötigt die kostenlose NDI-Runtime (NDI Tools von ndi.video). Sie ist nicht in diesem Installationsprogramm enthalten.
fr.NdiNote=La sortie NDI nécessite le runtime NDI gratuit (NDI Tools sur ndi.video). Il n'est pas inclus dans ce programme d'installation.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "firewall"; Description: "{cm:FirewallTask}"; Check: IsAdminInstallMode

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{#AppName} - getting started"; Filename: "{app}\GETTING-STARTED.md"; Check: FileExists(ExpandConstant('{app}\GETTING-STARTED.md'))
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Remove old rules first so that upgrades do not stack duplicates.
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden; Tasks: firewall
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow profile=private,domain program=""{app}\pfc-desktop.exe"""; Flags: runhidden; Tasks: firewall
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow profile=private,domain program=""{app}\pfc-host.exe"""; Flags: runhidden; Tasks: firewall
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow profile=private,domain program=""{app}\Pfc.NdiGateway.exe"""; Flags: runhidden; Tasks: firewall
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; Flags: runhidden; RunOnceId: "RemoveFirewallRules"; Check: IsAdminInstallMode

[Code]
procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + CustomMessage('NdiNote');
end;
