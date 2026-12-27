#define MyAppName "ChartLink for Clone Hero"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "ChartLink"
#define MyAppExeName "Clone Hero.exe"
#define MyRelayExe "ChartLinkRelay.exe"

[Setup]
AppId={{8D3C1E3B-7B58-4E1A-9A63-2C5F1D8B6A11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={code:GetDefaultGameDir}
DefaultGroupName=ChartLink for Clone Hero
DisableProgramGroupPage=auto
DisableDirPage=auto
AllowNoIcons=yes
OutputDir=..\dist
OutputBaseFilename=ChartLinkSetup-{#MyAppVersion}
SetupIconFile=assets\chartlink.ico
UninstallDisplayIcon={app}\ChartLink\relay\{#MyRelayExe}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes
RestartApplications=no
VersionInfoVersion=1.0.0.0
VersionInfoCompany=ChartLink
VersionInfoDescription=ChartLink installer for Clone Hero
VersionInfoProductName=ChartLink for Clone Hero
VersionInfoProductVersion=1.0.0
; Show the "select destination" page only when auto-detection fails.
DisableReadyPage=no
UsePreviousAppDir=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut for hosting a ChartLink relay"; GroupDescription: "Additional shortcuts:"; Flags: unchecked
Name: "firewall"; Description: "Add Windows Firewall rules for ChartLink (relay TCP 8765, direct TCP 14244-14253, LAN discovery UDP 14245)"; GroupDescription: "Network:"; Flags: checkedonce
Name: "launchgame"; Description: "Launch Clone Hero with ChartLink after installation"; GroupDescription: "After installation:"; Flags: checkedonce

[Files]
; ChartLink plugin (always installed / updated)
Source: "stage\plugin\ChartLink.dll"; DestDir: "{app}\BepInEx\plugins\ChartLink"; Flags: ignoreversion
Source: "stage\plugin\ChartLink.Core.dll"; DestDir: "{app}\BepInEx\plugins\ChartLink"; Flags: ignoreversion

; Bundled BepInEx 6 IL2CPP runtime (only when BepInEx is not already installed; BepInEx generates interop on first launch)
Source: "stage\bepinex\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion; Check: NeedBundledBepInEx

; Relay, docs, screenshots
Source: "stage\relay\ChartLinkRelay.exe"; DestDir: "{app}\ChartLink\relay"; Flags: ignoreversion
Source: "stage\relay\relay.py"; DestDir: "{app}\ChartLink\relay"; Flags: ignoreversion
Source: "stage\relay\README.md"; DestDir: "{app}\ChartLink\relay"; Flags: ignoreversion
Source: "stage\docs\README.md"; DestDir: "{app}\ChartLink"; Flags: ignoreversion
Source: "stage\docs\THIRD_PARTY_NOTICES.txt"; DestDir: "{app}\ChartLink"; Flags: ignoreversion
Source: "stage\docs\screenshots\*.png"; DestDir: "{app}\ChartLink\docs\screenshots"; Flags: ignoreversion

[Dirs]
Name: "{app}\BepInEx\plugins\ChartLink"
Name: "{app}\BepInEx\cache"

[Icons]
Name: "{group}\Host a ChartLink Relay"; Filename: "{app}\ChartLink\relay\{#MyRelayExe}"; Parameters: "--host 0.0.0.0 --port 8765"; WorkingDir: "{app}\ChartLink\relay"; IconFilename: "{app}\ChartLink\relay\{#MyRelayExe}"
Name: "{group}\ChartLink README"; Filename: "{app}\ChartLink\README.md"
Name: "{group}\Uninstall ChartLink"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Host ChartLink Relay"; Filename: "{app}\ChartLink\relay\{#MyRelayExe}"; Parameters: "--host 0.0.0.0 --port 8765"; WorkingDir: "{app}\ChartLink\relay"; IconFilename: "{app}\ChartLink\relay\{#MyRelayExe}"; Tasks: desktopicon
Name: "{autodesktop}\ChartLink README"; Filename: "{app}\ChartLink\README.md"; Tasks: desktopicon

[Run]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""ChartLink Relay (TCP 8765)"" dir=in action=allow protocol=TCP localport=8765"; Flags: runhidden; Tasks: firewall; StatusMsg: "Adding ChartLink firewall rules..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""ChartLink Direct (TCP 14244-14253)"" dir=in action=allow protocol=TCP localport=14244-14253"; Flags: runhidden; Tasks: firewall
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""ChartLink LAN Discovery (UDP 14245)"" dir=in action=allow protocol=UDP localport=14245"; Flags: runhidden; Tasks: firewall
Filename: "{app}\ChartLink\relay\{#MyRelayExe}"; Parameters: "--host 0.0.0.0 --port 8765"; Description: "Start the ChartLink relay on this PC (share the URL it prints with friends)"; Flags: postinstall nowait skipifsilent unchecked; WorkingDir: "{app}\ChartLink\relay"
Filename: "{app}\{#MyAppExeName}"; Description: "Launch Clone Hero with ChartLink"; Flags: postinstall nowait skipifsilent; Tasks: launchgame

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""ChartLink Relay (TCP 8765)"""; Flags: runhidden; RunOnceId: "CLFirewallRelay"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""ChartLink Direct (TCP 14244-14253)"""; Flags: runhidden; RunOnceId: "CLFirewallDirect"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""ChartLink LAN Discovery (UDP 14245)"""; Flags: runhidden; RunOnceId: "CLFirewallLan"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\ChartLink"

[Code]
var
  BundledBepInExInstalled: Boolean;
  InstallBundledBepInEx: Boolean;

function IsGameDir(const Dir: string): Boolean;
var
  D: string;
begin
  D := AddBackslash(Dir);
  Result := FileExists(D + 'Clone Hero.exe') and FileExists(D + 'GameAssembly.dll') and DirExists(D + 'Clone Hero_Data\il2cpp_data');
end;

function ParseVdfPathLine(const Line: string): string;
var
  I, Q: Integer;
  S: string;
begin
  Result := '';
  I := Pos('"path"', LowerCase(Line));
  if I = 0 then Exit;
  I := I + 6;
  Q := 0;
  while (I <= Length(Line)) and (Q < 1) do
  begin
    if Line[I] = '"' then Inc(Q);
    Inc(I);
  end;
  S := '';
  while (I <= Length(Line)) and (Line[I] <> '"') do
  begin
    S := S + Line[I];
    Inc(I);
  end;
  Result := S;
  StringChangeEx(Result, '\\', '\', True);
end;

function FindSteamGame(const SteamRoot: string): string;
var
  Content, Rest, Line: AnsiString;
  Lib: string;
  P: Integer;
begin
  Result := '';
  if IsGameDir(SteamRoot + '\steamapps\common\Clone Hero') then
  begin
    Result := SteamRoot + '\steamapps\common\Clone Hero';
    Exit;
  end;
  if not LoadStringFromFile(SteamRoot + '\steamapps\libraryfolders.vdf', Content) then Exit;
  Rest := Content;
  while Rest <> '' do
  begin
    P := Pos(#10, Rest);
    if P > 0 then
    begin
      Line := Copy(Rest, 1, P - 1);
      Delete(Rest, 1, P);
    end
    else
    begin
      Line := Rest;
      Rest := '';
    end;
    Lib := ParseVdfPathLine(Line);
    if (Lib <> '') and IsGameDir(Lib + '\steamapps\common\Clone Hero') then
    begin
      Result := Lib + '\steamapps\common\Clone Hero';
      Exit;
    end;
  end;
end;

procedure TryUninstallKeys(RootKey: Integer; const SubKey: string; var Found: string);
var
  Names: TArrayOfString;
  I: Integer;
  Key, DisplayName, Loc: string;
begin
  if Found <> '' then Exit;
  if not RegGetSubkeyNames(RootKey, SubKey, Names) then Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    Key := SubKey + '\' + Names[I];
    if RegQueryStringValue(RootKey, Key, 'DisplayName', DisplayName) and (Pos('clone hero', LowerCase(DisplayName)) > 0) then
    begin
      if RegQueryStringValue(RootKey, Key, 'InstallLocation', Loc) and (Loc <> '') and IsGameDir(Loc) then
      begin
        Found := Loc;
        Exit;
      end;
    end;
  end;
end;

function GetDefaultGameDir(Param: string): string;
var
  Found, SteamRoot: string;
  Cands: TArrayOfString;
  I: Integer;
begin
  Found := '';
  TryUninstallKeys(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall', Found);
  TryUninstallKeys(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall', Found);
  if Found <> '' then
  begin
    Result := Found;
    Exit;
  end;

  SteamRoot := '';
  if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', SteamRoot) then
  begin
    StringChangeEx(SteamRoot, '/', '\', True);
    Found := FindSteamGame(SteamRoot);
    if Found <> '' then
    begin
      Result := Found;
      Exit;
    end;
  end;

  SetArrayLength(Cands, 9);
  Cands[0] := ExpandConstant('{userpf}\Games\Clone Hero');
  Cands[1] := ExpandConstant('{userpf}\Clone Hero');
  Cands[2] := ExpandConstant('{autopf}\Clone Hero');
  Cands[3] := ExpandConstant('{autopf32}\Clone Hero');
  Cands[4] := 'C:\Games\Clone Hero';
  Cands[5] := 'C:\SteamLibrary\steamapps\common\Clone Hero';
  Cands[6] := 'D:\SteamLibrary\steamapps\common\Clone Hero';
  Cands[7] := 'D:\Games\Clone Hero';
  Cands[8] := ExpandConstant('{sd}\Clone Hero');
  for I := 0 to GetArrayLength(Cands) - 1 do
  begin
    if IsGameDir(Cands[I]) then
    begin
      Result := Cands[I];
      Exit;
    end;
  end;
  // Not found: point the wizard at the most common portable location and let the user browse.
  Result := ExpandConstant('{userpf}\Games\Clone Hero');
end;

function NeedBundledBepInEx: Boolean;
begin
  // Evaluated per file during [Files], so it must not depend on files that may already have been copied.
  Result := InstallBundledBepInEx;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  InstallBundledBepInEx := not FileExists(ExpandConstant('{app}\BepInEx\core\BepInEx.Unity.IL2CPP.dll'));
  BundledBepInExInstalled := InstallBundledBepInEx;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  AppDir, VersionFile: string;
  VersionJson: AnsiString;
begin
  Result := True;
  if CurPageID <> wpSelectDir then Exit;
  AppDir := AddBackslash(ExpandConstant('{app}'));
  if not FileExists(AppDir + 'Clone Hero.exe') then
  begin
    MsgBox('Clone Hero.exe was not found in:' + #13#10 + AppDir + #13#10#13#10 +
           'Select the Clone Hero folder — the one that contains Clone Hero.exe.', mbError, MB_OK);
    Result := False;
    Exit;
  end;
  if not FileExists(AppDir + 'GameAssembly.dll') or not DirExists(AppDir + 'Clone Hero_Data\il2cpp_data') then
  begin
    MsgBox('This copy of Clone Hero is not the IL2CPP build ChartLink needs.' + #13#10#13#10 +
           'ChartLink requires Clone Hero v1.1 (GameAssembly.dll and Clone Hero_Data\il2cpp_data must exist).' + #13#10 +
           'Update Clone Hero, then run this installer again.', mbError, MB_OK);
    Result := False;
    Exit;
  end;
  VersionFile := AppDir + 'Clone Hero_Data\version.json';
  if FileExists(VersionFile) and LoadStringFromFile(VersionFile, VersionJson) then
  begin
    if Pos('"v1.1', VersionJson) = 0 then
    begin
      if MsgBox('ChartLink was built and tested for Clone Hero v1.1.' + #13#10#13#10 +
                'The game in this folder reports a different version (' + #13#10 + Trim(VersionJson) + #13#10 + ').' + #13#10#13#10 +
                'Install anyway?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDNO then
      begin
        Result := False;
        Exit;
      end;
    end;
  end;
  // Bundled BepInEx state is computed once in PrepareToInstall.
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not WizardSilent) and BundledBepInExInstalled then
    MsgBox('ChartLink is installed, including BepInEx 6.' + #13#10#13#10 +
           'The first launch needs an internet connection while BepInEx generates its interop assemblies (usually under a minute).' + #13#10#13#10 +
           'Start Clone Hero and press F7 in the menu to open ChartLink.' + #13#10 +
           'To host a relay for friends, use the "Host a ChartLink Relay" shortcut.',
           mbInformation, MB_OK);
end;

