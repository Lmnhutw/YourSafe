; Compile only with a locally installed Inno Setup compiler. The release script supplies
; AppVersion, SourceDir, and OutputDir after it validates the self-contained payload.
#ifndef AppVersion
  #error AppVersion must be supplied by scripts\Publish-WindowsRelease.ps1.
#endif
#ifndef SourceDir
  #error SourceDir must be supplied by scripts\Publish-WindowsRelease.ps1.
#endif
#ifndef OutputDir
  #error OutputDir must be supplied by scripts\Publish-WindowsRelease.ps1.
#endif
#define HasChromeHost FileExists(SourceDir + "\yoursafe-native-chrome.json")
#define HasEdgeHost FileExists(SourceDir + "\yoursafe-native-edge.json")

[Setup]
AppId={{8DFF6D6D-6678-4455-9B24-CEB32A1D854A}
AppName=YourSafe
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=Lmnhutw
DefaultDirName={localappdata}\Programs\YourSafe
DefaultGroupName=YourSafe
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=YourSafe-setup
Compression=lzma2
SolidCompression=yes
UninstallDisplayName=YourSafe
UsePreviousAppDir=yes
AppMutex=Local\PasswordTool.WinUI.SingleInstance,Local\PasswordTool.NativeHost.Release

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\YourSafe"; Filename: "{app}\YourSafe.exe"

[Run]
Filename: "{app}\YourSafe.exe"; Description: "Launch YourSafe"; Flags: nowait postinstall skipifsilent

[Registry]
#if HasChromeHost
Root: HKCU32; Subkey: "Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.yoursafe.autofill"; ValueType: string; ValueName: ""; ValueData: "{app}\yoursafe-native-chrome.json"; Check: FileExists(ExpandConstant('{app}\yoursafe-native-chrome.json'))
Root: HKCU32; Subkey: "Software\Google\Chrome\NativeMessagingHosts\com.yoursafe.autofill"; ValueType: string; ValueName: ""; ValueData: "{app}\yoursafe-native-chrome.json"; Check: FileExists(ExpandConstant('{app}\yoursafe-native-chrome.json'))
#endif
#if HasEdgeHost
Root: HKCU32; Subkey: "Software\Microsoft\Edge\NativeMessagingHosts\com.yoursafe.autofill"; ValueType: string; ValueName: ""; ValueData: "{app}\yoursafe-native-edge.json"; Check: FileExists(ExpandConstant('{app}\yoursafe-native-edge.json'))
#endif
Root: HKCU64; Subkey: "Software\Lmnhutw\YourSafe"; ValueType: string; ValueName: "InstalledExecutable"; ValueData: "{app}\YourSafe.exe"

[Code]
const
  InstallKey = 'Software\Lmnhutw\YourSafe';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8DFF6D6D-6678-4455-9B24-CEB32A1D854A}_is1';
  StartupKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  ChromeKey = 'Software\Google\Chrome\NativeMessagingHosts\com.yoursafe.autofill';
  BraveKey = 'Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.yoursafe.autofill';
  EdgeKey = 'Software\Microsoft\Edge\NativeMessagingHosts\com.yoursafe.autofill';

var
  PreviousExecutable: String;
  PreviousUninstaller: String;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Installed: String;
  CurrentVersion, RequestedVersion: Int64;
begin
  Result := '';
  if not RegKeyExists(HKCU64, UninstallKey) then Exit;
  if not RegQueryStringValue(HKCU64, UninstallKey, 'DisplayVersion', Installed) or
     not StrToVersion(Installed, CurrentVersion) or
     not StrToVersion('{#AppVersion}', RequestedVersion) then
    Result := 'Cannot verify the installed YourSafe version.'
  else if ComparePackedVersion(CurrentVersion, RequestedVersion) > 0 then
    Result := 'A newer YourSafe version is installed. Downgrades are blocked.';
end;

procedure DeletePreviousFile(const Path: String);
begin
  if FileExists(Path) and not DeleteFile(Path) then
    Log('Could not remove previous installation file: ' + Path);
end;

procedure RemoveOwnedHost(const Key, ManifestPath: String);
var
  Value: String;
begin
  if RegQueryStringValue(HKCU32, Key, '', Value) and (CompareText(Value, ManifestPath) = 0) then
  begin
    RegDeleteValue(HKCU32, Key, '');
    RegDeleteKeyIfEmpty(HKCU32, Key);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  NewExecutable, PreviousDir, Value, OldManifest: String;
