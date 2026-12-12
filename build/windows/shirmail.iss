; SPDX-License-Identifier: AGPL-3.0-or-later
; Shirmail per-user installer (no administrator rights). Build with Inno Setup 6:
;   iscc /DAppVersion=0.1.8 /DSourceDir=..\..\artifacts\publish\win-x64 build\windows\shirmail.iss

#ifndef AppVersion
  #define AppVersion "0.1.9"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\publish\win-x64"
#endif

[Setup]
AppId={{6C3F1E9A-5B7D-4E2A-9C61-0F8B2D4A7E15}
AppName=Shirmail
AppVersion={#AppVersion}
AppPublisher=Lejiww
AppCopyright=Copyright (C) 2026 Lejiww — AGPL-3.0-or-later
DefaultDirName={localappdata}\Programs\Shirmail
DefaultGroupName=Shirmail
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\..\artifacts\installers
OutputBaseFilename=Shirmail-Setup-{#AppVersion}-win-x64
SetupIconFile=..\..\src\Shirmail.Desktop\Assets\Icons\shirmail.ico
UninstallDisplayIcon={app}\Shirmail.exe
LicenseFile=..\..\LICENSE
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\NOTICE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Shirmail"; Filename: "{app}\Shirmail.exe"
Name: "{userdesktop}\Shirmail"; Filename: "{app}\Shirmail.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Registry]
; "Start with Windows" is set from Shirmail's settings; nothing is written here, but the entry (and the
; state the Windows startup list keeps for it) leaves with the application.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Shirmail"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueType: none; ValueName: "Shirmail"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\Shirmail.exe"; Description: "{cm:LaunchProgram,Shirmail}"; Flags: nowait postinstall skipifsilent
; An update started from Shirmail itself runs silently, then starts Shirmail again.
Filename: "{app}\Shirmail.exe"; Flags: nowait skipifnotsilent; Check: RelaunchAsked

[Code]
function RelaunchAsked: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;

// The local cache and preferences are kept unless the user explicitly asks to remove them.
// Messages stay on the mail servers either way.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  // A silent uninstall never deletes them: only an explicit "Yes" from the user does.
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    if MsgBox('Also delete Shirmail local data (cached messages, drafts, unsent messages, settings) from this computer?' + #13#10#13#10 +
              'Your messages on the mail servers are not affected. Saved passwords remain in Windows Credential Manager under "Shirmail/..." entries; remove your accounts in Shirmail before uninstalling to delete them.',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{userappdata}\Shirmail'), True, True, True);
end;
