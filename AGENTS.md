# AGENTS.md

本文件面向在本仓库里改代码的 AI 编码代理和维护者。面向用户的介绍、使用方式和下载说明只写在 [README.zh-CN.md](README.zh-CN.md) 与 [README.md](README.md)，不要往 README 里堆实现细节。

## 项目概览

Subtitle Studio 是 Windows 10/11 x64 的本地字幕制作工具：导入音频/视频、按音轨提取音频、调用本地 Whisper 或在线语音识别服务生成字幕、在时间轴上编辑字幕与样式、导出视频（硬字幕叠加/封装）、音频和字幕文件。

技术栈与硬性约束：

- C# / .NET 10，三个正式工程加一个测试工程；`Directory.Build.props` 统一 `net10.0`、`Nullable`、`ImplicitUsings`、`LangVersion latest`、分析器 `AnalysisLevel latest` 和可空警告；**代码必须保持 0 警告、0 错误**。
- 桌面 UI：Avalonia 11.3（含 `Dock.Avalonia` 面板）+ `CommunityToolkit.Mvvm` + `NAudio`；图形/字体：`SkiaSharp`；本地识别：`Whisper.net` / `Whisper.net.Runtime` 1.9.1（Vulkan 原生库由 `Whisper.net.Runtime.Vulkan` 单独获取，不随发布包附带）。
- 界面支持中文和英文，**所有用户可见文案都走语言包**（`Loc.T(...)` 或 XAML 的 `DynamicResource`），禁止在视图/视图模型里硬编码文字。

## 目录职责

- `src/SubtitleStudio.App` — WinExe 桌面程序（输出 `SubtitleStudio.exe`）。`Views/` 窗口与面板，`ViewModels/` 含 partial 的 `AppState`（按功能拆成 `AppState.{Media,Audio,Recognition,Editing,Playback,Preview,Export,Project,Undo}.cs`）及 `TrackItem`、`CueItem`、`StyleViewModel` 等，`Controls/` 自绘时间轴，`Services/` 包含 `CliBridge`、`Loc`、`Shortcuts`、`FfmpegSetup`、`ModelDownloads`、`GpuHint` 等，`Assets/lang/{zh,en}.json` 是语言包。
- `src/SubtitleStudio.Cli` — 命令行程序（`SubtitleStudio.Cli`），支持设置操作、模型列表以及 `--input <wav> --model <bin> --asr-json <out>` 识别并输出机器可读的流式行协议（见下）。
- `src/SubtitleStudio.Core` — 与 UI 无关的核心：`Asr/`（provider 抽象、Whisper 本地识别、Vulkan 库定位、识别设置、幻觉过滤、标点、断句）、`Media/`（ffmpeg/ffprobe 调用、音频抽取、波形）、`Export/`（字幕/音频/视频导出）、`Subtitles/`、`Projects/`（工程文档与存储、识别断点）、`Models/`。
- `tests/SubtitleStudio.Tests` — 无第三方测试框架的控制台测试运行器，引用 Core/Cli/App；三个正式工程都通过 `InternalsVisibleTo` 向它开放内部类型。
- `tools/` — 开发辅助脚本与随仓库提供的自定义构建 ffmpeg/ffprobe（`tools/ffmpeg/bin/`）；`models/` 放本地模型（`*.bin` 不进版本库）；`dist/` 是打包产物（按 `-Mode` 生成 `SubtitleStudio` 全量自包含包或 `SubtitleStudio-slim` 框架依赖包）。

## 构建与运行

要求 Windows 10/11 x64 与 .NET 10 SDK。

- `./build.ps1`：restore 并 Debug 构建 App 与 CLI，产物在 `src/SubtitleStudio.App/bin/Debug/net10.0/SubtitleStudio.exe`。
- `./run.ps1 [文件]`：先构建再启动；带媒体文件路径时跳过项目管理器直接打开编辑窗口。
- 直接构建单个工程：`dotnet build src/SubtitleStudio.App -c Debug --no-restore`（CLI 同理）；Core 由它们引用。
- 在没有 `.tools` 的环境里也可直接用系统 dotnet；如果仓库上一级存在 `.tools`（内含 `dotnet` 与 `nuget-local`），`build.ps1`、`publish.ps1` 会自动改用它们并把临时/NuGet 目录收进去。

### 测试