begin
  if CurStep = ssInstall then
  begin
    if not RegQueryStringValue(HKCU64, InstallKey, 'InstalledExecutable', PreviousExecutable) or
       (CompareText(ExtractFileName(PreviousExecutable), 'YourSafe.exe') <> 0) or
       not FileExists(PreviousExecutable) then
      PreviousExecutable := '';
    if (PreviousExecutable <> '') and RegQueryStringValue(HKCU64, UninstallKey, 'UninstallString', Value) then
    begin
      Value := RemoveQuotes(Value);
      if (CompareText(ExtractFileDir(Value), ExtractFileDir(PreviousExecutable)) = 0) and
         (CompareText(ExtractFileExt(Value), '.exe') = 0) and
         (CompareText(Copy(ExtractFileName(Value), 1, 5), 'unins') = 0) and
         (Length(ExtractFileName(Value)) = 12) and
         (StrToIntDef(Copy(ExtractFileName(Value), 6, 3), -1) >= 0) then
        PreviousUninstaller := Value;
    end;
  end;

  if (CurStep <> ssPostInstall) or (PreviousExecutable = '') then
    Exit;

  NewExecutable := ExpandConstant('{app}\YourSafe.exe');
  if (CompareText(PreviousExecutable, NewExecutable) <> 0) and
     RegQueryStringValue(HKCU64, StartupKey, 'YourSafe', Value) and
     (CompareText(Value, '"' + PreviousExecutable + '" --windows-startup') = 0) then
  begin
    Value := '"' + NewExecutable + '" --windows-startup';
    if Length(Value) <= 260 then
    begin
      if not RegWriteStringValue(HKCU64, StartupKey, 'YourSafe', Value) then
        Log('Could not migrate the YourSafe startup command.');
    end
    else
      RegDeleteValue(HKCU64, StartupKey, 'YourSafe');
  end;

  PreviousDir := ExtractFileDir(PreviousExecutable);
#if !HasChromeHost
  OldManifest := AddBackslash(PreviousDir) + 'yoursafe-native-chrome.json';
  RemoveOwnedHost(ChromeKey, OldManifest);
  RemoveOwnedHost(BraveKey, OldManifest);
  DeletePreviousFile(OldManifest);
#endif
#if !HasEdgeHost
  OldManifest := AddBackslash(PreviousDir) + 'yoursafe-native-edge.json';
  RemoveOwnedHost(EdgeKey, OldManifest);
  DeletePreviousFile(OldManifest);
#endif

  if CompareText(PreviousExecutable, NewExecutable) <> 0 then
  begin
    DeletePreviousFile(PreviousExecutable);
    DeletePreviousFile(AddBackslash(PreviousDir) + 'YourSafe.NativeHost.exe');
    DeletePreviousFile(AddBackslash(PreviousDir) + 'yoursafe-native-chrome.json');
    DeletePreviousFile(AddBackslash(PreviousDir) + 'yoursafe-native-edge.json');
    if PreviousUninstaller <> '' then
    begin
      DeletePreviousFile(PreviousUninstaller);
      DeletePreviousFile(ChangeFileExt(PreviousUninstaller, '.dat'));
    end;
    RemoveDir(PreviousDir);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU64, 'Software\Microsoft\Windows\CurrentVersion\Run', 'YourSafe', Value) and
      (CompareText(Value, ExpandConstant('"{app}\YourSafe.exe" --windows-startup')) = 0) then
      RegDeleteValue(HKCU64, 'Software\Microsoft\Windows\CurrentVersion\Run', 'YourSafe');
    if RegQueryStringValue(HKCU64, 'Software\Lmnhutw\YourSafe', 'InstalledExecutable', Value) and
      (CompareText(Value, ExpandConstant('{app}\YourSafe.exe')) = 0) then
    begin
      RegDeleteValue(HKCU64, 'Software\Lmnhutw\YourSafe', 'InstalledExecutable');
      RegDeleteKeyIfEmpty(HKCU64, 'Software\Lmnhutw\YourSafe');
    end;
    if RegQueryStringValue(HKCU32, 'Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.yoursafe.autofill', '', Value) and
      (CompareText(Value, ExpandConstant('{app}\yoursafe-native-chrome.json')) = 0) then
    begin
      RegDeleteValue(HKCU32, 'Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.yoursafe.autofill', '');
      RegDeleteKeyIfEmpty(HKCU32, 'Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.yoursafe.autofill');
    end;
    if RegQueryStringValue(HKCU32, 'Software\Google\Chrome\NativeMessagingHosts\com.yoursafe.autofill', '', Value) and
      (CompareText(Value, ExpandConstant('{app}\yoursafe-native-chrome.json')) = 0) then
    begin
      RegDeleteValue(HKCU32, 'Software\Google\Chrome\NativeMessagingHosts\com.yoursafe.autofill', '');
      RegDeleteKeyIfEmpty(HKCU32, 'Software\Google\Chrome\NativeMessagingHosts\com.yoursafe.autofill');
    end;
    if RegQueryStringValue(HKCU32, 'Software\Microsoft\Edge\NativeMessagingHosts\com.yoursafe.autofill', '', Value) and
      (CompareText(Value, ExpandConstant('{app}\yoursafe-native-edge.json')) = 0) then
    begin
      RegDeleteValue(HKCU32, 'Software\Microsoft\Edge\NativeMessagingHosts\com.yoursafe.autofill', '');
      RegDeleteKeyIfEmpty(HKCU32, 'Software\Microsoft\Edge\NativeMessagingHosts\com.yoursafe.autofill');
    end;
  end;
end;

[UninstallDelete]
; Application binaries are removed by the uninstaller. Vault data intentionally lives in
; %LocalAppData%\PasswordTool, outside {app}, and is never removed by this installer.
