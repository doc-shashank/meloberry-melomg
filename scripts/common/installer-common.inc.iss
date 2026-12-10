// Shared Pascal Script helpers for Meloberry and MELOMG Inno Setup 6 installers.
// Keep scripts/common/installer-common.inc.iss and
// modules/melomg/scripts/common/installer-common.inc.iss byte-identical
// (enforced by scripts/test-version.ps1).

const
  DOTNET_DOWNLOAD_URL = 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0';
  MELOBERRY_GITHUB_URL = 'https://github.com/doc-shashank/meloberry';
  MELOMG_GITHUB_URL = 'https://github.com/doc-shashank/meloberry-melomg';
  MAX_SAFE_PATH_LEN = 32000;

type
  TInstallMode = (imFresh, imUpdate, imRepair, imDowngrade);

function HasCmdSwitch(SwitchName: string): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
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

function DetectInstallMode(
  UninstallKey, AppLabel, TargetVersion: string;
  var OutMode: TInstallMode; var OutExistingVersion: string): Boolean;
var
  ExpectedRoot, OppositeRoot, Cmp: Integer;
  ScopeExisting, ScopeCurrent: string;
  FoundVer, FoundLoc, FoundUnins: string;
  ExistingPacked, TargetPacked: Int64;
begin
  Result := True;
  OutMode := imFresh;
  OutExistingVersion := '';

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

  if QueryUninstallRoot(OppositeRoot, UninstallKey, FoundVer, FoundLoc, FoundUnins) then
  begin
    SuppressibleMsgBox(
      AppLabel + ' (v' + FoundVer + ') is already installed for ' + ScopeExisting + '.' + #13#10 + #13#10 +
      'You are currently running Setup for ' + ScopeCurrent + '. Re-run this installer using the same scope, or uninstall the existing copy from Windows Settings -> Apps first.',
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;

  if QueryUninstallRoot(ExpectedRoot, UninstallKey, FoundVer, FoundLoc, FoundUnins) then
  begin
    OutExistingVersion := FoundVer;
    if (FoundVer <> '') and
       StrToVersion(FoundVer, ExistingPacked) and
       StrToVersion(TargetVersion, TargetPacked) then
    begin
      Cmp := ComparePackedVersion(ExistingPacked, TargetPacked);
      if Cmp < 0 then
        OutMode := imUpdate
      else if Cmp = 0 then
        OutMode := imRepair
      else if HasCmdSwitch('/ALLOWDOWNGRADE') then
        OutMode := imDowngrade
      else
      begin
        SuppressibleMsgBox(
          AppLabel + ' v' + FoundVer + ' is already installed, which is newer than v' + TargetVersion + '.' + #13#10 + #13#10 +
          'In-place downgrading is blocked to protect your local database and settings. Uninstall the newer version from Windows Settings -> Apps first, or re-run Setup with /ALLOWDOWNGRADE.',
          mbError, MB_OK, IDOK);
        Result := False;
        Exit;
      end;
    end
    else
      OutMode := imRepair;
  end;
end;

function IsStableDotNet10Version(VerName: string): Boolean;
var
  Trimmed: string;
begin
  Trimmed := Trim(VerName);
  Result :=
    (Length(Trimmed) >= 4) and
    (Pos('10.', Trimmed) = 1) and
    (Trimmed[4] >= '0') and (Trimmed[4] <= '9') and
    (Pos('-', Trimmed) = 0);
end;

function HasDotNet10InRegRoot(RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.NETCore.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if IsStableDotNet10Version(Names[I]) then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function HasDotNet10Runtime: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.NETCore.App\10.*'), FindRec) then
  begin
    try
      repeat
        if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           IsStableDotNet10Version(FindRec.Name) then
        begin
          Result := True;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;

  if Result then
    Exit;

  Result := HasDotNet10InRegRoot(HKLM32) or HasDotNet10InRegRoot(HKLM);
end;

function NormalizePathSegment(S: string): string;
begin
  Result := Trim(S);
  if (Length(Result) >= 2) and (Result[1] = '"') and (Result[Length(Result)] = '"') then
    Result := Trim(Copy(Result, 2, Length(Result) - 2));
  while (Length(Result) > 3) and (Result[Length(Result)] = '\') do
    Delete(Result, Length(Result), 1);
end;

function FormatPathSegmentForWrite(DirPath: string): string;
begin
  Result := NormalizePathSegment(DirPath);
  if Pos(';', Result) > 0 then
    Result := '"' + Result + '"';
end;

function UpdatePathEntry(TargetDir: string; Add: Boolean): Boolean;
var
  RootKey, I, Len, SegStart: Integer;
  SubKey, CurPath, NewPath, NormTarget, Segment, ToAppend: string;
  InQuotes, Found, Modified: Boolean;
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

  NewPath := '';
  Found := False;
  Modified := False;
  InQuotes := False;
  SegStart := 1;
  Len := Length(CurPath);

  for I := 1 to Len + 1 do
  begin
    if (I <= Len) and (CurPath[I] = '"') then
      InQuotes := not InQuotes;

    if (I = Len + 1) or ((CurPath[I] = ';') and (not InQuotes)) then
    begin
      Segment := Trim(Copy(CurPath, SegStart, I - SegStart));
      SegStart := I + 1;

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
  end;

  if Add and (not Found) then
  begin
    ToAppend := FormatPathSegmentForWrite(TargetDir);
    if NewPath <> '' then
      ToAppend := ';' + ToAppend;

    if Length(NewPath) + Length(ToAppend) > MAX_SAFE_PATH_LEN then
    begin
      Log('Skipped adding "' + TargetDir + '" to PATH: resulting length exceeds safe limit.');
      Exit;
    end;

    NewPath := NewPath + ToAppend;
    Modified := True;
  end;

  if Modified then
  begin
    if (RootKey = HKLM) or (Pos('%', CurPath) > 0) or (Pos('%', NewPath) > 0) then
      RegWriteExpandStringValue(RootKey, SubKey, 'Path', NewPath)
    else
      RegWriteStringValue(RootKey, SubKey, 'Path', NewPath);
  end;

  Result := Modified;
end;

function DeleteDirWithRetries(TargetDir: string; Attempts, DelayMs: Integer): Boolean;
var
  I: Integer;
begin
  if not DirExists(TargetDir) then
  begin
    Result := True;
    Exit;
  end;

  for I := 1 to Attempts do
  begin
    if DelTree(TargetDir, True, True, True) or (not DirExists(TargetDir)) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(DelayMs);
  end;

  Result := not DirExists(TargetDir);
end;

procedure GitHubLinkClick(Sender: TObject);
var
  ErrCode: Integer;
begin
  if Sender is TNewStaticText then
  begin
    case TNewStaticText(Sender).Tag of
      1: ShellExec('open', MELOBERRY_GITHUB_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
      2: ShellExec('open', MELOMG_GITHUB_URL, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    end;
  end;
end;

procedure AddFinishedGitHubLinks;
var
  HeadingLbl, MeloberryLink, MelomgLink: TNewStaticText;
  LeftPos, BaseTop: Integer;
begin
  LeftPos := WizardForm.FinishedLabel.Left;
  BaseTop := WizardForm.FinishedPage.Height - ScaleY(66);

  HeadingLbl := TNewStaticText.Create(WizardForm);
  HeadingLbl.Parent := WizardForm.FinishedPage;
  HeadingLbl.Left := LeftPos;
  HeadingLbl.Top := BaseTop;
  HeadingLbl.AutoSize := True;
  HeadingLbl.Caption := 'GitHub Repositories:';

  MeloberryLink := TNewStaticText.Create(WizardForm);
  MeloberryLink.Parent := WizardForm.FinishedPage;
  MeloberryLink.Left := LeftPos;
  MeloberryLink.Top := HeadingLbl.Top + ScaleY(18);
  MeloberryLink.AutoSize := True;
  MeloberryLink.Caption := 'Meloberry - github.com/doc-shashank/meloberry';
  MeloberryLink.Font.Color := clBlue;
  MeloberryLink.Font.Style := [fsUnderline];
  MeloberryLink.Cursor := crHand;
  MeloberryLink.Tag := 1;
  MeloberryLink.OnClick := @GitHubLinkClick;

  MelomgLink := TNewStaticText.Create(WizardForm);
  MelomgLink.Parent := WizardForm.FinishedPage;
  MelomgLink.Left := LeftPos;
  MelomgLink.Top := MeloberryLink.Top + ScaleY(18);
  MelomgLink.AutoSize := True;
  MelomgLink.Caption := 'MELOMG - github.com/doc-shashank/meloberry-melomg';
  MelomgLink.Font.Color := clBlue;
  MelomgLink.Font.Style := [fsUnderline];
  MelomgLink.Cursor := crHand;
  MelomgLink.Tag := 2;
  MelomgLink.OnClick := @GitHubLinkClick;
end;
