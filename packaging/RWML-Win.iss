#define RuntimeVersion "10.0.16"
#define RuntimeFile "windowsdesktop-runtime-" + RuntimeVersion + "-win-x64.exe"
#define RuntimeUrl "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/" + RuntimeVersion + "/" + RuntimeFile
#define RuntimeSha256 "CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3"

[Setup]
AppId=RWPPTeam.RWML-Win
AppName=RWML-Win
AppVersion={#AppVersion}
AppPublisher=RWPP Team
DefaultDirName={commonpf64}\RWML-Win
DefaultGroupName=RWML-Win
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableDirPage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
MinVersion=10.0
WizardStyle=classic
WizardSizePercent=115
WizardImageFile=Assets\WizardBanner.bmp
SetupIconFile=..\RWML.Win.Launcher\Assets\rwml.ico
UninstallDisplayIcon={app}\RWML.Launcher.exe
OutputDir={#OutputDir}
OutputBaseFilename=RWML-Win-Setup-x64
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
AppMutex=Local\RWML.Win.Game.v1

[Languages]
Name: "zh"; MessagesFile: "compiler:Default.isl,ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
zh.DesktopIcon=创建桌面快捷方式
en.DesktopIcon=Create a desktop shortcut
zh.LaunchApp=打开 RWML-Win
en.LaunchApp=Launch RWML-Win
zh.OverwriteReady=所选目录已安装 RWML-Win，可以覆盖安装。
en.OverwriteReady=RWML-Win is already installed in this folder.
zh.OverwriteButton=覆盖安装(&I)
en.OverwriteButton=&Overwrite
zh.DownloadRuntime=下载 .NET 10 桌面运行时
en.DownloadRuntime=Downloading the .NET 10 Desktop Runtime
zh.DownloadDescription=正在从微软下载 x64 运行时。
en.DownloadDescription=Downloading the x64 runtime from Microsoft.
zh.InstallRuntime=安装 .NET 10 桌面运行时
en.InstallRuntime=Installing the .NET 10 Desktop Runtime
zh.InstallDescription=正在安装微软桌面运行时，请稍候。
en.InstallDescription=Please wait while the Microsoft Desktop Runtime is installed.
zh.RuntimeDownloadError=运行时下载或校验失败。%n请检查网络连接后重试。%n%n%1
en.RuntimeDownloadError=The runtime download or verification failed.%nCheck your connection and try again.%n%n%1
zh.RuntimeStartError=无法启动微软运行时安装程序。%n%n%1
en.RuntimeStartError=Could not start the Microsoft runtime installer.%n%n%1
zh.RuntimeExitError=微软运行时安装程序返回错误 %1。
en.RuntimeExitError=The Microsoft runtime installer returned error %1.
zh.RuntimeMissing=安装后仍未检测到 x64 .NET 10 桌面运行时。
en.RuntimeMissing=The x64 .NET 10 Desktop Runtime was not detected after setup.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "installed-layout.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\RWML-Win"; Filename: "{app}\RWML.Launcher.exe"; WorkingDir: "{app}"
Name: "{commondesktop}\RWML-Win"; Filename: "{app}\RWML.Launcher.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\RWML.Launcher.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
var
  DownloadPage: TDownloadWizardPage;
  RuntimeInstallPage: TOutputMarqueeProgressWizardPage;
  RuntimeNeedsRestart: Boolean;
  ReadyLabelCaption: String;

function HasRuntime(const Root, Framework: String): Boolean;
var
  Candidate: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Root) + 'shared\' + Framework + '\10.0.*', Candidate) then
  try
    repeat
      if ((Candidate.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
         (StrToIntDef(Copy(Candidate.Name, 6, Length(Candidate.Name)), -1) >= 0) then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(Candidate);
  finally
    FindClose(Candidate);
  end;
end;

function HasDesktopRuntimeAt(const Root: String): Boolean;
begin
  Result := (Root <> '') and FileExists(AddBackslash(Root) + 'dotnet.exe') and
    HasRuntime(Root, 'Microsoft.NETCore.App') and HasRuntime(Root, 'Microsoft.WindowsDesktop.App');
end;

function HasDesktopRuntime: Boolean;
var
  RegisteredRoot: String;
begin
  if RegQueryStringValue(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64',
      'InstallLocation', RegisteredRoot) and HasDesktopRuntimeAt(RegisteredRoot) then
  begin
    Result := True;
    Exit;
  end;

  Result := HasDesktopRuntimeAt(GetEnv('DOTNET_ROOT_X64')) or
    HasDesktopRuntimeAt(GetEnv('DOTNET_ROOT')) or
    HasDesktopRuntimeAt(ExpandConstant('{commonpf64}\dotnet'));
end;

procedure InitializeWizard;
begin
  ReadyLabelCaption := WizardForm.ReadyLabel.Caption;
  DownloadPage := CreateDownloadPage(CustomMessage('DownloadRuntime'), CustomMessage('DownloadDescription'), nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
  RuntimeInstallPage := CreateOutputMarqueeProgressPage(
    CustomMessage('InstallRuntime'), CustomMessage('InstallDescription'));
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID <> wpReady then
    Exit;

  if FileExists(ExpandConstant('{app}\RWML.Launcher.exe')) then
  begin
    WizardForm.ReadyLabel.Caption := CustomMessage('OverwriteReady');
    WizardForm.NextButton.Caption := CustomMessage('OverwriteButton');
  end
  else
  begin
    WizardForm.ReadyLabel.Caption := ReadyLabelCaption;
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  RuntimePath: String;
  ExitCode: Integer;
begin
  Result := '';
  if HasDesktopRuntime then
    Exit;

  RuntimePath := ExpandConstant('{tmp}\{#RuntimeFile}');
  DownloadPage.Clear;
  DownloadPage.Add('{#RuntimeUrl}', '{#RuntimeFile}', '{#RuntimeSha256}');
  if not WizardSilent then
    DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      Result := FmtMessage(CustomMessage('RuntimeDownloadError'), [GetExceptionMessage]);
      Exit;
    end;
  finally
    if not WizardSilent then
      DownloadPage.Hide;
  end;

  if not WizardSilent then
    RuntimeInstallPage.Show;
  try
    if not Exec(RuntimePath, '/install /quiet /norestart', '', SW_HIDE,
        ewWaitUntilTerminated, ExitCode) then
      Result := FmtMessage(CustomMessage('RuntimeStartError'), [SysErrorMessage(ExitCode)])
    else if ExitCode = 3010 then
      RuntimeNeedsRestart := True
    else if ExitCode <> 0 then
      Result := FmtMessage(CustomMessage('RuntimeExitError'), [IntToStr(ExitCode)])
    else if not HasDesktopRuntime then
      Result := CustomMessage('RuntimeMissing');
  finally
    if not WizardSilent then
      RuntimeInstallPage.Hide;
    DeleteFile(RuntimePath);
  end;
end;

function NeedRestart: Boolean;
begin
  Result := RuntimeNeedsRestart;
end;
