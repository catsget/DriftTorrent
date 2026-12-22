#define AppName "DriftTorrent"
#define AppExe "DriftTorrent.exe"
#define ProjectUrl "https://github.com/catsget/DriftTorrent"
#define AppBuild GetVersionNumbersString("..\dist\" + AppExe)

[Setup]
AppId={{9A22A066-74FA-46E2-AA98-D190D069FF04}
AppName={#AppName}
AppVersion={#ReleaseVersion}
AppPublisher=catsget
AppPublisherURL={#ProjectUrl}
AppSupportURL={#ProjectUrl}/issues
AppUpdatesURL={#ProjectUrl}/releases/latest
VersionInfoVersion={#AppBuild}
VersionInfoProductName={#AppName}
VersionInfoDescription=DriftTorrent Setup
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=no
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
AppMutex=Local\DriftTorrent.Desktop
CloseApplications=no
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\DriftTorrent\DriftTorrent.ico
WizardStyle=modern
Compression=lzma2/fast
OutputDir=..\dist
OutputBaseFilename=DriftTorrent-Setup-x64

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.ExplorerTask=Добавить «Открыть в DriftTorrent» в меню файлов .torrent
en.ExplorerTask=Add "Open in DriftTorrent" to the context menu for .torrent files
ru.LaunchApp=Запустить DriftTorrent
en.LaunchApp=Launch DriftTorrent
ru.InstallingWebView=Установка Microsoft Edge WebView2 Runtime…
en.InstallingWebView=Installing Microsoft Edge WebView2 Runtime…
ru.WebViewFailed=Не удалось установить Microsoft Edge WebView2 Runtime. Проверьте подключение к интернету или установите WebView2 вручную с сайта Microsoft. Затем повторите установку DriftTorrent.
en.WebViewFailed=Microsoft Edge WebView2 Runtime could not be installed. Check your internet connection or install WebView2 from Microsoft, then run DriftTorrent Setup again.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked
Name: "explorer"; Description: "{cm:ExplorerTask}"; Flags: unchecked

[Files]
Source: "..\dist\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\artifacts\installer\MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Parameters: "--register"; Tasks: explorer; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--unregister"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "UnregisterDriftTorrent"

[Code]
function HasWebView2: Boolean;
var
  Version: String;
  ClientKey: String;
begin
  ClientKey := 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  Result := RegQueryStringValue(HKLM32, ClientKey, 'pv', Version) and
    (Version <> '') and (Version <> '0.0.0.0');
  if not Result then
    Result := RegQueryStringValue(HKCU32, ClientKey, 'pv', Version) and
      (Version <> '') and (Version <> '0.0.0.0');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  if HasWebView2 then
  begin
    Log('WebView2 already installed');
    Exit;
  end;
  WizardForm.PreparingLabel.Caption := CustomMessage('InstallingWebView');
  ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
  if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or not HasWebView2 then
    Result := CustomMessage('WebViewFailed');
end;
