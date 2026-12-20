{ The frontend requests discovery/validation only. Deployment remains in StarwardPlus.iss. }
function JsonString(Value: String): String;
begin
  StringChangeEx(Value, '\', '\\', True);
  StringChangeEx(Value, '"', '\"', True);
  StringChangeEx(Value, #13, '\r', True);
  StringChangeEx(Value, #10, '\n', True);
  StringChangeEx(Value, #9, '\t', True);
  Result := '"' + Value + '"';
end;

function JsonBool(Value: Boolean): String;
begin
  if Value then Result := 'true' else Result := 'false';
end;

procedure BridgeWrite(Path, Json: String);
var Lines: TArrayOfString;
begin
  if Path = '' then Exit;
  if not IsFullPath(Path) then RaiseException('Invalid frontend exchange path.');
  SetArrayLength(Lines, 1);
  Lines[0] := Json;
  AtomicWrite(Path, Lines);
end;

procedure BridgeStatus(Stage, Message: String; Percent: Integer);
begin
  BridgeWrite(ExpandConstant('{param:PLUSSTATUS|}'),
    '{"Stage":' + JsonString(Stage) + ',"Percent":' + IntToStr(Percent) +
    ',"Message":' + JsonString(Message) + ',"ProgramDir":' + JsonString(ExpandConstant('{app}')) +
    ',"DataDir":' + JsonString(DataRoot) + ',"ImportSummary":' + JsonString(ImportSummary) + '}');
end;

function InitializeSetup: Boolean;
var Path, Json: String; Index, I: Integer;
begin
  Result := True;
  LastBridgePercent := -1;
  Path := ExpandConstant('{param:PLUSPROBE|}');
  if Path = '' then Exit;
  Index := DiscoverPlusOptions(DefaultInstallDir(''));
  Json := '{"Version":' + JsonString(PreviewVersion) + ',"Selected":' + IntToStr(Index) +
    ',"DefaultProgram":' + JsonString(DefaultInstallDir('')) +
#ifdef TestBuild
    ',"DefaultData":' + JsonString(ExpandConstant('{param:DATADIR|{tmp}\PlusTestData}')) +
#else
    ',"DefaultData":' + JsonString(ExpandConstant('{localappdata}\StarwardPlus\Data')) +
#endif
    ',"OriginalProgram":' + JsonString(OriginalProgramDir) + ',"OriginalSource":' + JsonString(ImportSource) +
    ',"Error":' + JsonString(BridgeError) + ',"Copies":[';
  for I := 0 to GetArrayLength(Options) - 1 do begin
    if I > 0 then Json := Json + ',';
    Json := Json + '{"ProgramDir":' + JsonString(Options[I].ProgramDir) +
      ',"DataDir":' + JsonString(Options[I].DataDir) + ',"Version":' + JsonString(Options[I].Version) +
      ',"DataIdentity":' + JsonString(Options[I].DataIdentity) +
      ',"ExePath":' + JsonString(Options[I].ExePath) +
      ',"IsPortable":' + JsonBool(Options[I].IsPortable) + ',"HasRecord":' + JsonBool(Options[I].HasRecord) + '}';
  end;
  BridgeWrite(Path, Json + ']}');
  Result := False; { Exit before creating the wizard, filesystem targets, or registry state. }
end;

procedure BridgeInitialize;
var Path, Mode, Selected, RequestedData, RequestedIdentity, RequestedVersion, RequestedSource: String;
begin
  Mode := ExpandConstant('{param:PLUSMODE|}');
  if (Mode <> '') and (ExpandConstant('{param:IMPORTSTARWARD|0}') = '1') then begin
    RequestedSource := ExpandConstant('{param:IMPORTSOURCE|}');
    if (RequestedSource = '') or not FileExists(AddBackslash(RequestedSource) + 'StarwardDatabase.db') or
       not SameDir(RequestedSource, ImportSource) then
      BridgeError := Tr('所选原版数据目录已不可用，请重新选择或关闭导入。',
        'The selected original data folder is unavailable. Select it again or turn off importing.');
  end;
  if (Mode = 'new') and (ActiveOption >= 0) then
    BridgeError := Tr('检测到了已有 Plus，请重新检测后选择升级。', 'An existing Plus copy was found. Scan again to upgrade.');
  if (Mode = 'existing') and (ActiveOption < 0) then
    BridgeError := Tr('原 Plus 副本已不可用，请重新检测。', 'The selected Plus copy is unavailable. Scan again.');
  Selected := ExpandConstant('{param:PLUSCOPY|}');
  if (Mode = 'existing') and (Selected = '') then BridgeError := 'Missing selected Plus copy.';
  { A requested directory may be used for relocating a portable copy; normal installed copies stay put. }
  if (Mode = 'existing') and (ActiveOption >= 0) then begin
    RequestedData := ExpandConstant('{param:DATADIR|}');
    RequestedIdentity := ExpandConstant('{param:PLUSIDENTITY|}');
    RequestedVersion := ExpandConstant('{param:PLUSVERSION|}');
    if (RequestedData = '') or
       ((ExistingRoot <> '') and not SameDir(RequestedData, ExistingRoot)) or
       (RequestedIdentity <> ExistingId) or
       ((RequestedVersion <> '') and (RequestedVersion <> Options[ActiveOption].Version)) then
      BridgeError := Tr('安装状态或数据位置已发生变化，请返回首页重新检测。',
        'The installation or data location changed. Return to the first page and scan again.');
    if not Options[ActiveOption].IsPortable then
      WizardForm.DirEdit.Text := Options[ActiveOption].ProgramDir
    else begin
      Selected := ExpandConstant('{param:DIR|}');
      if Selected <> '' then WizardForm.DirEdit.Text := Selected;
    end;
  end;
  Path := ExpandConstant('{param:PLUSCHECK|}');
  if Path <> '' then begin
    BridgeWrite(Path, '{"Error":' + JsonString(ValidateLocation) + '}');
    Abort; { Validation only: never reaches PrepareToInstall. }
  end;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var Percent: Integer;
begin
  if MaxProgress <= 0 then Exit;
  Percent := Round((CurProgress * 100.0) / MaxProgress);
  if Percent <> LastBridgePercent then begin
    LastBridgePercent := Percent;
    BridgeStatus('installing', Tr('正在安装程序文件', 'Installing application files'), Percent);
  end;
end;