- `dotnet run --project tests/SubtitleStudio.Tests` 运行自检测试（纯控制台运行器，无 xunit/NUnit）。
- 已知环境坑：在受限沙箱里 `dotnet restore` 可能失败（MSBuild 的 `_GenerateRestoreProjectPathWalk` 子任务失败且无诊断信息），或某些用例因写 `%LOCALAPPDATA%\SubtitleStudio\projects` 被拒而失败；把 `TMP`/`TEMP` 及 `SUBTITLESTUDIO_PROJECTS` 指到可写目录后再跑。`Cli.SettingsSetTeleAiKey` 会在测试内自行用临时 `SUBTITLESTUDIO_SETTINGS`。

### 端到端 / GUI 验证

- `tools/smoke.ps1`：编译后跑一遍 CLI 端到端（依赖仓库上一级的 `.tools\testclip.mp4` 和仓库内的 `models`）。
- `tools/make-sample.ps1`：用系统 SAPI 合成中文测试音频；`tools/ui-test.ps1` 用 Windows UI Automation 点击界面按钮并截图；`tools/shot-window.ps1` 按窗口截图；`tools/ui-probe.ps1` 是含本机绝对路径的旧探针脚本，按需修改。
- 正常启动后应只出现项目管理器，不应短暂闪出编辑主窗口；修改启动流程后请手动核对。

## 配置、数据与本地化

### 设置

`AsrSettingsStore.FilePath` 优先取环境变量 `SUBTITLESTUDIO_SETTINGS`（指向 `settings.json`）；否则按 `%LOCALAPPDATA%\SubtitleStudio` → `MyDocuments\SubtitleStudio` → `<exe目录>\config` → 临时目录 `subtitle-studio` 逐个做真实写入探测，选第一个可写目录。`Load` 也会读取任一候选目录里已有的副本，`Save` 写回 `FilePath`。配置损坏时回退默认设置，不能让程序起不来。

### 环境变量（代码中实际使用）

- `SUBTITLESTUDIO_SETTINGS`：`settings.json` 路径。
- `SUBTITLESTUDIO_PROJECTS`：工程目录（`ProjectStore.Root`），默认 `%LOCALAPPDATA%\SubtitleStudio\projects`。
- `SUBTITLESTUDIO_LANG`：启动语言；非空时跳过首次运行的语言选择。
- `SUBTITLESTUDIO_WHISPER_LIB`：Vulkan 原生库根目录（见下）。
- `SUBTITLESTUDIO_EXPORT_DIR`：强制指定导出目录。
- `SUBTITLESTUDIO_MODEL_MIRRORS`、`SUBTITLESTUDIO_RUNTIME_MIRRORS`：分号分隔的下载镜像。
- `SUBTITLESTUDIO_FFMPEG`、`SUBTITLESTUDIO_FFPROBE`：直接指定 ffmpeg/ffprobe 路径（`FfmpegTools.Locate` 读取 `SUBTITLESTUDIO_<NAME>`）。

### 目录与文件

- 模型：`ModelCatalog.DefaultModelDirectory` 从程序目录向上最多 6 层找含 `*.bin` 的 `models`；找不到时若 exe 同级目录可写就用 `<exe目录>\models`，否则 `%LOCALAPPDATA%\SubtitleStudio\models`。
- 工程：`ProjectStore.Root` 顶层只枚举 `*.ssproj`（坏文件跳过，按 `SavedAt` 倒序）；`ProjectStore.Delete(id)` 会同步删除该工程的识别断点。
- 识别断点：`RecognitionCheckpointStore` 存到 `ProjectStore.Root\.checkpoints\<key>.json`（`Dictionary<int, RecognitionCheckpoint>`，先写 `.tmp` 再 `File.Move` 覆盖）。
- Vulkan 原生库：根目录 `WhisperRuntimeInfo.InstallDirectory` 默认 `%LOCALAPPDATA%\SubtitleStudio\whisper\vulkan` 或 `SUBTITLESTUDIO_WHISPER_LIB`；实际文件放在 `<根>\runtimes\vulkan\win-x64`（`whisper.dll`、`ggml-vulkan-whisper.dll` 等 5 个 dll），由 `WhisperRuntimeInfo.VulkanRuntimeDirectory` / `RuntimeDirectory(root)` 计算。`Scan` 会把旧版平铺在根目录的 `*.dll` 迁移进 `runtimes\vulkan\win-x64`；发布包不包含这些库，应用运行时按需下载。
- 语言包：`src/SubtitleStudio.App/Assets/lang/zh.json` 和 `en.json` 结构为 `{"code","name","strings":{...}}`，两份的 `strings` 键集合必须完全一致（可以写脚本比较 `set(zh["strings"]) == set(en["strings"])`）。

