; Meloberry MELOMG Standalone Installer Script (Inno Setup 6)
;
; Usage (from modules/melomg):
;   dotnet publish src\Melomg.Cli\Melomg.Cli.csproj -c Release -r win-x64
;   iscc scripts\melomg.iss

#ifndef AppVersion
  #define AppVersion "2.6.0"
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
DisableWelcomePage=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE.txt
SetupIconFile=icons\melomg.ico
OutputDir={#OutputDir}
OutputBaseFilename=Meloberry-MELOMG-{#AppVersion}-Setup
ChangesEnvironment=yes
UninstallDisplayIcon={app}\melomg.exe
CloseApplications=yes
CloseApplicationsFilter=*.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addtopath"; Description: "Add MELOMG (melomg) to PATH"; GroupDescription: "Environment (PATH):"

[InstallDelete]
Type: filesandordirs; Name: "{app}\docs"

[Files]
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\app\meloberry-melomg-{#AppVersion}.exe"; DestDir: "{app}"; DestName: "melomg.exe"; Flags: ignoreversion
Source: "..\docs\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Code]
const
  SUITE_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{3A91C7F4-7B22-4C61-B19E-5F04D829B202}_is1';
  MELOMG_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D71F4A92-9E30-4B18-8E55-6A12C489E303}_is1';
  WM_SETTINGCHANGE = $001A;
  SMTO_ABORTIFHUNG = 2;

type
  TInstallMode = (imFresh, imUpdate, imRepair, imDowngrade);
  TMaintenanceAction = (maNone, maRepair, maUninstall, maExit);

var
  InstallMode: TInstallMode;
  ExistingVersion: string;
  ExistingUninstallCmd: string;
  MaintenancePage: TInputOptionWizardPage;
  MaintenanceAction: TMaintenanceAction;
  SilentExit: Boolean;

function SendMessageTimeoutW(
  hWnd: HWND; Msg: Cardinal; wParam: Cardinal; lParam: string;
  fuFlags, uTimeout: Cardinal; var lpdwResult: DWORD): Longint;
  external 'SendMessageTimeoutW@user32.dll stdcall';

procedure BroadcastEnvironmentChange;
var
  MsgResult: DWORD;
begin
  SendMessageTimeoutW(HWND_BROADCAST, WM_SETTINGCHANGE, 0, 'Environment', SMTO_ABORTIFHUNG, 5000, MsgResult);
end;

function NormalizePathSegment(S: string): string;
begin
  Result := Trim(S);
  while (Length(Result) > 0) and (Result[Length(Result)] = '\') do
    Delete(Result, Length(Result), 1);
end;

function UpdatePathEntry(TargetDir: string; Add: Boolean): Boolean;
var
  RootKey: Integer;
  SubKey, CurPath, NewPath, NormTarget, Segment, Remainder: string;
  P: Integer;
  Found, Modified: Boolean;
begin
  Result := False;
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

  NormTarget := Uppercase(NormalizePathSegment(TargetDir));
  if NormTarget = '' then
    Exit;

  Remainder := CurPath;
  NewPath := '';
  Found := False;
  Modified := False;

  while Remainder <> '' do
  begin
    P := Pos(';', Remainder);
    if P > 0 then
    begin
      Segment := Copy(Remainder, 1, P - 1);
      Remainder := Copy(Remainder, P + 1, Length(Remainder) - P);
    end
    else
    begin
      Segment := Remainder;
      Remainder := '';
    end;

    Segment := Trim(Segment);
    if Segment = '' then
      Continue;

    if Uppercase(NormalizePathSegment(Segment)) = NormTarget then
    begin
      if Add and (not Found) then
      begin
        Found := True;
        if NewPath <> '' then
          NewPath := NewPath + ';';
        NewPath := NewPath + Segment;
      end
      else
        Modified := True;
    end
    else
    begin
      if NewPath <> '' then
        NewPath := NewPath + ';';
      NewPath := NewPath + Segment;
    end;
  end;

  if Add and (not Found) then
  begin
    if NewPath <> '' then
      NewPath := NewPath + ';';
    NewPath := NewPath + NormalizePathSegment(TargetDir);
    Modified := True;
  end;

  if Modified then
    RegWriteExpandStringValue(RootKey, SubKey, 'Path', NewPath);

  Result := Modified;
end;

function QueryUninstallRoot(RootKey: Integer; SubKey: string;
  var OutVersion, OutLocation, OutUninstall: string): Boolean;
begin
  Result := RegKeyExists(RootKey, SubKey);
  if not Result then
    Exit;

  if not RegQueryStringValue(RootKey, SubKey, 'DisplayVersion', OutVersion) then
    OutVersion := '';
  if not RegQueryStringValue(RootKey, SubKey, 'InstallLocation', OutLocation) then
    OutLocation := '';
  if not RegQueryStringValue(RootKey, SubKey, 'UninstallString', OutUninstall) then
    OutUninstall := '';
end;

function FindInstalledEntry(SubKey: string;
  var FoundRoot: Integer; var FoundVersion, FoundLocation, FoundUninstall: string): Boolean;
begin
  if IsAdminInstallMode then
  begin
    if QueryUninstallRoot(HKLM, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKLM;
      Result := True;
      Exit;
    end;
    if QueryUninstallRoot(HKCU, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKCU;
      Result := True;
      Exit;
    end;
  end
  else
  begin
    if QueryUninstallRoot(HKCU, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKCU;
      Result := True;
      Exit;
    end;
    if QueryUninstallRoot(HKLM, SubKey, FoundVersion, FoundLocation, FoundUninstall) then
    begin
      FoundRoot := HKLM;
      Result := True;
      Exit;
    end;
  end;

  FoundRoot := 0;
  FoundVersion := '';
  FoundLocation := '';
  FoundUninstall := '';
  Result := False;
end;

function IsAppInstalled(SubKey: string): Boolean;
begin
  Result := RegKeyExists(HKCU, SubKey) or RegKeyExists(HKLM, SubKey);
end;

procedure SplitSemVer(Ver: string; var Core, Pre: string);
var
  PlusPos, DashPos: Integer;
begin
  Core := Trim(Ver);
  Pre := '';

  PlusPos := Pos('+', Core);
  if PlusPos > 0 then
    Core := Copy(Core, 1, PlusPos - 1);

  DashPos := Pos('-', Core);
  if DashPos > 0 then
  begin
    Pre := Copy(Core, DashPos + 1, Length(Core) - DashPos);
    Core := Copy(Core, 1, DashPos - 1);
  end;
end;

function CompareSemVer(VerA, VerB: string; var Cmp: Integer): Boolean;
var
  CoreA, PreA, CoreB, PreB: string;
  PackedA, PackedB: Int64;
begin
  Result := False;
  Cmp := 0;
  SplitSemVer(VerA, CoreA, PreA);
  SplitSemVer(VerB, CoreB, PreB);

  if not (StrToVersion(CoreA, PackedA) and StrToVersion(CoreB, PackedB)) then
    Exit;

  Result := True;
  Cmp := ComparePackedVersion(PackedA, PackedB);
  if Cmp <> 0 then
    Exit;

  if (PreA = '') and (PreB = '') then
    Cmp := 0
  else if (PreA <> '') and (PreB = '') then
    Cmp := -1
  else if (PreA = '') and (PreB <> '') then
    Cmp := 1
  else
  begin
    Cmp := CompareText(PreA, PreB);
    if Cmp < 0 then
      Cmp := -1
    else if Cmp > 0 then
      Cmp := 1;
  end;
end;

function InitializeSetup: Boolean;
var
  SuiteRoot, ExpectedRoot, OppositeRoot, Cmp: Integer;
  FoundVer, FoundLoc, FoundUnins: string;
  SuiteVer, SuiteLoc, SuiteUnins: string;
  ScopeExisting, ScopeCurrent: string;
begin
  Result := True;
  InstallMode := imFresh;
  MaintenanceAction := maNone;
  SilentExit := False;
  ExistingVersion := '';
  ExistingUninstallCmd := '';

  if IsAdminInstallMode then
  begin
    ExpectedRoot := HKLM;
    OppositeRoot := HKCU;
    ScopeExisting := 'Current User';
    ScopeCurrent := 'All Users (machine-wide)';
  end
  else
  begin
    ExpectedRoot := HKCU;
    OppositeRoot := HKLM;
    ScopeExisting := 'All Users (machine-wide)';
    ScopeCurrent := 'Current User';
  end;

  if QueryUninstallRoot(OppositeRoot, MELOMG_UNINSTALL_KEY, FoundVer, FoundLoc, FoundUnins) then
  begin
    SuppressibleMsgBox(
      'Meloberry MELOMG (v' + FoundVer + ') is already installed for ' + ScopeExisting + '.' + #13#10 + #13#10 +
      'You are currently running setup for ' + ScopeCurrent + '. Please re-run this installer using the same installation scope (or uninstall the existing copy first) to avoid duplicate installations.',
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  if QueryUninstallRoot(ExpectedRoot, MELOMG_UNINSTALL_KEY, FoundVer, FoundLoc, FoundUnins) then
  begin
    ExistingVersion := FoundVer;
    ExistingUninstallCmd := FoundUnins;
    if (FoundVer <> '') and CompareSemVer(FoundVer, '{#AppVersion}', Cmp) then
    begin
      if Cmp < 0 then
        InstallMode := imUpdate
      else if Cmp = 0 then
        InstallMode := imRepair
      else
        InstallMode := imDowngrade;
    end
    else
      InstallMode := imRepair;
  end;

  if FindInstalledEntry(SUITE_UNINSTALL_KEY, SuiteRoot, SuiteVer, SuiteLoc, SuiteUnins) then
  begin
    if (SuiteLoc <> '') and FileExists(AddBackslash(SuiteLoc) + 'MELOMG\melomg.exe') then
    begin
      if SuppressibleMsgBox(
        'Meloberry Master Suite (v' + SuiteVer + ') is already installed at:' + #13#10 +
        SuiteLoc + #13#10 + #13#10 +
        'Master Suite already includes melomg.exe. Installing Standalone MELOMG separately may cause PATH conflicts.' + #13#10 + #13#10 +
        'Do you still want to continue with Standalone MELOMG installation?',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDNO then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
end;

procedure InitializeWizard;
begin
  case InstallMode of
    imUpdate:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Update Meloberry MELOMG to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Setup will update Meloberry MELOMG from v' + ExistingVersion + ' to v{#AppVersion}.' + #13#10 + #13#10 +
          'Your existing settings, downloaded ONNX runtime, and models will be preserved.';
      end;
    imRepair:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Meloberry MELOMG {#AppVersion} is Already Installed';
        WizardForm.WelcomeLabel2.Caption :=
          'Meloberry MELOMG v{#AppVersion} is already installed on this computer.' + #13#10 + #13#10 +
          'Click Next to repair the installation, uninstall Meloberry MELOMG, or exit Setup.';
      end;
    imDowngrade:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Downgrade Meloberry MELOMG to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Warning: A newer version (Meloberry MELOMG v' + ExistingVersion + ') is currently installed.' + #13#10 + #13#10 +
          'Continuing will replace it with v{#AppVersion}. Your settings and models will be preserved.';
      end;
  end;

  MaintenancePage := CreateInputOptionPage(
    wpWelcome,
    'Program Maintenance',
    'Repair or remove Meloberry MELOMG v{#AppVersion}.',
    'Meloberry MELOMG v{#AppVersion} is already installed on this computer. Choose how you want to proceed:',
    True,
    False);
  MaintenancePage.Add('Repair or reinstall Meloberry MELOMG v{#AppVersion}');
  MaintenancePage.Add('Uninstall Meloberry MELOMG');
  MaintenancePage.Add('Exit Setup');
  MaintenancePage.SelectedValueIndex := 0;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if SilentExit then
    Confirm := False;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (MaintenancePage <> nil) and (PageID = MaintenancePage.ID) then
    Result := InstallMode <> imRepair;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  UninsExe: string;
  ResultCode: Integer;
begin
  Result := True;
  if (MaintenancePage <> nil) and (CurPageID = MaintenancePage.ID) then
  begin
    case MaintenancePage.SelectedValueIndex of
      0: MaintenanceAction := maRepair;
      1: MaintenanceAction := maUninstall;
      2: MaintenanceAction := maExit;
    end;

    if MaintenanceAction = maExit then
    begin
      SilentExit := True;
      WizardForm.Close;
      Result := False;
      Exit;
    end;

    if MaintenanceAction = maUninstall then
    begin
      UninsExe := RemoveQuotes(Trim(ExistingUninstallCmd));
      if (UninsExe <> '') and FileExists(UninsExe) then
      begin
        Exec(UninsExe, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
        SilentExit := True;
        WizardForm.Close;
      end
      else
      begin
        SuppressibleMsgBox(
          'Could not locate the uninstaller for Meloberry MELOMG:' + #13#10 + ExistingUninstallCmd,
          mbError, MB_OK, IDOK);
      end;
      Result := False;
      Exit;
    end;
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpReady then
  begin
    case InstallMode of
      imUpdate: WizardForm.NextButton.Caption := '&Update';
      imRepair: WizardForm.NextButton.Caption := '&Repair';
      imDowngrade: WizardForm.NextButton.Caption := '&Downgrade';
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if UpdatePathEntry(ExpandConstant('{app}'), WizardIsTaskSelected('addtopath')) then
      BroadcastEnvironmentChange;
  end;
end;

procedure DeleteFileIfExists(FilePath: string);
begin
  if FileExists(FilePath) then
    DeleteFile(FilePath);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppDataDir, PromptMsg: string;
  SuiteRoot: Integer;
  SuiteVer, SuiteLoc, SuiteUnins: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if UpdatePathEntry(ExpandConstant('{app}'), False) then
      BroadcastEnvironmentChange;

    if UninstallSilent then
      Exit;

    if FindInstalledEntry(SUITE_UNINSTALL_KEY, SuiteRoot, SuiteVer, SuiteLoc, SuiteUnins) then
    begin
      if (SuiteLoc <> '') and FileExists(AddBackslash(SuiteLoc) + 'MELOMG\melomg.exe') then
        Exit;
    end;

    AppDataDir := ExpandConstant('{localappdata}\Meloberry');
    if not DirExists(AppDataDir) then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry MELOMG user data from:' + #13#10 +
      AppDataDir + #13#10 + #13#10 +
      'This will delete:' + #13#10 +
      '  - melomg\ (Suite-shared MELOMG cache)' + #13#10 +
      '  - melomg_settings.db & .melomg_id_clock*' + #13#10 +
      '  - models\ & runtime\ (ONNX runtime & models)' + #13#10 + #13#10 +
      'Choose No to keep your settings and downloaded models for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(AppDataDir + '\melomg', True, True, True);
      DelTree(AppDataDir + '\models', True, True, True);
      DelTree(AppDataDir + '\runtime', True, True, True);
      DeleteFileIfExists(AppDataDir + '\melomg_settings.db');
      DeleteFileIfExists(AppDataDir + '\melomg_settings.db-wal');
      DeleteFileIfExists(AppDataDir + '\melomg_settings.db-shm');
      DeleteFileIfExists(AppDataDir + '\.melomg_id_clock');
      DeleteFileIfExists(AppDataDir + '\.melomg_id_clock.lock');
      RemoveDir(AppDataDir);
    end;
  end;
end;
