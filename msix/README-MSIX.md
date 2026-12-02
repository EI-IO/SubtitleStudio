# 微软应用商店（MSIX）打包说明

本目录是给微软应用商店用的 MSIX 打包配置，载荷直接取 `dist\SubtitleStudio`（self-contained win-x64 Release，含 `tools\ffmpeg\bin`，不含 models）。

## 已生成的产物

| 文件 | 大小 | 用途 |
| --- | --- | --- |
| `dist\SubtitleStudio_1.1.3.0_x64.msix` | 55.3 MB | 提交商店（未签名，商店会用自己的证书重签） |
| `dist\SubtitleStudio_1.1.3.0_x64.msixupload` | 55.1 MB | 同上，Partner Center 也认这种“上传包”格式 |

包内共 251 个文件，`makeappx unpack` 回读校验通过（哈希/块表一致），`AppxBlockMap.xml`、`AppxManifest.xml`、`PRIVACY.txt`、`Assets\*`、`tools\ffmpeg\bin\*.exe` 都在。

## 提交前必须改的三处

打开 `msix\AppxManifest.xml`，把下面三个占位符换成 Partner Center 里“产品标识”页面给出的实际值（**Name 和 Publisher 必须完全一致，差一个字符审核就会拒**）：

1. `<Identity Name="SubtitleStudio" ...>` —— 换成 Partner Center 保留应用名后分配的 Package/Identity Name。
2. `<Identity Publisher="CN=REPLACE-WITH-PARTNER-CENTER-PUBLISHER" ...>` —— 换成那页的 Publisher（形如 `CN=1A2B3C4D-....`）。
3. `<PublisherDisplayName>REPLACE-WITH-PUBLISHER-DISPLAY-NAME</PublisherDisplayName>` —— 换成显示在商店里的发行者名称。

改完重新打包即可（版本号在同一个 Identity 里，每次提交必须比上一次大，例如 1.1.4.0）。

## 重新生成

```powershell
# 1) 先发布 full 载荷（自包含 win-x64，不含模型）
cd SubtitleStudio
powershell -ExecutionPolicy Bypass -File publish.ps1 -NoModel

# 2) 打包 MSIX（会自动把 dist\SubtitleStudio 拷进暂存目录再打）
powershell -ExecutionPolicy Bypass -File msix\make-msix.ps1
```

图标是从 `src\SubtitleStudio.App\Assets\icon.png` 自动缩放的，改图标后重跑：

```powershell
powershell -ExecutionPolicy Bypass -File ..\_tools\mk_msix_assets.ps1
```

`makeappx.exe` 用的是 NuGet 包 `Microsoft.Windows.SDK.BuildTools` 10.0.28000.2957 里的 x64 工具，解包在 `_tools\sdkbt\x64\`。注意必须整目录使用：`makeappx.exe` 依赖同目录的 `appxpackaging.dll` 等，单拷一个 exe 会报“并行配置不正确”。

## 为 MSIX 做的代码适配

MSIX 安装目录（`C:\Program Files\WindowsApps\...`）**只读**，原来模型目录无条件落在 `AppContext.BaseDirectory\models` 会写不进去。已改 `src\SubtitleStudio.Core\Asr\ModelCatalog.cs`：

- 安装目录可写 → 仍然用 `安装目录\models`（安装版 / 便携版行为不变）；
- 安装目录不可写（MSIX / 受保护目录）→ 回退到 `%LOCALAPPDATA%\SubtitleStudio\models`，没有 LOCALAPPDATA 时退到 `%TEMP%\subtitle-studio\models`。

其余可写目录（设置、临时工作区、导出目录、字体缓存）本来就是 `%LOCALAPPDATA%` 优先，不用改。安装目录里的 `tools\ffmpeg\bin`、`lang\*.json` 都是只读读取，没问题。

## 商店审核要点

- **能力（Capabilities）**：`runFullTrust`（完整信任的桌面应用必须有）+ `internetClient`（云端识别、下载模型）。提审时“限制性功能”一栏要勾 runFullTrust 并写理由，例如“本应用为本机 ffmpeg/whisper 桌面工具，需要完整信任以便调用随包分发的命令行工具”。
- **隐私政策 URL**：商店要求填一个可公开访问的隐私政策链接。仓库里的 `PRIVACY.txt` 已随包附带，把同样内容发到 GitHub Pages / 仓库 README 页后把链接填进提审页。
- **体积**：单包上限 25 GB，现在 55 MB，无需拆包。
- **设备家族**：`Windows.Desktop`，最低 `10.0.17763.0`（Win10 1809），与 .NET 10 self-contained 的实际需求一致。
- **EXE 返回值**（安装器的“应用已安装/失败”表格）：那是 Inno Setup 安装包的配置，跟 MSIX 无关；MSIX 由商店安装，不需要填。
- **签名**：商店会重签，提交不需要自签。只有本机侧载测试才需要自签证书（`make-msix.ps1 -Pfxcert a.pfx -PfxPassword pwd`，且证书要导入“受信任的根证书颁发机构”）。
- **语言资源**：清单声明 `zh-CN` 与 `en-US`，提审时商店会按这两种语言分别展示；若只想上一种，删掉另一行 `<Resource Language>` 即可。

## 未做的验证

- 没有在本机安装这个 MSIX（需要先导入自签证书并信任，属于会改系统状态的操作）。结构层面已用 `makeappx unpack` 完整回读校验；CLI 冒烟测试 `SubtitleStudio.Cli.exe --help` 退出码 0。
- 未跑 Windows App Certification Kit（本机没装 SDK 的 WACK 组件）；上面“商店审核要点”是按清单实际取值逐条核对的。