## 关键实现约定

### 启动流程（防闪窗）

`App.axaml.cs` 正常启动时**不**预先设置 `desktop.MainWindow`，而是在 `base.OnFrameworkInitializationCompleted()` 之后调用 `StartWithoutProjectAsync()`：首次运行用独立窗口 `LanguagePickerWindow.PickAsync()` 选语言；随后循环 `ProjectManagerWindow.RunAsync()`，用户选了工程才把编辑窗口设为 `desktop.MainWindow` 并 `Show()`/`Activate()`；失败或取消时带着提示回项目管理器并 `Hide()`；从管理器新建/打开成功后若 `choice.MediaPath` 非空则 `LoadMediaAsync(droppedPath)` 直接抽音轨。关闭管理器会 `AllowCloseNow()`、`Close()` 并 `desktop.Shutdown()`。命令行带文件（`window.StartupFile != null`）时直接显示编辑窗口，并订阅 `ReturnToManager`（`WaitAbortCleanupAsync` → `AllowCloseNow` → `Close`）。

### 音频提取

- 识别用临时 wav 固定为 16kHz 单声道 pcm_s16le（`AudioExtractor.SampleRate = 16000`）。
- 开启降噪时滤镜链为 `aresample=16000:out_chlayout=mono:rematrix_maxval=1.0,highpass=f=80,afftdn=nf=-25`：先下混到 16k 单声道再降噪；`rematrix_maxval=1.0` 必须保留以维持旧下混增益（否则立体声会被放大 3dB 并可能削波）。
- 音频/叠加视频导出直接从原始素材按 `-map` 导出，不经过 16k 临时 wav；不要为了识别性能去改导出链路。
- 多音轨预抽 wav 串行进行（`_audioGate`），导入时同时在后台生成波形。
- 随仓库/发行包提供的 ffmpeg 是精简构建：没有 `lavfi`、没有 raw demuxer、没有 `pan` 滤镜，有 `volume`；`aresample` 支持 `out_chlayout`/`rematrix_maxval`。新增滤镜用法前先确认该构建支持。

### 流式识别与断点

- App 本地识别经 `CliBridge.TranscribeAsync` 启动 `SubtitleStudio.Cli.exe`，参数为 `--input`、`--model`、`--asr-json`、`--lang`、`--threads`、`--gpu`。CLI 的 stdout 行协议：`PROGRESS {fraction:0.000}`、`SEG {start:0.000} {end:0.000} {base64(UTF8 text)}`、`DONE {count}`，最终结果另写 `--asr-json` 文件。修改协议时两侧（`CliRunner` 与 `CliBridge.TryParseSegment`）必须同步。
- `WhisperLocalProvider` 的 5 参重载（带 `Action<AsrSegment>? onSegment`）在 `onSegment != null` 时走 `TranscribeChunkedAsync`：以约 15 秒为目标切片，在目标前后 1.5 秒内找最安静的 20ms 窗口切（`PlanChunks`/`FindQuietCut`，最小片长 5 秒），复用同一个 `WhisperFactory`，每片按上下文提示重建 processor，逐片识别并给时间戳加片偏移。上下文提示取上一片末尾最多 24 个字（`BuildChunkPrompt`）；片结果先缓冲，若时间戳超出本片范围 0.5 秒以上（模型在片尾循环的迹象）就去掉上下文重试一次，仍越界则夹回本片范围。4 参整段接口保持原有行为。
- VAD 分片时每片的时间偏移为 `timeOffset + region.StartSeconds`；远程 TeleAi / SiliconFlow / Custom 在拿到结果后用 `EmitSegments` 逐段推送。
- 字幕后处理固定为 `HallucinationFilter.Apply` → `PunctuationRestorer.Restore` → `CueSegmenter.Segment(..., Style.MaxCharsPerLine)`（`AppState.Recognition.cs` 的 `BuildCuesFromRaw`）。实时段由识别回调放进待处理队列，后台 worker 批量追加、写断点并重建字幕，再通过 `Dispatcher.UIThread.Post` 把结果交给 UI 线程；UI 线程只做尾部 diff（`ApplyLiveTrackCues`），不逐段重写断点或全量重建字幕，最终结果仍由 `FinishCheckpoint` 完整写一次。
- 断点 key：`ModelKeyFor` 对本地模型是 `local:<文件名>:<字节数>`；自定义 provider 是 `custom:<Id>:<BaseUrl>:<Model>`（无则 `custom:none`）；SiliconFlow 是 `siliconflow:<BaseUrl>:<Model>`；TeleAi 是 `teleai:<BaseUrl>`；其他后端用后端名。`MediaKeyFor` 是路径 + 长度 + 修改时间。`CheckpointKey` 有工程时是 `project-<过滤后的 id>`，否则 `media-<小写路径 SHA256 前 24 位 hex>`，再否则 `unknown`。
- 恢复条件：`Complete == false && ModelKey == modelKey && MediaKey == mediaKey && Segments.Count > 0`；`resumeAt = ResumeSeconds` 并夹到 `duration - 0.05`（小于 0.05 按 0）；`CreateRemainderWav` 切掉之前音频后继续，并给新区段加 `timeOffset = resumeAt`。模型/素材不同或上次已完成时新建断点并用 `BeginTrackCues` 清空该轨字幕从头开始。取消或失败保留未完成断点；抽音轨成功之后才重置断点/字幕，以免抽音轨失败毁掉上一次结果。多轨续跑时，`resumingRun` 中已完成的轨用 `RestoreCompletedTrack` 跳过；全部完成后再点“重新识别”会全部从头。

