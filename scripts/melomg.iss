; Meloberry MELOMG Standalone Installer Script (Inno Setup 6)
;
; Usage (from modules/melomg):
;   dotnet publish src\Melomg.Cli\Melomg.Cli.csproj -c Release -r win-x64
;   iscc scripts\melomg.iss

#ifndef AppVersion
  #define AppVersion "2.4.0"
#endif

#ifndef OutputDir
  #define OutputDir "..\app\installers"
#endif

[Setup]
AppId={{D71F4A92-9E30-4B18-8E55-6A12C489E303}
AppName=Meloberry MELOMG
AppVersion={#AppVersion}
AppVerName=Meloberry MELOMG {#AppVersion}
AppPublisher=Meloberry
AppPublisherURL=https://github.com/doc-shashank/meloberry-melomg/
DefaultDirName={autopf}\Meloberry\MELOMG
DefaultGroupName=Meloberry MELOMG
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
OutputDir={#OutputDir}
OutputBaseFilename=Meloberry-MELOMG-{#AppVersion}-Setup
ChangesEnvironment=yes
UninstallDisplayIcon={app}\melomg.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addtopath"; Description: "Add MELOMG (melomg) to PATH"; GroupDescription: "Environment:"

[Files]
Source: "..\app\meloberry-melomg-{#AppVersion}.exe"; DestDir: "{app}"; DestName: "melomg.exe"; Flags: ignoreversion
Source: "..\docs\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Code]
procedure ModifyPath(Add: Boolean);
var
  RootKey: Integer;
  SubKey, CurPath, TargetDir, UpperPath, UpperTarget: string;
  P: Integer;
begin
  if IsAdminInstallMode then
  begin
    RootKey := HKLM;
    SubKey := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  end
  else
  begin
    RootKey := HKCU;
    SubKey := 'Environment';
  end;

  if not RegQueryStringValue(RootKey, SubKey, 'Path', CurPath) then
    CurPath := '';

  TargetDir := ExpandConstant('{app}');
  UpperPath := ';' + Uppercase(CurPath) + ';';
  UpperTarget := ';' + Uppercase(TargetDir) + ';';

  if Add then
  begin
    if Pos(UpperTarget, UpperPath) = 0 then
    begin
      if (CurPath <> '') and (CurPath[Length(CurPath)] <> ';') then
        CurPath := CurPath + ';';
      CurPath := CurPath + TargetDir;
      RegWriteExpandStringValue(RootKey, SubKey, 'Path', CurPath);
    end;
  end
  else
  begin
    P := Pos(UpperTarget, UpperPath);
    if P > 0 then
    begin
      Delete(CurPath, P, Length(TargetDir) + 1);
      if (Length(CurPath) > 0) and (CurPath[Length(CurPath)] = ';') then
        Delete(CurPath, Length(CurPath), 1);
      RegWriteExpandStringValue(RootKey, SubKey, 'Path', CurPath);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    ModifyPath(True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    ModifyPath(False);
end;
