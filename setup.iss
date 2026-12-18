; Rasura — Inno Setup script (built by build.ps1 on GitHub)
#ifndef MyAppVersion
  #define MyAppVersion "0.0"
#endif

[Setup]
AppId={{8F3C2A51-6B7D-4E2A-9C1F-5A7B3D9E2C41}
AppName=Rasura
AppVersion={#MyAppVersion}
AppVerName=Rasura {#MyAppVersion}
AppPublisher=Samir
DefaultDirName={autopf}\Rasura
; Same AppId as "Samir Uninstaller" 1.x so it upgrades in place, but into the new folder
UsePreviousAppDir=no
UsePreviousGroup=no
DefaultGroupName=Rasura
DisableProgramGroupPage=yes
OutputDir=out
OutputBaseFilename=Rasura-Setup-{#MyAppVersion}
SetupIconFile=app.ico
UninstallDisplayIcon={app}\Rasura.exe
UninstallDisplayName=Rasura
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
Source: "publish\Rasura.exe"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Leftovers of the old name "Samir Uninstaller" (1.0 - 1.6)
Type: filesandordirs; Name: "{autopf}\Samir Uninstaller"
Type: files; Name: "{autoprograms}\Samir Uninstaller.lnk"
Type: files; Name: "{autodesktop}\Samir Uninstaller.lnk"

[Icons]
Name: "{autoprograms}\Rasura"; Filename: "{app}\Rasura.exe"
Name: "{autodesktop}\Rasura"; Filename: "{app}\Rasura.exe"; Tasks: desktopicon

[UninstallRun]
; Stop the background monitor and remove its logon task
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM Rasura.exe"; Flags: runhidden; RunOnceId: "StopMonitor"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Rasura Monitor"" /F"; Flags: runhidden; RunOnceId: "DeleteMonitorTask"

[Run]
; Normal install: optional "Launch" checkbox on the last page
Filename: "{app}\Rasura.exe"; Description: "{cm:LaunchProgram,Rasura}"; Flags: nowait postinstall skipifsilent shellexec
; Silent install (in-app update): start the new version automatically
Filename: "{app}\Rasura.exe"; Flags: nowait shellexec; Check: WizardSilent

[Code]
// Before files are copied: stop the old "Samir Uninstaller" monitor and remove its logon task,
// so the old folder can be deleted ([InstallDelete] runs right after this step).
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssInstall then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM SamirUninstaller.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "Samir Uninstaller Monitor" /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;
