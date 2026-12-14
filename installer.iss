; Subtitle Studio 安装程序（Inno Setup 6.5+）
; 用法：先运行 .\publish.ps1 生成发布目录，再运行 .\installer.ps1 [-Mode slim]
; 也可直接：iscc.exe /DAppVersion=1.1.6-dev installer.iss
;
; 完整版与 slim 版共用同一个 AppId（升级/卸载识别码），因此两者可以互相覆盖升级。

#ifndef AppVersion
  #define AppVersion "1.1.6-dev"
#endif

; Inno 的 VersionInfoVersion 只接受纯数字（x.y.z[.w]）；1.2.0-dev 这种带后缀的
; 版本号要先把后缀剪掉，否则编译直接报 "Value of [Setup] section directive
; VersionInfoVersion is invalid"。AppVersion 本身仍然带后缀，文件名和界面照常显示。
#define AppVersionDashPos Pos("-", AppVersion)
#if AppVersionDashPos > 0
  #define AppVersionNumeric Copy(AppVersion, 1, AppVersionDashPos - 1)
#else
  #define AppVersionNumeric AppVersion
#endif

#ifndef SourceDir
  #define SourceDir "dist\SubtitleStudio"
#endif

#ifndef OutputBase
  #define OutputBase "SubtitleStudio-Setup-" + AppVersion
#endif

#define AppName "Subtitle Studio"
#define AppExeName "SubtitleStudio.exe"
#define AppPublisher "Subtitle Studio"

[Setup]
; AppId 是升级/卸载的识别码，发布后不要再改
AppId={{AE3C3FDD-5FB6-4DAA-940B-D30B4F8E3CC9}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
; slim 不带 .NET 运行时，安装说明里要写清楚额外依赖
#ifdef IsSlim
AppComments=Extract audio from video, create editable subtitles, and export alpha overlay videos or subtitle files. Requires .NET 10 Desktop Runtime.
#else
AppComments=Extract audio from video, create editable subtitles, and export alpha overlay videos or subtitle files
#endif
VersionInfoVersion={#AppVersionNumeric}
VersionInfoProductName={#AppName}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\Subtitle Studio
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; 默认按当前用户安装，不弹 UAC；安装向导里也可以改成装给所有用户
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=dist
OutputBaseFilename={#OutputBase}
SetupIconFile=src\SubtitleStudio.App\Assets\icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "tools\setup\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
; 桌面图标默认勾选（用户可以取消），开始菜单快捷方式始终创建
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; config\ 是运行期产生的用户设置（可能含 API Key），日志也不该分发；README 只随源码包走
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "config\*,*.log,README.md,README.zh-CN.md"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
