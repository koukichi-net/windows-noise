; Windows Noise のインストーラー。tools/build-installer.ps1 から呼ぶ。
; 管理者権限を使わず、今のユーザーだけに入れる。VB-CABLE は含めず、自動でも入れない。
#ifndef AppVersion
  #error AppVersion を指定してください
#endif

[Setup]
AppId={{6E0B7B62-6B8B-4C0B-9F0E-2D2B1C6A7F51}
AppName=Windows Noise
AppVersion={#AppVersion}
AppVerName=Windows Noise {#AppVersion}
AppPublisher=Windows Noise
AppPublisherURL=https://github.com/koukichi-net/windows-noise
DefaultDirName={localappdata}\Programs\WindowsNoise
DisableProgramGroupPage=yes
; 入れ替えの前にフォルダーの中身を消すので、入れる先は選ばせない。
DisableDirPage=yes
UsePreviousAppDir=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; アプリが動いていたら、閉じるよう案内する。
AppMutex=WindowsNoise.Running
CloseApplications=no
SetupIconFile=..\src\RadioNoise.App\Assets\idle.ico
UninstallDisplayIcon={app}\WindowsNoise.exe
UninstallDisplayName=Windows Noise
VersionInfoVersion={#AppVersion}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=WindowsNoise-Setup

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ja.RemoveSettings=設定と自分で作ったプリセットも削除しますか?
en.RemoveSettings=Do you also want to delete your settings and presets?

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; 前の版のファイルが混ざると起動しないことがあるので、入れ替える前に消す。
Type: filesandordirs; Name: "{app}\*"

[UninstallDelete]
; 上書きした後は、フォルダーを作った記録が残らないので、自分で消す。
Type: dirifempty; Name: "{app}"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Windows Noise"; Filename: "{app}\WindowsNoise.exe"
Name: "{autodesktop}\Windows Noise"; Filename: "{app}\WindowsNoise.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WindowsNoise.exe"; Description: "{cm:LaunchProgram,Windows Noise}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  Data := ExpandConstant('{localappdata}\WindowsNoise');
  if (CurUninstallStep = usPostUninstall) and DirExists(Data) then
    if SuppressibleMsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(Data, True, True, True);
end;
