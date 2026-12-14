; MacPadWin Installer Script (Inno Setup 6.7.3)
; Packages self-contained MacPadWin.exe and Microsoft-signed MagicTrackpad2ForWindows v2.3 driver.

[Setup]
AppId={{B3E47A12-8C65-4D9E-A3E1-729D54C8B102}
AppName=MacPadWin
AppVersion=1.0.0
AppPublisher=MacPadWin
AppPublisherURL=https://github.com/vitoplantamura/MagicTrackpad2ForWindows
DefaultDirName={autopf}\MacPadWin
DefaultGroupName=MacPadWin
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\MacPadWin_SingleInstance
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=MacPadWin-Setup
SetupIconFile=..\src\MacPadWin\Assets\AppIcon.ico
UninstallDisplayIcon={app}\MacPadWin.exe
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "ptpconfig"; Description: "Apply recommended Windows Precision Touchpad settings (natural scroll, 3-finger drag compatibility)"; GroupDescription: "Configuration:"
Name: "autostart"; Description: "Start MacPadWin automatically with Windows"; GroupDescription: "Configuration:"

[Files]
Source: "..\src\MacPadWin\bin\Release\net8.0-windows\win-x64\publish\MacPadWin.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\drivers\AMD64\*"; DestDir: "{app}\driver\AMD64"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE-MIT"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\MacPadWin"; Filename: "{app}\MacPadWin.exe"
Name: "{group}\Uninstall MacPadWin"; Filename: "{uninstallexe}"

[Registry]
; Set AllowNonAdminAccess BEFORE [Run] so non-admin MacPadWin.exe can actuate haptics and query USB pipe immediately.
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\AmtPtpHidFilter\Parameters"; ValueType: dword; ValueName: "AllowNonAdminAccess"; ValueData: "1"
Root: HKLM; Subkey: "SOFTWARE\Microsoft\Windows NT\CurrentVersion\WUDF\Services\AmtPtpDeviceUsbUm\Parameters"; ValueType: dword; ValueName: "AllowNonAdminAccess"; ValueData: "1"

[Run]
; Step 1 (via Check: InstallAmtPtpDriver) installs AmtPtpDevice.inf via pnputil.
; Step 2 (command below) safely rebinds any matching trackpad node stuck on msmouse.inf or input.inf.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command ""try {{ Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {{ $_.InstanceId -like 'HID\{{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0324*' -or $_.InstanceId -like 'HID\{{00001124-0000-1000-8000-00805F9B34FB}_VID&0001004C_PID&0265*' -or $_.InstanceId -like 'USB\VID_05AC&PID_0324&MI_01*' -or $_.InstanceId -like 'USB\VID_05AC&PID_0265&MI_01*' }} | ForEach-Object {{ $inf = (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName 'DEVPKEY_Device_DriverInfPath' -ErrorAction SilentlyContinue).Data; if ($inf -match '^(msmouse|input)\.inf$') {{ & pnputil.exe /restart-device $_.InstanceId | Out-Null }} }} }} catch {{}}"""; StatusMsg: "Installing Apple Magic Trackpad driver and updating PnP nodes..."; Flags: runhidden waituntilterminated; Check: InstallAmtPtpDriver
; Step 3: Per-user Precision Touchpad configuration under logged-in user token.
Filename: "{app}\MacPadWin.exe"; Parameters: "--setup-ptp"; Tasks: ptpconfig; StatusMsg: "Applying Windows Precision Touchpad settings..."; Flags: runhidden runasoriginaluser waituntilterminated
; Step 4: Per-user autostart registration under logged-in user token.
Filename: "{app}\MacPadWin.exe"; Parameters: "--set-autostart"; Tasks: autostart; StatusMsg: "Configuring MacPadWin autostart..."; Flags: runhidden runasoriginaluser waituntilterminated
; Step 5: Launch tray application under logged-in user token.
Filename: "{app}\MacPadWin.exe"; Description: "Launch MacPadWin"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\MacPadWin.exe"; Parameters: "--shutdown"; Flags: runhidden waituntilterminated; RunOnceId: "MacPadWinShutdown"

[Code]
var
  DriverNeedsRestart: Boolean;
  DriverInstallExecuted: Boolean;

function NeedRestart(): Boolean;
begin
  Result := DriverNeedsRestart;
end;

function InstallAmtPtpDriver(): Boolean;
var
  InfPath: String;
  Params: String;
  ResultCode: Integer;
  ErrMsg: String;
begin
  if DriverInstallExecuted then
  begin
    Result := True;
    Exit;
  end;

  DriverInstallExecuted := True;
  InfPath := ExpandConstant('{app}\driver\AMD64\AmtPtpDevice.inf');
  Params := '/add-driver "' + InfPath + '" /install';

  Log('Installing driver via pnputil.exe ' + Params);
  if not Exec(ExpandConstant('{sys}\pnputil.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    ErrMsg := Format('Failed to launch pnputil.exe to install "%s" (Win32 error %d: %s).', [InfPath, ResultCode, SysErrorMessage(ResultCode)]);
    Log(ErrMsg);
    RaiseException(ErrMsg);
  end;

  case ResultCode of
    0:
      begin
        Log('pnputil.exe installed AmtPtpDevice.inf cleanly (exit code 0).');
        Result := True;
      end;
    259:
      begin
        Log('pnputil.exe reported driver is already up to date (exit code 259).');
        Result := True;
      end;
    3010:
      begin
        Log('pnputil.exe installed AmtPtpDevice.inf; reboot required (exit code 3010).');
        DriverNeedsRestart := True;
        Result := True;
      end;
  else
    begin
      ErrMsg := Format('Failed to install Apple Magic Trackpad driver "%s" (pnputil.exe exit code %d).', [InfPath, ResultCode]);
      Log(ErrMsg);
      RaiseException(ErrMsg);
    end;
  end;
end;

procedure StopRunningMacPadWin();
var
  I: Integer;
  ResultCode: Integer;
begin
  for I := 0 to 9 do
  begin
    if not CheckForMutexes('Local\MacPadWin_SingleInstance') then
      Exit;
    Sleep(200);
  end;

  Log('MacPadWin is still running after --shutdown; sending taskkill /IM MacPadWin.exe.');
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM MacPadWin.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  for I := 0 to 9 do
  begin
    if not CheckForMutexes('Local\MacPadWin_SingleInstance') then
      Exit;
    Sleep(200);
  end;

  Log('MacPadWin is still running; forcing termination with taskkill /F /IM MacPadWin.exe.');
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM MacPadWin.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(300);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  AppExe: String;
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopRunningMacPadWin();

    AppExe := ExpandConstant('{app}\MacPadWin.exe');
    if FileExists(AppExe) then
    begin
      if not ExecAsOriginalUser(AppExe, '--remove-autostart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
        Log(Format('Failed to run --remove-autostart as original user (code %d).', [ResultCode]));

      if not UninstallSilent then
      begin
        if MsgBox('Do you want to restore your original Windows Precision Touchpad settings?', mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = idYes then
        begin
          if not ExecAsOriginalUser(AppExe, '--restore-ptp', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
            Log(Format('Failed to run --restore-ptp as original user (code %d).', [ResultCode]));
        end;
      end;
    end;
  end;
end;
