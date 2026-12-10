; Meloberry MELOMG Standalone Installer Script (Inno Setup 6)
;
; Usage (typically invoked via scripts\build-installers.ps1):
;   iscc /DAppVersion=0.1.0 modules\melomg\scripts\melomg.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#ifndef MelomgPublishDir
  #define MelomgPublishDir "..\app\melomg"
#endif

#ifndef OutputDir
  #define OutputDir "..\app\installers"
#endif

#if (Pos(":", MelomgPublishDir) > 0) || (Copy(MelomgPublishDir, 1, 2) == "\\")
  #define ResolvedMelomgPublishDir MelomgPublishDir
#else
  #define ResolvedMelomgPublishDir AddBackslash(SourcePath) + MelomgPublishDir
#endif
#if !FileExists(AddBackslash(ResolvedMelomgPublishDir) + "melomg.exe")
  #error "Missing melomg.exe in MelomgPublishDir (" + ResolvedMelomgPublishDir + "). Publish Melomg.Cli before compiling melomg.iss."
#endif

[Setup]
AppId={{D71F4A92-9E30-4B18-8E55-6A12C489E303}
AppName=Meloberry MELOMG
AppVersion={#AppVersion}
AppVerName=Meloberry MELOMG {#AppVersion}
AppPublisher=Quartz Technologies
AppPublisherURL=https://github.com/doc-shashank/meloberry-melomg
AppSupportURL=https://github.com/doc-shashank/meloberry-melomg/issues
AppUpdatesURL=https://github.com/doc-shashank/meloberry-melomg/releases
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany=Quartz Technologies
VersionInfoProductName=Meloberry MELOMG
VersionInfoProductVersion={#AppVersion}
VersionInfoDescription=Meloberry MELOMG Setup
VersionInfoCopyright=Copyright (C) 2025-2026 Quartz Technologies
DefaultDirName={code:GetDefaultMelomgDir}
DefaultGroupName=Meloberry MELOMG
DisableWelcomePage=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
Compression=lzma2/ultra64
InternalCompressLevel=ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
WizardImageFile=icons\wizard-banner-melomg.bmp
WizardSmallImageFile=icons\wizard-small-melomg.bmp
LicenseFile=..\LICENSE.txt
SetupIconFile=icons\melomg.ico
OutputDir={#OutputDir}
OutputBaseFilename=Meloberry-MELOMG-{#AppVersion}-Setup
ChangesEnvironment=yes
UninstallDisplayIcon={app}\melomg.exe
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "addtopath"; Description: "Add MELOMG (melomg) to PATH"; GroupDescription: "Environment (PATH):"

[InstallDelete]
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\docs"

[Files]
Source: "..\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MelomgPublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\*.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Registry]
Root: HKA; Subkey: "Software\Quartz Technologies\Melomg"; ValueType: string; ValueName: "InstallDir"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Quartz Technologies\Melomg"; ValueType: string; ValueName: "Version"; ValueData: "{#AppVersion}"

[Code]
#include "common\installer-common.inc.iss"

const
  MELOBERRY_DISCOVERY_KEY = 'Software\Quartz Technologies\Meloberry';
  MELOMG_UNINSTALL_KEY = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D71F4A92-9E30-4B18-8E55-6A12C489E303}_is1';

var
  InstallMode: TInstallMode;
  ExistingVersion: string;
  PrereqPage: TWizardPage;
  DotNetStatusLabel: TNewStaticText;
  ManualDownloadBtn: TNewButton;
  RecheckBtn: TNewButton;

function GetDefaultMelomgDir(Param: string): string;
var
  RootKey: Integer;
  MeloberryDir: string;
begin
  if IsAdminInstallMode then
    RootKey := HKLM
  else
    RootKey := HKCU;

  if RegQueryStringValue(RootKey, MELOBERRY_DISCOVERY_KEY, 'InstallDir', MeloberryDir) and
     (Trim(MeloberryDir) <> '') then
  begin
    Result := AddBackslash(Trim(MeloberryDir)) + 'MELOMG';
    Exit;
  end;

  Result := ExpandConstant('{autopf}\Meloberry\MELOMG');
end;

procedure LayoutPrereqPage;
var
  TopPos: Integer;
begin
  if ManualDownloadBtn = nil then
    Exit;

  TopPos := DotNetStatusLabel.Top + DotNetStatusLabel.Height + ScaleY(14);
  ManualDownloadBtn.Top := TopPos;
  RecheckBtn.Top := TopPos;
end;

procedure RefreshPrereqPage;
var
  HasDotNet: Boolean;
begin
  HasDotNet := HasDotNet10Runtime;
  if HasDotNet then
    DotNetStatusLabel.Caption := '[OK] .NET 10 Runtime (x64) is installed.'
  else
    DotNetStatusLabel.Caption := '[MISSING] .NET 10 Runtime (x64) was not detected. Required to run Meloberry MELOMG.';

  ManualDownloadBtn.Enabled := not HasDotNet;
  LayoutPrereqPage;
end;

procedure ManualDownloadClick(Sender: TObject);
var
  ErrCode: Integer;
begin
  if not HasDotNet10Runtime then
    ShellExec('open', DOTNET_DOWNLOAD_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
end;

procedure RecheckPrereqClick(Sender: TObject);
begin
  RefreshPrereqPage;
end;

function InitializeSetup: Boolean;
begin
  Result := DetectInstallMode(MELOMG_UNINSTALL_KEY, 'Meloberry MELOMG', '{#AppVersion}', InstallMode, ExistingVersion);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if WizardSilent and (not HasDotNet10Runtime) and (not HasCmdSwitch('/SKIPPREREQS')) then
  begin
    Result :=
      'Missing required prerequisite: .NET 10 Runtime (x64). ' +
      'Install it manually first, or re-run silent setup with /SKIPPREREQS.';
  end;
end;

procedure InitializeWizard;
var
  InfoLabel: TNewStaticText;
  TopPos: Integer;
begin
  case InstallMode of
    imFresh:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Welcome to Meloberry MELOMG {#AppVersion} Setup';
        WizardForm.WelcomeLabel2.Caption :=
          'This wizard installs Meloberry MELOMG v{#AppVersion}, the PDF figure extraction CLI (melomg.exe).' + #13#10 + #13#10 +
          'Meloberry Desktop Studio and mby CLI automatically discover this installation via the Windows registry.';
      end;
    imUpdate:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Update Meloberry MELOMG to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Setup will update Meloberry MELOMG from v' + ExistingVersion + ' to v{#AppVersion}.' + #13#10 + #13#10 +
          'Your settings, downloaded ONNX runtime, and models in %LOCALAPPDATA%\Meloberry\melomg will be preserved.';
      end;
    imRepair:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Repair Meloberry MELOMG {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Meloberry MELOMG v{#AppVersion} is already installed on this computer.' + #13#10 + #13#10 +
          'Click Next to repair or reinstall the application files, or use Windows Settings -> Apps to uninstall MELOMG.';
      end;
    imDowngrade:
      begin
        WizardForm.WelcomeLabel1.Caption := 'Downgrade Meloberry MELOMG to {#AppVersion}';
        WizardForm.WelcomeLabel2.Caption :=
          'Warning: A newer version (Meloberry MELOMG v' + ExistingVersion + ') is currently installed.' + #13#10 + #13#10 +
          'Continuing (/ALLOWDOWNGRADE) will replace it with v{#AppVersion}.';
      end;
  end;

  PrereqPage := CreateCustomPage(
    wpWelcome,
    'Runtime Prerequisites',
    'Checking required system runtimes before installing Meloberry MELOMG.');

  InfoLabel := TNewStaticText.Create(PrereqPage);
  InfoLabel.Parent := PrereqPage.Surface;
  InfoLabel.Left := 0;
  InfoLabel.Top := 0;
  InfoLabel.Width := PrereqPage.SurfaceWidth;
  InfoLabel.WordWrap := True;
  InfoLabel.Caption :=
    'Meloberry MELOMG requires the .NET 10 Runtime (x64). Click "Manual Download..." to open Microsoft''s download page, install the runtime, and click "Re-check", or click Next to continue anyway.';

  TopPos := InfoLabel.Top + InfoLabel.Height + ScaleY(16);

  DotNetStatusLabel := TNewStaticText.Create(PrereqPage);
  DotNetStatusLabel.Parent := PrereqPage.Surface;
  DotNetStatusLabel.Left := 0;
  DotNetStatusLabel.Top := TopPos;
  DotNetStatusLabel.Width := PrereqPage.SurfaceWidth;
  DotNetStatusLabel.WordWrap := True;

  ManualDownloadBtn := TNewButton.Create(PrereqPage);
  ManualDownloadBtn.Parent := PrereqPage.Surface;
  ManualDownloadBtn.Left := 0;
  ManualDownloadBtn.Top := DotNetStatusLabel.Top + ScaleY(24);
  ManualDownloadBtn.Width := ScaleX(170);
  ManualDownloadBtn.Height := ScaleY(26);
  ManualDownloadBtn.Caption := 'Manual Download...';
  ManualDownloadBtn.OnClick := @ManualDownloadClick;

  RecheckBtn := TNewButton.Create(PrereqPage);
  RecheckBtn.Parent := PrereqPage.Surface;
  RecheckBtn.Left := ManualDownloadBtn.Left + ManualDownloadBtn.Width + ScaleX(10);
  RecheckBtn.Top := ManualDownloadBtn.Top;
  RecheckBtn.Width := ScaleX(110);
  RecheckBtn.Height := ScaleY(26);
  RecheckBtn.Caption := 'Re-check';
  RecheckBtn.OnClick := @RecheckPrereqClick;

  RefreshPrereqPage;
  AddFinishedGitHubLinks;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (InstallMode <> imFresh) and ((PageID = wpLicense) or (PageID = wpSelectDir)) then
  begin
    Result := True;
    Exit;
  end;
  if (PrereqPage <> nil) and (PageID = PrereqPage.ID) then
    Result := HasDotNet10Runtime;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (PrereqPage <> nil) and (CurPageID = PrereqPage.ID) then
    RefreshPrereqPage;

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
    UpdatePathEntry(ExpandConstant('{app}'), WizardIsTaskSelected('addtopath'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppDataRoot, MelomgDir, PromptMsg: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    UpdatePathEntry(ExpandConstant('{app}'), False);

    if UninstallSilent then
      Exit;

    AppDataRoot := ExpandConstant('{localappdata}\Meloberry');
    MelomgDir := AppDataRoot + '\melomg';
    if not DirExists(MelomgDir) then
      Exit;

    PromptMsg :=
      'Do you also want to remove Meloberry MELOMG user data from:' + #13#10 +
      MelomgDir + #13#10 + #13#10 +
      'This deletes MELOMG settings, document cache, ONNX runtime, models, and ID clock. ' +
      'Any Meloberry Studio/CLI data in Meloberry\studio will be preserved.' + #13#10 + #13#10 +
      'Choose No to keep your settings and downloaded models for future installations.';

    if MsgBox(PromptMsg, mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(MelomgDir, True, True, True);
      RemoveDir(AppDataRoot);
    end;
  end;
end;
