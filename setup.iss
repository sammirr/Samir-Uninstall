; Samir Uninstaller — Inno Setup script (built by build.ps1 on GitHub)
#ifndef MyAppVersion
  #define MyAppVersion "0.0"
#endif

[Setup]
AppId={{8F3C2A51-6B7D-4E2A-9C1F-5A7B3D9E2C41}
AppName=Samir Uninstaller
AppVersion={#MyAppVersion}
AppVerName=Samir Uninstaller {#MyAppVersion}
AppPublisher=Samir
DefaultDirName={autopf}\Samir Uninstaller
DefaultGroupName=Samir Uninstaller
DisableProgramGroupPage=yes
OutputDir=out
OutputBaseFilename=SamirUninstaller-Setup-{#MyAppVersion}
SetupIconFile=app.ico
UninstallDisplayIcon={app}\SamirUninstaller.exe
UninstallDisplayName=Samir Uninstaller
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "publish\SamirUninstaller.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Samir Uninstaller"; Filename: "{app}\SamirUninstaller.exe"
Name: "{autodesktop}\Samir Uninstaller"; Filename: "{app}\SamirUninstaller.exe"; Tasks: desktopicon

[UninstallRun]
; Stop the background monitor and remove its logon task
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM SamirUninstaller.exe"; Flags: runhidden; RunOnceId: "StopMonitor"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Samir Uninstaller Monitor"" /F"; Flags: runhidden; RunOnceId: "DeleteMonitorTask"

[Run]
; Normal install: optional "Launch" checkbox on the last page
Filename: "{app}\SamirUninstaller.exe"; Description: "{cm:LaunchProgram,Samir Uninstaller}"; Flags: nowait postinstall skipifsilent shellexec
; Silent install (in-app update): start the new version automatically
Filename: "{app}\SamirUninstaller.exe"; Flags: nowait shellexec; Check: WizardSilent
