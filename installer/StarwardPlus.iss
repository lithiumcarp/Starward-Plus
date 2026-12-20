#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef PayloadDir
  #error PayloadDir is required
#endif
#ifndef OutputFolder
  #error OutputFolder is required
#endif
#ifndef FileVersion
  #define FileVersion "0.1.0.0"
#endif
#ifdef TestBuild
  #define ProductId "StarwardPlus.InstallerTest"
  #define StateKey "Software\StarwardPlus\InstallerTest"
  #define ProductTitle "Starward Plus 安装验证"
  #define PackageSuffix "-Test"
#else
  #define ProductId "StarwardPlus.Independent"
  #define StateKey "Software\StarwardPlus\Installation"
  #define ProductTitle "Starward Plus"
  #define PackageSuffix ""
#endif

[Setup]
AppId={#ProductId}
AppName={#ProductTitle}
AppVersion={#AppVersion}
VersionInfoVersion={#FileVersion}
DefaultDirName={code:DefaultInstallDir}
DefaultGroupName={#ProductTitle}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
DisableProgramGroupPage=yes
UsePreviousAppDir=no
WizardStyle=modern dynamic polar
WizardSizePercent=116,113
DisableWelcomePage=yes
SetupIconFile=..\src\logo.ico
UninstallDisplayIcon={app}\StarwardPlus.ico
OutputDir={#OutputFolder}
OutputBaseFilename=StarwardPlus-{#AppVersion}-Setup{#PackageSuffix}
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=no
RestartApplications=no
SetupMutex={#ProductId}.Setup
LicenseFile=..\LICENSE

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: desktopicon; Description: "创建桌面快捷方式"; Flags: unchecked

[Files]
Source: "..\.build\plus-entry\StarwardPlus.Launch.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\logo.ico"; DestDir: "{app}"; DestName: "StarwardPlus.ico"; Flags: ignoreversion
Source: "..\.build\plus-entry\manifests\*.sha256"; DestDir: "{app}\manifests"; Flags: ignoreversion
Source: "..\docs\INSTALLER.md"; DestDir: "{app}"; DestName: "安装与数据说明.md"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE-Starward.txt"; Flags: ignoreversion
Source: "..\docs\ThirdParty.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\GAME-FONTS.md"; DestDir: "{app}"; DestName: "游戏字体说明.md"; Flags: ignoreversion
Source: "Installed.marker"; DestDir: "{app}\app-{#AppVersion}"; DestName: "StarwardPlus.installed"; Flags: ignoreversion
Source: "{#PayloadDir}\*.dll"; DestDir: "{app}\app-{#AppVersion}"; Flags: ignoreversion setntfscompression
Source: "{#PayloadDir}\*"; DestDir: "{app}\app-{#AppVersion}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "\*.dll,*.pdb,StarwardPlus.Development\*,UserData\*,Cache\*,Logs\*,Backups\*,WebView2\*,StarwardPlus.storage"

[Icons]
Name: "{group}\Starward Plus"; Filename: "{app}\StarwardPlus.Launch.exe"; WorkingDir: "{app}"; IconFilename: "{app}\StarwardPlus.ico"; AppUserModelID: "LithiumCarp.StarwardPlus"
Name: "{code:DesktopDirectory}\Starward Plus"; Filename: "{app}\StarwardPlus.Launch.exe"; WorkingDir: "{app}"; IconFilename: "{app}\StarwardPlus.ico"; AppUserModelID: "LithiumCarp.StarwardPlus"; Tasks: desktopicon; Check: CanCreateDesktopShortcut

[Run]
Filename: "{app}\StarwardPlus.Launch.exe"; Description: "打开 Starward Plus"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\StarwardPlus.current"
Type: files; Name: "{app}\app-{#AppVersion}\Plus.ready"
Type: dirifempty; Name: "{app}\app-{#AppVersion}"

[Code]
const
  StateKey = '{#StateKey}';
  StorageHeader = 'StarwardPlus.Storage.v1';
  PreviewVersion = '{#AppVersion}';
type
  TPlusInstall = record
    ProgramDir, DataDir, DataIdentity, ExePath, Version: String;
    IsPortable, HasRecord: Boolean;
  end;
var
  DataPage: TInputDirWizardPage;
  DataRoot, DataId: String;
  ExistingRoot, ExistingId: String;
  Options: array of TPlusInstall;
  SelectionPage, ImportPage: TWizardPage;
  InstallChoice: TNewComboBox;
  DetectionMemo, OriginMemo: TNewMemo;
  ImportOptIn: TNewCheckBox;
  ActiveOption: Integer;
  OriginalPaths: TArrayOfString;
  OriginalProgramDir, ImportSource, ImportSummary: String;
  LockedFiles: array of THandle;
  Prepared: Boolean;
  BridgeError: String;
  LastBridgePercent: Integer;

procedure BridgeInitialize; forward;
procedure BridgeStatus(Stage, Message: String; Percent: Integer); forward;

function OpenReadLock(FileName: String; Access, Sharing, Security, Creation, Flags: LongWord; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function CloseFileLock(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function AtomicMove(OldName, NewName: String; Flags: LongWord): Boolean;
  external 'MoveFileExW@kernel32.dll stdcall';
function FinalPathName(Handle: THandle; Buffer: String; BufferSize, Flags: LongWord): LongWord;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall';

function Tr(Chinese, English: String): String;
begin
  if ActiveLanguage = 'chinesesimplified' then Result := Chinese else Result := English;
end;

function CanonicalDir(Folder: String): String;
var Handle: THandle; Buffer, Parent: String; Count: LongWord;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Folder));
  if not DirExists(Result) then begin
    Parent := ExtractFileDir(Result);
    if (Parent <> '') and (CompareText(Parent, Result) <> 0) then
      Result := AddBackslash(CanonicalDir(Parent)) + ExtractFileName(Result);
    Exit;
  end;
  Handle := OpenReadLock(Result, 0, 7, 0, 3, $02000000, 0);
  if Handle = THandle(-1) then Exit;
  try
    SetLength(Buffer, 32768);
    Count := FinalPathName(Handle, Buffer, Length(Buffer), 0);
    if (Count = 0) or (Count >= Length(Buffer)) then Exit;
    SetLength(Buffer, Count);
    if Copy(Buffer, 1, 8) = '\\?\UNC\' then Buffer := '\\' + Copy(Buffer, 9, Length(Buffer))
    else if Copy(Buffer, 1, 4) = '\\?\' then Delete(Buffer, 1, 4);
    Result := RemoveBackslashUnlessRoot(Buffer);
  finally
    CloseFileLock(Handle);
  end;
end;

function DefaultInstallDir(Param: String): String;
begin
  if not RegQueryStringValue(HKCU, StateKey, 'InstallDir', Result) then
#ifdef TestBuild
    Result := ExpandConstant('{param:TESTPROGRAMDIR|{tmp}\PlusTestProgram}');
#else
    Result := ExpandConstant('{localappdata}\Programs\Starward Plus');
#endif
end;

function Within(Child, Parent: String): Boolean;
begin
  Child := Lowercase(AddBackslash(CanonicalDir(Child)));
  Parent := Lowercase(AddBackslash(CanonicalDir(Parent)));
  Result := Pos(Parent, Child) = 1;
end;

function SameDir(Left, Right: String): Boolean;
begin
  Result := CompareText(CanonicalDir(Left), CanonicalDir(Right)) = 0;
end;

function IsFullPath(Value: String): Boolean;
begin
  Result := (((Length(Value) >= 3) and (Pos(Uppercase(Value[1]), 'ABCDEFGHIJKLMNOPQRSTUVWXYZ') > 0) and (Value[2] = ':') and (Value[3] = '\')) or
    ((Pos('\\', Value) = 1) and (Copy(Value, 1, 4) <> '\\?\') and (Copy(Value, 1, 4) <> '\\.\'))) and
    (Pos(#13, Value) = 0) and (Pos(#10, Value) = 0) and (Pos('"', Value) = 0);
end;

function ReadLinesValue(FileName: String): String;
var Lines: TArrayOfString;
begin
  Result := '';
  if LoadStringsFromFile(FileName, Lines) and (GetArrayLength(Lines) = 1) then
    Result := Trim(Lines[0]);
end;

function PackageDirectory: String;
begin
  Result := ExpandConstant('{param:PLUSPACKAGEDIR|{src}}');
  if not IsFullPath(Result) then RaiseException('Invalid outer installer directory.');
end;

function ValidDataId(Value: String): Boolean;
var I: Integer;
begin
  Result := Length(Value) = 64;
  if not Result then Exit;
  for I := 1 to Length(Value) do
    if Pos(Lowercase(Value[I]), '0123456789abcdef') = 0 then begin Result := False; Exit; end;
end;

function PlusExe(Folder: String): String;
begin
  Result := '';
  if FileExists(AddBackslash(Folder) + 'StarwardPlus.exe') and
     FileExists(AddBackslash(Folder) + 'StarwardPlus.dll') then
    Result := AddBackslash(Folder) + 'StarwardPlus.exe';
end;

function VersionOrder(Value: String): Int64;
var I, P, N: Integer; Token: String; Suffix: Int64;
begin
  Result := 0;
  Suffix := 65535;
  P := Pos('-preview.', Value);
  if P > 0 then begin
    Suffix := StrToIntDef(Copy(Value, P + 9, Length(Value)), 0);
    SetLength(Value, P - 1);
  end;
  if (Suffix < 0) or (Suffix > 65535) then Suffix := 0;
  for I := 1 to 3 do begin
    P := Pos('.', Value);
    if P > 0 then begin
      Token := Copy(Value, 1, P - 1);
      Delete(Value, 1, P);
    end else begin
      Token := Value;
      Value := '';
    end;
    N := StrToIntDef(Token, 0);
    if (N < 0) or (N > 32767) then N := 0;
    Result := Result * 65536 + N;
  end;
  Result := Result * 65536 + Suffix;
end;

function FindPlusExe(Folder: String; var Version: String): String;
var Find: TFindRec; Child, Candidate, CandidateVersion: String;
begin
  Result := PlusExe(Folder);
  Version := '';
  if (Result <> '') and (Pos('app-', ExtractFileName(Folder)) = 1) then
    Version := Copy(ExtractFileName(Folder), 5, Length(Folder));
  if FindFirst(AddBackslash(Folder) + 'app-*', Find) then begin
    try
      repeat
        if Find.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then begin
          Child := AddBackslash(Folder) + Find.Name;
          CandidateVersion := Copy(Find.Name, 5, Length(Find.Name));
          Candidate := PlusExe(Child);
          if (Candidate <> '') and ((Result = '') or
             (VersionOrder(CandidateVersion) > VersionOrder(Version))) then begin
            Result := Candidate;
            Version := CandidateVersion;
          end;
        end;
      until not FindNext(Find);
    finally FindClose(Find); end;
  end;
end;

function ReadLocator(Folder: String; var Root, Id: String): Boolean;
var Lines: TArrayOfString;
begin
  Result := LoadStringsFromFile(AddBackslash(Folder) + 'StarwardPlus.storage', Lines) and
    (GetArrayLength(Lines) = 3);
  if not Result then Exit;
  Result := (Lines[0] = StorageHeader) and IsFullPath(Lines[1]) and ValidDataId(Lines[2]);
  if not Result then Exit;
  Root := Lines[1];
  Id := Lines[2];
end;

function AddPlusOption(Folder: String; Registered: Boolean): Integer;
var Item: TPlusInstall; I: Integer; ExeDir, Locator: String;
begin
  Result := -1;
  if not IsFullPath(Folder) then Exit;
  Folder := CanonicalDir(Folder);
  if Pos('app-', ExtractFileName(Folder)) = 1 then Folder := ExtractFileDir(Folder);
  for I := 0 to GetArrayLength(Options) - 1 do
    if SameDir(Options[I].ProgramDir, Folder) then begin Result := I; Exit; end;

  Item.ProgramDir := Folder;
  Item.ExePath := FindPlusExe(Folder, Item.Version);
  Locator := AddBackslash(Folder) + 'StarwardPlus.storage';
  Item.HasRecord := FileExists(Locator);
  if Registered then begin
    RegQueryStringValue(HKCU, StateKey, 'DataRoot', Item.DataDir);
    RegQueryStringValue(HKCU, StateKey, 'DataId', Item.DataIdentity);
    Item.HasRecord := True;
  end else if Item.HasRecord then begin
    ReadLocator(Folder, Item.DataDir, Item.DataIdentity);
  end else if Item.ExePath <> '' then begin
    ExeDir := ExtractFileDir(Item.ExePath);
    if FileExists(AddBackslash(ExeDir) + 'StarwardPlus.installed') then begin
      Item.HasRecord := True;
    end else begin
      Item.IsPortable := True;
      Item.DataDir := AddBackslash(ExeDir) + 'StarwardPlus.Development';
      if not DirExists(Item.DataDir) then begin
        if DirExists(AddBackslash(Folder) + 'UserData') then Item.DataDir := Folder
        else Item.DataDir := '';
      end;
    end;
  end else Exit;
  Result := GetArrayLength(Options);
  SetArrayLength(Options, Result + 1);
  Options[Result] := Item;
end;

procedure AddOriginalPath(Folder: String);
var I: Integer;
begin
  if not IsFullPath(Folder) then Exit;
  Folder := CanonicalDir(Folder);
  for I := 0 to GetArrayLength(OriginalPaths) - 1 do
    if SameDir(OriginalPaths[I], Folder) then Exit;
  I := GetArrayLength(OriginalPaths);
  SetArrayLength(OriginalPaths, I + 1);
  OriginalPaths[I] := Folder;
end;

procedure AddOriginalData(Folder: String);
begin
  if not IsFullPath(Folder) then Exit;
  AddOriginalPath(Folder);
  if (ImportSource = '') and FileExists(AddBackslash(Folder) + 'StarwardDatabase.db') then
    ImportSource := CanonicalDir(Folder);
end;

function ReadFlatIni(Filename, Key: String): String;
var Lines: TArrayOfString; I, Equal: Integer;
begin
  Result := '';
  if not LoadStringsFromFile(Filename, Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do begin
    Equal := Pos('=', Lines[I]);
    if (Equal > 0) and (CompareText(Trim(Copy(Lines[I], 1, Equal - 1)), Key) = 0) then begin
      Result := Trim(Copy(Lines[I], Equal + 1, Length(Lines[I])));
      Exit;
    end;
  end;
end;

procedure DetectOriginalProgram(Folder: String);
var DeclaredRoot: String;
begin
  if not IsFullPath(Folder) or not FileExists(AddBackslash(Folder) + 'Starward.exe') then Exit;
  if OriginalProgramDir = '' then OriginalProgramDir := CanonicalDir(Folder);
  AddOriginalPath(Folder);
  DeclaredRoot := ReadFlatIni(AddBackslash(Folder) + 'config.ini', 'UserDataFolder');
  if (DeclaredRoot <> '') and not IsFullPath(DeclaredRoot) then
    DeclaredRoot := ExpandFileName(AddBackslash(Folder) + DeclaredRoot);
  AddOriginalData(DeclaredRoot);
  if FileExists(AddBackslash(Folder) + 'UserData\StarwardDatabase.db') then
    AddOriginalData(AddBackslash(Folder) + 'UserData');
  AddOriginalData(Folder);
end;

function DesktopDirectory(Param: String): String;
begin
#ifdef TestBuild
  Result := ExpandConstant('{param:TESTDESKTOPDIR|}');
  if not IsFullPath(Result) then Result := ExpandConstant('{tmp}');
#else
  Result := ExpandConstant('{userdesktop}');
#endif
end;

function LinkTarget(FileName: String): String;
var Shell, Link: Variant;
begin
  Result := '';
  if not FileExists(FileName) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(FileName);
    Result := Link.TargetPath;
  except
    Log('Could not read a desktop shortcut.');
  end;
end;

procedure DetectOriginal;
var Folder, Shortcut: String;
begin
#ifdef TestBuild
  AddOriginalData(ExpandConstant('{param:IMPORTSOURCE|}'));
  if ExpandConstant('{param:PLUSPACKAGEDIR|}') <> '' then DetectOriginalProgram(PackageDirectory);
#else
  if RegQueryStringValue(HKCU, 'Software\Starward', 'UserDataFolder', Folder) then AddOriginalData(Folder);
  if RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Starward', 'InstallLocation', Folder) then DetectOriginalProgram(Folder);
  if RegQueryStringValue(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\Starward', 'InstallLocation', Folder) then DetectOriginalProgram(Folder);
  DetectOriginalProgram(ExpandConstant('{autopf}\Starward'));
  DetectOriginalProgram(ExpandConstant('{commonpf}\Starward'));
  DetectOriginalProgram(ExpandConstant('{localappdata}\Programs\Starward'));
  DetectOriginalProgram(PackageDirectory);
  Shortcut := LinkTarget(ExpandConstant('{userdesktop}\Starward.lnk'));
  if CompareText(ExtractFileName(Shortcut), 'Starward.exe') = 0 then DetectOriginalProgram(ExtractFileDir(Shortcut));
  Shortcut := LinkTarget(ExpandConstant('{commondesktop}\Starward.lnk'));
  if CompareText(ExtractFileName(Shortcut), 'Starward.exe') = 0 then DetectOriginalProgram(ExtractFileDir(Shortcut));
  AddOriginalData(ExpandConstant('{userdocs}\Starward'));
  AddOriginalPath(ExpandConstant('{localappdata}\Starward'));
#endif
end;

function OverlapsOriginal(Folder: String): Boolean;
var I: Integer;
begin
  Result := True;
  for I := 0 to GetArrayLength(OriginalPaths) - 1 do
    if Within(Folder, OriginalPaths[I]) or Within(OriginalPaths[I], Folder) then Exit;
  Result := False;
end;

procedure ReleaseLocks;
var I: Integer;
begin
  for I := 0 to GetArrayLength(LockedFiles) - 1 do CloseFileLock(LockedFiles[I]);
  SetArrayLength(LockedFiles, 0);
end;

procedure AtomicWrite(FileName: String; Lines: TArrayOfString);
var Temporary: String;
begin
  Temporary := FileName + '.' + ExtractFileName(ExpandConstant('{tmp}')) + '.new';
  if FileExists(Temporary) then RaiseException('临时文件已经存在：' + Temporary);
  if not SaveStringsToUTF8File(Temporary, Lines, False) then
    RaiseException('无法写入位置记录：' + FileName);
  if not AtomicMove(Temporary, FileName, 9) then begin
    DeleteFile(Temporary);
    RaiseException('无法提交位置记录：' + FileName);
  end;
end;

function ActionText: String;
begin
  if ActiveOption < 0 then Result := Tr('安装 Starward Plus', 'Install Starward Plus')
  else if (Options[ActiveOption].ExePath = '') or (Options[ActiveOption].Version = PreviewVersion) then
    Result := Tr('修复 Starward Plus', 'Repair Starward Plus')
  else Result := Tr('升级 Starward Plus', 'Upgrade Starward Plus');
end;

function KnownDesktopShortcut: Boolean;
begin
  Result := FileExists(AddBackslash(DesktopDirectory('')) + 'Starward Plus.lnk');
#ifndef TestBuild
  Result := Result or FileExists(ExpandConstant('{commondesktop}\Starward Plus.lnk'));
#endif
end;

function CanCreateDesktopShortcut: Boolean;
begin
  Result := (ActiveOption < 0) and not KnownDesktopShortcut;
end;

function OriginalDetectionStatus: String;
begin
  if OriginalProgramDir <> '' then begin
    if ImportSource <> '' then
      Result := Tr('已找到原版 Starward 和数据；稍后可选择导入。', 'Original Starward and its data were found. You can choose to import later.')
    else
      Result := Tr('已找到原版 Starward；可手动选择其数据目录。', 'Original Starward was found. You can select its data folder manually.');
  end else if ImportSource <> '' then
    Result := Tr('已找到原版 Starward 数据；稍后可选择导入。', 'Original Starward data was found. You can choose to import later.')
  else
    Result := Tr('未找到原版 Starward 或其数据。', 'Original Starward and its data were not found.');
end;

procedure UpdateDetectionMemo;
var CurrentLabel, ProgramLabel, DataLabel: String;
begin
  CurrentLabel := Tr('未找到已有 Plus 安装', 'No existing Plus installation found');
  ProgramLabel := Tr('稍后选择', 'Choose next');
  DataLabel := Tr('稍后选择', 'Choose next');
  if ActiveOption >= 0 then begin
    CurrentLabel := Options[ActiveOption].Version;
    if CurrentLabel = '' then begin
      if Options[ActiveOption].IsPortable then CurrentLabel := Tr('便携版', 'Portable copy')
      else CurrentLabel := Tr('有安装记录，版本待确认', 'Installation found; version unavailable');
    end;
    ProgramLabel := WizardDirValue;
    if ExistingRoot <> '' then DataLabel := ExistingRoot
    else if Options[ActiveOption].HasRecord then
      DataLabel := Tr('位置记录缺失或损坏', 'Missing or invalid location record');
  end;
  DetectionMemo.Text := ActionText + #13#10 + OriginalDetectionStatus + #13#10#13#10 +
    Tr('已识别版本  ', 'Detected version  ') + CurrentLabel + #13#10 +
    Tr('目标版本  ', 'Target version  ') + PreviewVersion + #13#10#13#10 +
    Tr('程序目录  ', 'Program folder  ') + ProgramLabel + #13#10 +
    Tr('资源目录  ', 'Resource folder  ') + DataLabel;
end;

procedure UseOption(Index: Integer);
var Item: TPlusInstall; ProgramDir: String;
begin
  ActiveOption := Index;
  ExistingRoot := '';
  ExistingId := '';
  if Index >= 0 then begin
    Item := Options[Index];
    ExistingRoot := Item.DataDir;
    ExistingId := Item.DataIdentity;
    ProgramDir := Item.ProgramDir;
    if Item.IsPortable and (ExistingRoot <> '') and
       (Within(ExistingRoot, ProgramDir) or Within(ProgramDir, ExistingRoot)) then
      ProgramDir := ExpandConstant('{localappdata}\Programs\Starward Plus');
    WizardForm.DirEdit.Text := ProgramDir;
  end;
  if ExistingRoot = '' then
#ifdef TestBuild
    DataPage.Values[0] := ExpandConstant('{param:DATADIR|{tmp}\PlusTestData}')
#else
    DataPage.Values[0] := ExpandConstant('{param:DATADIR|{localappdata}\StarwardPlus\Data}')
#endif
  else DataPage.Values[0] := ExistingRoot;
  DataPage.Edits[0].ReadOnly := ExistingRoot <> '';
  DataPage.Buttons[0].Enabled := ExistingRoot = '';
  UpdateDetectionMemo;
end;

procedure ChooseOption(Sender: TObject);
begin
  UseOption(InstallChoice.ItemIndex);
end;

procedure AppendInstallOption(Index: Integer);
begin
  if (Index = 0) and (InstallChoice.Items.Count = 1) and (ActiveOption < 0) then
    InstallChoice.Items.Clear;
  if InstallChoice.Items.Count <= Index then InstallChoice.Items.Add(Options[Index].ProgramDir);
end;

procedure BrowsePlus(Sender: TObject);
var Folder: String; Index: Integer;
begin
  Folder := WizardDirValue;
  if not BrowseForFolder(Tr('选择已有 Plus 的程序目录', 'Select a Plus program folder'), Folder, False) then Exit;
  Index := AddPlusOption(Folder, False);
  if Index < 0 then begin
    MsgBox(Tr('这个目录没有可识别的 Starward Plus 程序或位置记录。',
      'No Starward Plus executable or location record was found there.'), mbError, MB_OK);
    Exit;
  end;
  AppendInstallOption(Index);
  InstallChoice.ItemIndex := Index;
  UseOption(Index);
end;

procedure UpdateImportMemo;
begin
  ImportOptIn.Enabled := ImportSource <> '';
  if not ImportOptIn.Enabled then ImportOptIn.Checked := False;
  if ImportSource = '' then begin
    OriginMemo.Text := OriginalDetectionStatus + #13#10 +
      Tr('请选择包含 StarwardDatabase.db 的目录。', 'Choose the folder containing StarwardDatabase.db.');
    if OriginalProgramDir <> '' then
      OriginMemo.Text := OriginMemo.Text + #13#10#13#10 +
        Tr('原版程序目录', 'Original program folder') + #13#10 + OriginalProgramDir;
  end else
    OriginMemo.Text := Tr('数据来源', 'Import source') + #13#10 + ImportSource;
end;

procedure BrowseOriginal(Sender: TObject);
var Folder: String;
begin
  Folder := ImportSource;
  if Folder = '' then Folder := ExpandConstant('{userdocs}');
  if not BrowseForFolder(Tr('选择原版的数据目录', 'Select the original data folder'), Folder, False) then Exit;
  if not FileExists(AddBackslash(Folder) + 'StarwardDatabase.db') then begin
    MsgBox(Tr('所选目录没有 StarwardDatabase.db。', 'StarwardDatabase.db was not found there.'), mbError, MB_OK);
    Exit;
  end;
  if FileExists(AddBackslash(ExtractFileDir(Folder)) + '.starward-plus-data') or
     FileExists(AddBackslash(Folder) + '.starward-plus-data') then begin
    MsgBox(Tr('所选目录属于 Starward Plus。请选择原版的数据目录。', 'This folder belongs to Starward Plus. Select an original Starward data folder.'), mbError, MB_OK);
    Exit;
  end;
  AddOriginalPath(Folder);
  ImportSource := CanonicalDir(Folder);
  ImportOptIn.Checked := False;
  UpdateImportMemo;
  UpdateDetectionMemo;
end;

function NewText(Page: TWizardPage; Caption: String; Top, Height: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(Page);
  Result.Parent := Page.Surface;
  Result.Top := ScaleY(Top);
  Result.Width := Page.SurfaceWidth;
  Result.Height := ScaleY(Height);
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.Caption := Caption;
end;

function NewMemo(Page: TWizardPage; Top, Height: Integer): TNewMemo;
begin
  Result := TNewMemo.Create(Page);
  Result.Parent := Page.Surface;
  Result.Top := ScaleY(Top);
  Result.Width := Page.SurfaceWidth;
  Result.Height := ScaleY(Height) + Page.SurfaceExtraHeight;
  Result.ScrollBars := ssVertical;
  Result.ReadOnly := True;
  Result.WordWrap := True;
end;

function NewBrowse(Page: TWizardPage; Caption: String; Top: Integer): TNewButton;
begin
  Result := TNewButton.Create(Page);
  Result.Parent := Page.Surface;
  Result.Caption := Caption;
  Result.Top := ScaleY(Top);
  Result.Width := ScaleX(158);
  Result.Height := ScaleY(24);
end;

function DiscoverPlusOptions(Folder: String): Integer;
var Target: String; I, Index: Integer;
begin
  SetArrayLength(Options, 0);
  SetArrayLength(OriginalPaths, 0);
  OriginalProgramDir := '';
  ImportSource := '';
  Index := -1;
  if RegQueryStringValue(HKCU, StateKey, 'InstallDir', Target) then
    Index := AddPlusOption(Target, True);
  I := AddPlusOption(Folder, False);
  if Index < 0 then Index := I;
#ifndef TestBuild
  I := AddPlusOption(ExpandConstant('{localappdata}\Programs\Starward Plus'), False);
  if Index < 0 then Index := I;
  I := AddPlusOption(PackageDirectory, False);
  if Index < 0 then Index := I;
#endif
#ifdef TestBuild
  if ExpandConstant('{param:PLUSPACKAGEDIR|}') <> '' then begin
    I := AddPlusOption(PackageDirectory, False);
    if Index < 0 then Index := I;
  end;
#endif
  Target := LinkTarget(AddBackslash(DesktopDirectory('')) + 'Starward Plus.lnk');
  if CompareText(ExtractFileName(Target), 'StarwardPlus.exe') = 0 then begin
    I := AddPlusOption(ExtractFileDir(Target), False);
    if Index < 0 then Index := I;
  end;
  DetectOriginal;
  Target := ExpandConstant('{param:IMPORTSOURCE|}');
  if Target <> '' then begin
    AddOriginalData(Target);
    if FileExists(AddBackslash(Target) + 'StarwardDatabase.db') then ImportSource := CanonicalDir(Target);
  end;
  Target := ExpandConstant('{param:PLUSCOPY|}');
  if Target <> '' then begin
    Index := AddPlusOption(Target, False);
    if Index < 0 then BridgeError := Tr('选择的 Plus 副本已不可用，请重新检测。', 'The selected Plus copy is unavailable. Scan again.');
  end;
  Result := Index;
end;

procedure InitializeWizard;
var I, Index: Integer; Browse: TNewButton; Title: TNewStaticText;
begin
  ActiveOption := -1;
  Index := DiscoverPlusOptions(WizardDirValue);

  SelectionPage := CreateCustomPage(wpLicense, Tr('选择安装方式', 'Choose an installation'),
    Tr('确认检测到的 Plus 版本与目录。', 'Review the detected Plus version and folders.'));
  Title := NewText(SelectionPage, 'Starward Plus', 0, 31);
  Title.Font.Size := 19;
  Title.Font.Style := [fsBold];
  InstallChoice := TNewComboBox.Create(SelectionPage);
  InstallChoice.Parent := SelectionPage.Surface;
  InstallChoice.Style := csDropDownList;
  InstallChoice.Top := ScaleY(37);
  InstallChoice.Width := SelectionPage.SurfaceWidth;
  for I := 0 to GetArrayLength(Options) - 1 do AppendInstallOption(I);
  if GetArrayLength(Options) = 0 then InstallChoice.Items.Add(Tr('首次安装', 'New installation'));
  InstallChoice.ItemIndex := Index;
  if Index < 0 then InstallChoice.ItemIndex := 0;
  Browse := NewBrowse(SelectionPage, Tr('查找其他 Plus 副本…', 'Browse for another copy…'), 67);
  Browse.OnClick := @BrowsePlus;
  DetectionMemo := NewMemo(SelectionPage, 100, 113);

  DataPage := CreateInputDirPage(wpSelectDir, Tr('数据资源目录', 'Resource folder'),
    Tr('设置、记录、壁纸和备份的存储位置', 'Choose where Plus keeps settings, records, wallpaper and backups.'),
    Tr('后续更新沿用此位置。卸载 Plus 会保留这里的数据。', 'Updates use the same location. Uninstalling Plus keeps these files.'),
    False, 'StarwardPlus.Data');
  DataPage.Add(Tr('数据资源目录', 'Resource folder'));

  ImportPage := CreateCustomPage(DataPage.ID, Tr('导入原版 Starward 数据', 'Import original Starward data'),
    Tr('可选。直接继续将跳过导入。', 'Optional. Continue to skip importing.'));
  ImportOptIn := TNewCheckBox.Create(ImportPage);
  ImportOptIn.Parent := ImportPage.Surface;
  ImportOptIn.Width := ImportPage.SurfaceWidth;
  ImportOptIn.Height := ScaleY(24);
  ImportOptIn.Caption := Tr('导入兼容数据', 'Import compatible data');
  Title := NewText(ImportPage, Tr('可导入已验证的时长、抽卡记录、设置及资源。登录凭据和缓存由 Plus 单独管理。已有 Plus 记录优先。',
    'Import validated history, preferences and resources. Plus handles sign-in and caches separately. Existing Plus records take priority.'), 27, 58);
  Browse := NewBrowse(ImportPage, Tr('选择原版数据目录…', 'Browse for original data…'), 88);
  Browse.OnClick := @BrowseOriginal;
  OriginMemo := NewMemo(ImportPage, 121, 90);
  UpdateImportMemo;
  ImportOptIn.Checked := (ImportSource <> '') and (ExpandConstant('{param:IMPORTSTARWARD|0}') = '1');
  UseOption(Index);
  InstallChoice.OnChange := @ChooseOption;
  BridgeInitialize;
end;

function ValidateLocation: String;
var Marker, Raw, SavedFile, SavedRoot, SavedId, ProgramDir: String; HasRecord, IsPortable: Boolean;
begin
  Result := '';
  if BridgeError <> '' then begin Result := BridgeError; Exit; end;
  ProgramDir := WizardDirValue;
  Raw := ExpandConstant('{param:DIR|}');
  if ((Raw <> '') and not IsFullPath(Raw)) or not IsFullPath(ProgramDir) or
     (ExtractFileName(RemoveBackslashUnlessRoot(ProgramDir)) = '') or FileExists(ProgramDir) then begin
    Result := Tr('请选择有效的程序目录，例如 D:\123\Starward Plus。', 'Choose a valid application folder.'); Exit;
  end;
  SavedFile := AddBackslash(ProgramDir) + 'StarwardPlus.storage';
  HasRecord := False;
  IsPortable := False;
  if ActiveOption >= 0 then begin
    HasRecord := Options[ActiveOption].HasRecord;
    IsPortable := Options[ActiveOption].IsPortable;
  end;
  if HasRecord and ((ExistingRoot = '') or not ValidDataId(ExistingId)) then begin
    Result := '原安装的位置记录不完整，请修复后重试。'; Exit;
  end;
  if FileExists(SavedFile) then begin
    if not ReadLocator(ProgramDir, SavedRoot, SavedId) then begin
      Result := '安装位置记录损坏，请修复原记录后重试。'; Exit;
    end;
    if ExistingRoot = '' then begin
      ExistingRoot := SavedRoot;
      ExistingId := SavedId;
      DataPage.Values[0] := ExistingRoot;
      HasRecord := True;
    end else if not SameDir(ExistingRoot, SavedRoot) or (ExistingId <> SavedId) then begin
      Result := '安装位置记录与已选择的 Plus 数据不一致，请选择匹配的程序目录。'; Exit;
    end;
  end;
  Raw := DataPage.Values[0];
  DataId := ExistingId;
  if not IsFullPath(Raw) then begin
    Result := '请选择完整的数据目录路径。'; Exit;
  end;
  DataRoot := RemoveBackslashUnlessRoot(ExpandFileName(Raw));
  if (ExtractFileName(DataRoot) = '') or FileExists(DataRoot) then begin
    Result := Tr('请选择有效的数据目录。', 'Choose a valid data folder.'); Exit;
  end;
  if OverlapsOriginal(ProgramDir) or OverlapsOriginal(DataRoot) or
     FileExists(AddBackslash(ProgramDir) + 'Starward.exe') or
     FileExists(AddBackslash(DataRoot) + 'Starward.exe') or
     FileExists(AddBackslash(DataRoot) + 'StarwardDatabase.db') then begin
    Result := Tr('Plus 程序及资源目录须与原版 Starward 分开。',
      'Choose program and resource folders separate from original Starward.'); Exit;
  end;
  if Within(DataRoot, ProgramDir) or Within(ProgramDir, DataRoot) then begin
    Result := '程序目录和数据资源目录需要互相独立。'; Exit;
  end;
  if ExistingRoot <> '' then begin
    if not DirExists(ExistingRoot) then begin
      Result := '原数据目录不可用，请连接对应磁盘后重试：' + ExistingRoot; Exit;
    end;
    if not SameDir(DataRoot, ExistingRoot) then begin
      Result := '更新需要继续使用原数据目录。'; Exit;
    end;
    DataId := ExistingId;
  end;
  Marker := AddBackslash(DataRoot) + '.starward-plus-data';
  if FileExists(Marker) then begin
    if (DataId <> '') and (DataId <> ReadLinesValue(Marker)) then begin
      Result := '原数据目录标识不匹配，请恢复原目录后重试。'; Exit;
    end;
    DataId := ReadLinesValue(Marker);
    if not ValidDataId(DataId) then Result := '数据目录标识损坏。';
  end else if HasRecord then
    Result := '原数据目录标识缺失，请恢复原目录后重试。'
  else if not IsPortable and FileExists(AddBackslash(DataRoot) + 'UserData\StarwardDatabase.db') and
      (CompareText(ExtractFileName(DataRoot), 'StarwardPlus.Development') <> 0) then
    Result := '此目录包含未标记的启动器数据库。请选择新的数据目录，或已有 Plus 开发版的 StarwardPlus.Development 目录。';
end;

#include "EngineBridge.iss"

function NextButtonClick(CurPageID: Integer): Boolean;
var Error, Folder: String; I: Integer;
begin
  Result := True;
  if WizardSilent then Exit;
  if (CurPageID = wpSelectDir) and (ActiveOption < 0) then begin
    Folder := WizardDirValue;
    I := AddPlusOption(Folder, False);
    if I >= 0 then begin
      AppendInstallOption(I);
      InstallChoice.ItemIndex := I;
      UseOption(I);
    end;
  end;
  if (CurPageID = DataPage.ID) or (CurPageID = wpReady) then begin
    Error := ValidateLocation;
    Result := Error = '';
    if not Result then MsgBox(Error, mbError, MB_OK);
  end;
end;

function ShouldSkipPage(PageId: Integer): Boolean;
begin
  Result := False;
  if ActiveOption >= 0 then begin
    if PageId = wpSelectTasks then Result := True;
    if PageId = wpSelectDir then Result := not Options[ActiveOption].IsPortable;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var ImportChoice: String;
begin
  ImportChoice := Tr('跳过导入', 'Skip import');
  if ImportOptIn.Checked and (ImportSource <> '') then ImportChoice := ImportSource;
  Result := ActionText + NewLine + PreviewVersion + NewLine + NewLine +
    Tr('程序目录', 'Program folder') + NewLine + Space + WizardDirValue + NewLine +
    Tr('资源目录', 'Resource folder') + NewLine + Space + DataPage.Values[0] + NewLine +
    Tr('原版数据', 'Original Starward data') + NewLine + Space + ImportChoice;
  if ActiveOption >= 0 then Result := Result + NewLine + NewLine +
    Tr('沿用已有数据和桌面快捷方式。', 'Keep existing data and desktop shortcuts.');
  if MemoTasksInfo <> '' then Result := Result + NewLine + NewLine + MemoTasksInfo;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpReady then begin
    WizardForm.NextButton.Caption := Tr('安装', 'Install');
    if ActiveOption >= 0 then begin
      if (Options[ActiveOption].ExePath = '') or (Options[ActiveOption].Version = PreviewVersion) then
        WizardForm.NextButton.Caption := Tr('修复', 'Repair')
      else WizardForm.NextButton.Caption := Tr('升级', 'Upgrade');
    end;
  end;
  if CurPageID = wpFinished then begin
    WizardForm.FinishedHeadingLabel.Caption := Tr('Starward Plus 已就绪', 'Starward Plus is ready');
    WizardForm.FinishedLabel.Caption := Tr('新版程序已安装。设置与记录将保存在既定的资源目录。',
      'Your new version is installed. Settings and records use the selected resource folder.');
    if ImportSummary <> '' then
      WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 + ImportSummary;
  end;
end;

procedure LockDatabaseFiles(Folder: String);
var Find: TFindRec; Handle: THandle; Count: Integer;
begin
  if FindFirst(AddBackslash(Folder) + '*.db*', Find) then begin
    try
      repeat
        if Find.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then begin
          Handle := OpenReadLock(AddBackslash(Folder) + Find.Name, $80000000, 1, 0, 3, 0, 0);
          if Handle = THandle(-1) then
            RaiseException('数据库正在使用或无法读取，请退出使用此数据的 Plus 后重试。');
          Count := GetArrayLength(LockedFiles);
          SetArrayLength(LockedFiles, Count + 1);
          LockedFiles[Count] := Handle;
        end;
      until not FindNext(Find);
    finally FindClose(Find); end;
  end;
end;

var PendingBackup: String;

procedure BackupCriticalData;
var Backup, Folder: String; Find: TFindRec;
begin
  BridgeStatus('backup', Tr('正在检查并备份已有数据', 'Checking and backing up existing data'), -1);
  Folder := AddBackslash(DataRoot) + 'UserData';
  LockDatabaseFiles(Folder);
  if (GetArrayLength(LockedFiles) = 0) and not FileExists(AddBackslash(DataRoot) + 'config.ini') then Exit;
  Backup := AddBackslash(DataRoot) + 'Backups\BeforeInstall-' + GetDateTimeString('yyyymmdd-hhnnss-zzz', '-', ':');
  if DirExists(Backup) or not ForceDirectories(Backup) then RaiseException('无法创建升级前备份目录。');
  PendingBackup := ExtractFileName(Backup);
  if not SaveStringToFile(AddBackslash(Backup) + '.plus-pending', '{#AppVersion}', False) then RaiseException('无法标记备份。');
  if FindFirst(AddBackslash(Folder) + '*.db*', Find) then begin
    try
      repeat
        if Find.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then
          if not FileCopy(AddBackslash(Folder) + Find.Name, AddBackslash(Backup) + Find.Name, False) or
             (GetSHA256OfFile(AddBackslash(Folder) + Find.Name) <> GetSHA256OfFile(AddBackslash(Backup) + Find.Name)) then
            RaiseException('升级前数据库备份失败，安装已停止。');
      until not FindNext(Find);
    finally FindClose(Find); end;
  end;
  if FileExists(AddBackslash(DataRoot) + 'config.ini') then
    if not FileCopy(AddBackslash(DataRoot) + 'config.ini', AddBackslash(Backup) + 'config.ini', False) then
      RaiseException('升级前配置备份失败。');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Probe: String; Handle: THandle;
begin
  BridgeStatus('checking', Tr('正在校验目录与数据标识', 'Validating folders and data identity'), -1);
  Result := ValidateLocation;
  if Result <> '' then begin BridgeStatus('error', Result, -1); Exit; end;
  if Prepared then Exit;
  try
    Log('Storage prepare: create directory');
    if not ForceDirectories(DataRoot) then RaiseException('无法创建数据资源目录。');
    Probe := AddBackslash(DataRoot) + '.plus-install-' + ExtractFileName(ExpandConstant('{tmp}'));
    Log('Storage prepare: write probe');
    { CREATE_NEW and FILE_FLAG_DELETE_ON_CLOSE only remove the file we created. }
    Handle := OpenReadLock(Probe, $40000000, 0, 0, 1, $04000000, 0);
    if Handle = THandle(-1) then RaiseException('无法在数据资源目录创建临时文件。');
    CloseFileLock(Handle);
    Log('Storage prepare: backup');
    BackupCriticalData;
    Log('Storage prepare: identity');
    if DataId = '' then DataId := GetSHA256OfString(UTF8Encode(DataRoot + ExpandConstant('{tmp}') + GetDateTimeString('yyyymmddhhnnsszzz', '-', ':')));
    Prepared := True;
  except
    ReleaseLocks;
    Result := GetExceptionMessage;
    BridgeStatus('error', Result, -1);
  end;
end;

function IsOwnedShortcutTarget(Target: String): Boolean;
var Folder: String;
begin
  Result := False;
  if (ActiveOption < 0) or not IsFullPath(Target) or (CompareText(ExtractFileName(Target), 'StarwardPlus.exe') <> 0) then Exit;
  Folder := ExtractFileDir(Target);
  if (Options[ActiveOption].ExePath <> '') and
     SameDir(Folder, ExtractFileDir(Options[ActiveOption].ExePath)) then begin
    Result := True;
    Exit;
  end;
  Result := (Pos('app-', ExtractFileName(Folder)) = 1) and
    SameDir(ExtractFileDir(Folder), Options[ActiveOption].ProgramDir) and
    FileExists(AddBackslash(Folder) + 'StarwardPlus.installed');
end;

procedure RetargetDesktop(Folder: String);
var Find: TFindRec; Shell, Link: Variant; LinkFile, NewTarget, OldTarget: String;
begin
  NewTarget := ExpandConstant('{app}\StarwardPlus.Launch.exe');
  if not FindFirst(AddBackslash(Folder) + '*.lnk', Find) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    repeat
      if Find.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then begin
        LinkFile := AddBackslash(Folder) + Find.Name;
        try
          Link := Shell.CreateShortcut(LinkFile);
          OldTarget := Link.TargetPath;
          if IsOwnedShortcutTarget(OldTarget) and (CompareText(OldTarget, NewTarget) <> 0) then begin
            Link.TargetPath := NewTarget;
            if CompareText(Link.WorkingDirectory, ExtractFileDir(OldTarget)) = 0 then
              Link.WorkingDirectory := ExtractFileDir(NewTarget);
            if (CompareText(Link.IconLocation, OldTarget + ',0') = 0) or (Link.IconLocation = ',0') then
              Link.IconLocation := ExpandConstant('{app}\StarwardPlus.ico,0');
            Link.Save;
            Log('Updated existing Plus desktop shortcut.');
          end;
        except
          Log('Could not update a desktop shortcut.');
        end;
      end;
    until not FindNext(Find);
  finally FindClose(Find); end;
end;

procedure ImportOriginalData;
var ResultFile, ReportFolder, Params, ShortResult: String; ExitCode: Integer; Lines: TArrayOfString;
begin
  if not ImportOptIn.Checked or (ImportSource = '') then Exit;
  ImportSummary := Tr('原版导入未完成。你仍可打开 Plus，原版数据保持原样。',
    'The import did not complete. You can still open Plus. The original data remains in place.');
  try
    BridgeStatus('importing', Tr('正在检查并导入兼容数据', 'Checking and importing compatible data'), -1);
    WizardForm.StatusLabel.Caption := Tr('正在检查并导入兼容数据…', 'Checking and importing compatible data…');
    WizardForm.FilenameLabel.Caption := '';
    ResultFile := ExpandConstant('{tmp}\StarwardImport.txt');
    Params := '--plus-import-starward "' + ImportSource + '" "' + ResultFile + '"';
    if Exec(ExpandConstant('{app}\app-{#AppVersion}\StarwardPlus.exe'), Params,
      ExpandConstant('{app}\app-{#AppVersion}'), SW_HIDE, ewWaitUntilTerminated, ExitCode) then begin
      Log('Original Starward import exit: ' + IntToStr(ExitCode));
      if ExitCode = 0 then
        ImportSummary := Tr('兼容数据已导入。已有 Plus 数据优先保留。',
          'Compatible data was imported. Existing Plus data was preserved.');
      if LoadStringsFromFile(ResultFile, Lines) and (GetArrayLength(Lines) > 0) then begin
        ShortResult := Trim(Lines[0]);
        if (ShortResult <> '') and (Length(ShortResult) <= 200) then ImportSummary := ShortResult;
        ReportFolder := AddBackslash(DataRoot) + 'Logs';
        if ForceDirectories(ReportFolder) then
          FileCopy(ResultFile, AddBackslash(ReportFolder) + 'StarwardImport.txt', False);
      end;
    end;
  except
    Log('Optional original Starward import failed.');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var Lines, Prior: TArrayOfString; OldRoot, OldId, MarkerPath, Entry, Previous, Pointer: String; Code: Integer;
begin
  if CurStep = ssInstall then BridgeStatus('installing', Tr('正在安装程序文件', 'Installing application files'), 0);
  if CurStep = ssPostInstall then begin
    Entry := ExpandConstant('{app}\StarwardPlus.Launch.exe');
    if not Exec(Entry, '--verify-files {#AppVersion}', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      RaiseException('程序完整性检查失败，请重新安装。');
    BridgeStatus('saving' , Tr('正在保存数据位置与快捷方式', 'Saving data location and shortcuts'), -1);
    MarkerPath := AddBackslash(DataRoot) + '.starward-plus-data';
    if ReadLinesValue(MarkerPath) <> DataId then begin
      SetArrayLength(Lines, 1);
      Lines[0] := DataId;
      AtomicWrite(MarkerPath, Lines);
    end;
    if not ReadLocator(ExpandConstant('{app}'), OldRoot, OldId) or
      (CompareText(OldRoot, DataRoot) <> 0) or (OldId <> DataId) then begin
      SetArrayLength(Lines, 3);
      Lines[0] := StorageHeader; Lines[1] := DataRoot; Lines[2] := DataId;
      AtomicWrite(ExpandConstant('{app}\StarwardPlus.storage'), Lines);
    end;
    if not RegWriteStringValue(HKCU, StateKey, 'DataRoot', DataRoot) or
       not RegWriteStringValue(HKCU, StateKey, 'DataId', DataId) or
       not RegWriteStringValue(HKCU, StateKey, 'InstallDir', ExpandConstant('{app}')) then
      RaiseException('保存安装位置失败，请重试安装。');
    Pointer := ExpandConstant('{app}\StarwardPlus.current');
    Previous := '';
    if ActiveOption >= 0 then Previous := Options[ActiveOption].Version;
    if LoadStringsFromFile(Pointer, Prior) and (GetArrayLength(Prior) > 0) then begin
      Previous := Prior[0];
      if (Previous = PreviewVersion) and (GetArrayLength(Prior) > 1) then Previous := Prior[1];
    end;
    if Previous = PreviewVersion then Previous := '';
    SetArrayLength(Lines, 3);
    Lines[0] := PreviewVersion; Lines[1] := Previous; Lines[2] := PendingBackup;
    AtomicWrite(Pointer, Lines);
    ReleaseLocks;
    if ActiveOption >= 0 then begin
      try
        RetargetDesktop(DesktopDirectory(''));
#ifndef TestBuild
        RetargetDesktop(ExpandConstant('{commondesktop}'));
#endif
      except
        Log('Desktop shortcut update was unavailable.');
      end;
    end;
#ifndef TestBuild
    if not Exec(Entry, '--migrate', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      Log('Some Plus links could not be migrated.');
#endif
    ImportOriginalData;
  end;
  if CurStep = ssDone then BridgeStatus('complete', Tr('Starward Plus 已就绪', 'Starward Plus is ready'), 100);
end;

procedure DeinitializeSetup;
begin
  ReleaseLocks;
end;