## 版本与发布

- 版本号来源是 `src/Directory.Build.props` 的 `<Version>`（当前 `1.1.6`）。改版本时要同步：`installer.iss` 的 `#define AppVersion`（及首部注释里的版本）、`msix/AppxManifest.xml` 的 `Version`（`x.y.z.0`）；`installer.ps1` 从 props 自动读版本，`installer.iss` 会把 `-dev` 去掉用于 `VersionInfoVersion`。
- `publish.ps1 [-Mode slim] [-Zip] [-NoModel]`：发布 App 与 CLI 到 `dist\SubtitleStudio`（full，自包含）或 `dist\SubtitleStudio-slim`（slim，需要 .NET 10 Desktop Runtime）；复制 `tools\ffmpeg\bin`（去掉 ffplay）和根目录 `models\ggml-*.bin`（除非 `-NoModel`），清理 `config/`、日志、非 win-x64 的 runtimes、调试文件和其他 Avalonia 后端，并设置可执行文件完整性；`-Zip` 生成带版本号的 `dist\SubtitleStudio-{Mode}-<ver>.zip`（发布目录保留给 `installer.ps1` / MSIX 使用）。
- `installer.ps1 [-Mode slim] [-IsccPath]`：需要 Inno Setup 6.5+；`installer.iss` 安装是按用户安装、可免管理员权限；产物 `dist\SubtitleStudio-Setup-<ver>.exe` 或 `dist\SubtitleStudio-Slim-Setup-<ver>.exe`；成功后会删除对应的 `dist\SubtitleStudio[-slim]` 发布目录，并按 `dist\` 下现有产物重算 `SHA256SUMS.txt`（因此 `installer.ps1` 应排在 `publish.ps1` 与 MSIX 之后，重复编译安装包前需重新运行 `publish.ps1`）。
- `msix/make-msix.ps1`：从 `dist\SubtitleStudio` 打 MSIX（需 `tools\sdkbt\x64\makeappx.exe`，可用 `-Pfxcert`/`-PfxPassword` 自签名），版本取自 `msix/AppxManifest.xml`，详见 `msix/README-MSIX.md`。
- 发布产物不含 README、Vulkan 库与用户配置；README 只随源码包。

## 修改与提交前检查

- 保持改动聚焦，不要顺手重构无关文件；不要把 `bin/`、`obj/`、`dist/`、`.tmp/`、`models/*.bin`、`tools/sdkbt/`、`config/`、`*.log` 提交进去（见 `.gitignore`）。
- 仓库同时存在 LF 与 CRLF 文件，编辑时保留原文件的行尾；用会重写文件内容的工具后检查 diff，必要时修正行尾。
- PowerShell 脚本（`*.ps1`）必须保留 UTF-8 BOM（文件开头 EF BB BF）：Windows PowerShell 5.1 在没有 BOM 时会按系统 ANSI 代码页（GBK）解码，UTF-8 中文注释会变成乱码并导致语法错误。修改或新增 `.ps1` 时保持/补上 BOM，不要用会去掉 BOM 的方式重写。
- 改界面前先查语言包键，zh/en 两份同步增删；不硬编码文案。
- 提交前至少做到：`dotnet build` App 与 CLI 均 0 警告 0 错误；如涉及启动/界面，实际启动核对无崩溃且没有多余的启动闪窗；检查 `git status --short` 只包含预期文件；`git diff --check` 不报新增的空白错误（仅行尾差异除外）。
