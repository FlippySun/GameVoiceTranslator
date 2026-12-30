; 游戏双译 安装包（Inno Setup 6）
; 构建：powershell -File installer\build-installer.ps1
; 内容：自带 .NET 运行环境的程序（publish 目录）。虚拟声卡不打包，由软件里的“安装环境”按钮从 VB-Audio 官网下载

#define AppName "游戏双译"
#define AppExe "GameVoiceTranslator.exe"
#ifndef AppVersion
  #define AppVersion "1.1.2"
#endif

[Setup]
AppId={{A3870EE6-D118-4D2B-AC0D-A3ABA907E63B}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} 安装程序
; 默认装到当前用户目录，不需要管理员权限；装虚拟声卡时软件会单独请求一次授权
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=..\src\GVT.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
OutputDir=output
OutputBaseFilename=GameVoiceTranslator-Setup-{#AppVersion}
; 安装 / 卸载时如果软件正在运行，提示先关闭
AppMutex=GVT_GameVoiceTranslator_SingleInstance
CloseApplications=yes
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage

[Languages]
; 按 Windows 界面语言自动选择，不弹语言选择框；中日韩俄以外用英文（第一项是匹配不到时的默认）
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "chs"; MessagesFile: "ChineseSimplified.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
chs.ShortcutGroup=快捷方式：
chs.CreateDesktopIcon=创建桌面快捷方式
chs.UninstallApp=卸载 %1
chs.LaunchApp=立即打开 %1
en.ShortcutGroup=Shortcuts:
en.CreateDesktopIcon=Create a desktop shortcut
en.UninstallApp=Uninstall Game Voice Translator
en.LaunchApp=Open Game Voice Translator now
ja.ShortcutGroup=ショートカット：
ja.CreateDesktopIcon=デスクトップにショートカットを作成する
ja.UninstallApp=Game Voice Translator をアンインストール
ja.LaunchApp=Game Voice Translator を今すぐ起動する
ko.ShortcutGroup=바로 가기:
ko.CreateDesktopIcon=바탕 화면 바로 가기 만들기
ko.UninstallApp=Game Voice Translator 제거
ko.LaunchApp=지금 Game Voice Translator 실행
ru.ShortcutGroup=Ярлыки:
ru.CreateDesktopIcon=Создать ярлык на рабочем столе
ru.UninstallApp=Удалить Game Voice Translator
ru.LaunchApp=Запустить Game Voice Translator

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:ShortcutGroup}"

[InstallDelete]
; 网页界面的脚本文件名每个版本都不同，覆盖安装前清掉旧的
Type: filesandordirs; Name: "{app}\wwwroot"

[UninstallDelete]
; 网页界面的缓存（设置和记录在别处，不动）
Type: filesandordirs; Name: "{localappdata}\GameVoiceTranslator\webview"

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\{cm:UninstallApp,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp,{#AppName}}"; Flags: nowait postinstall skipifsilent
; 软件内自动更新用的是静默安装：装完自动重新打开软件
Filename: "{app}\{#AppExe}"; Flags: nowait skipifnotsilent

[UninstallRun]
; 卸载前结束可能还在运行的原声恢复进程
Filename: "{sys}\taskkill.exe"; Parameters: "/IM GVT.Watchdog.exe /F"; Flags: runhidden; RunOnceId: "KillWatchdog"
