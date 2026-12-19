; UpRoot — Inno Setup script (built by build.ps1 on GitHub)
#ifndef MyAppVersion
  #define MyAppVersion "0.0"
#endif

[Setup]
AppId={{8F3C2A51-6B7D-4E2A-9C1F-5A7B3D9E2C41}
AppName=UpRoot
AppVersion={#MyAppVersion}
AppVerName=UpRoot {#MyAppVersion}
AppPublisher=Samir
DefaultDirName={autopf}\UpRoot
; Same AppId as "Samir Uninstaller" / "Rasura" so it upgrades in place, but into the new folder
UsePreviousAppDir=no
UsePreviousGroup=no
DefaultGroupName=UpRoot
DisableProgramGroupPage=yes
OutputDir=out
OutputBaseFilename=UpRoot-Setup-{#MyAppVersion}
SetupIconFile=app.ico
UninstallDisplayIcon={app}\UpRoot.exe
UninstallDisplayName=UpRoot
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
Source: "publish\UpRoot.exe"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Leftovers of the earlier names "Samir Uninstaller" (1.0 - 1.6) and "Rasura" (1.7 - 1.8)
Type: filesandordirs; Name: "{autopf}\Samir Uninstaller"
Type: files; Name: "{autoprograms}\Samir Uninstaller.lnk"
Type: files; Name: "{autodesktop}\Samir Uninstaller.lnk"
Type: filesandordirs; Name: "{autopf}\Rasura"
Type: files; Name: "{autoprograms}\Rasura.lnk"
Type: files; Name: "{autodesktop}\Rasura.lnk"

[Icons]
Name: "{autoprograms}\UpRoot"; Filename: "{app}\UpRoot.exe"
Name: "{autodesktop}\UpRoot"; Filename: "{app}\UpRoot.exe"; Tasks: desktopicon

[UninstallRun]
; Stop the background monitor and remove its logon task
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM UpRoot.exe"; Flags: runhidden; RunOnceId: "StopMonitor"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""UpRoot Monitor"" /F"; Flags: runhidden; RunOnceId: "DeleteMonitorTask"

[Run]
; Normal install: optional "Launch" checkbox on the last page
Filename: "{app}\UpRoot.exe"; Description: "{cm:LaunchProgram,UpRoot}"; Flags: nowait postinstall skipifsilent shellexec
; Silent install (in-app update): start the new version automatically
Filename: "{app}\UpRoot.exe"; Flags: nowait shellexec; Check: WizardSilent

[Code]
// Before files are copied: stop the monitors of the earlier names and remove their logon tasks,
// so the old folders can be deleted ([InstallDelete] runs right after this step).
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssInstall then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM SamirUninstaller.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "Samir Uninstaller Monitor" /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Rasura.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "Rasura Monitor" /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;

// Uninstall: remove the "UpRoot" entries of the Explorer right-click menu (written by the app)
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteKeyIncludingSubkeys(HKLM, 'Software\Classes\*\shell\UpRoot');
    RegDeleteKeyIncludingSubkeys(HKLM, 'Software\Classes\Directory\shell\UpRoot');
  end;
end;
