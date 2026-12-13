using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using SubtitleStudio.App.Services;
using SubtitleStudio.App.ViewModels;
using SubtitleStudio.Core.Asr;

namespace SubtitleStudio.App.Views;

public partial class MainWindow : Window
{
    /// <summary>上次正常（非最大化）状态下的位置与尺寸，最大化关窗时记的是这套。</summary>
    private PixelPoint? _lastNormalPos;
    private Size? _lastNormalSize;

    /// <summary>构造时还原到了上次的位置就不再做小屏收缩，否则互相打架。</summary>
    private bool _placementRestored;

    /// <summary>语言下拉里「更多语言…」这条的哨兵代码。</summary>
    private const string MoreLanguages = "__more__";

    /// <summary>重建下拉时屏蔽 SelectionChanged，避免自我触发。</summary>
    private bool _languageSyncing;

    /// <summary>托盘图标（第一次缩托盘时才建出来），有素材且正在忙时关窗就缩到这里。</summary>
    private TrayIcon? _tray;

    /// <summary>托盘菜单里的「关闭」是真的退出，不再被「缩托盘」拦一次。</summary>
    /// <summary>已经问过「要不要保存」了，重入时不再弹。</summary>
    private bool _closeConfirmed;

    /// <summary>保存确认框正开着，别被第二次关窗请求再弹一遍。</summary>
    private bool _prompting;

    /// <summary>OnOpened 每次 Show() 都会再触发，一次性初始化逻辑只跑一次。</summary>
    private bool _openedOnce;

    /// <summary>编辑窗口要交回项目管理器了；App 负责弹管理器、再决定打开哪个工程。</summary>
    public event EventHandler? ReturnToManager;

    public MainWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        DragDrop.SetAllowDrop(this, true);

        // 语言一变就刷新下拉项（XAML 文案由 Loc 的 DynamicResource 自己更新）
        Loc.Changed += BuildLanguageBox;
        Loc.Changed += RefreshTrayText;
        Closed += (_, _) =>
        {
            Loc.Changed -= BuildLanguageBox;
            Loc.Changed -= RefreshTrayText;
        };
        BuildLanguageBox();

        // 校对快捷键走隧道阶段：面板里的按钮/列表不会先吃掉空格和方向键
        AddHandler(KeyDownEvent, OnShortcutKeyDown, RoutingStrategies.Tunnel);

        try
        {
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://SubtitleStudio/Assets/icon.png")));
        }
        catch
        {
            // 图标不是关键路径，缺了不影响使用
        }

        // 窗口显示前还原上次的位置（读的是磁盘设置，和 AppState 那份内容一致）
        RestorePlacement(AsrSettingsStore.Load());

        // 最大化时 Bounds/Position 报的是铺满屏的值，要单独记还原前的正常尺寸
        PositionChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal)
                _lastNormalPos = e.Point;
        };
        SizeChanged += (_, e) =>
        {
            if (WindowState == WindowState.Normal)
                _lastNormalSize = e.NewSize;
        };
    }

    /// <summary>启动参数里的媒体文件，OnOpened 时自动载入。</summary>
    public string? StartupFile { get; set; }

    private AppState? State => DataContext as AppState;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (_openedOnce)
            return;
        _openedOnce = true;

        if (!_placementRestored)
            FitToScreen();

        if (State is not { } state)
            return;

        state.PickMediaFile = PickMediaAsync;
        state.PickFolder = PickFolderAsync;
        state.RevealPath = RevealAsync;
        state.RequestCredentialAsync = backend => SettingsPrompt.EnsureAsync(this, state, backend);
        state.RequestFfmpegAsync = () => FfmpegSetup.PromptAsync(this);

        DockChrome.StartCleanup(this);
        state.Initialize();
        ReportLanguagePackProblems(state);

        if (!string.IsNullOrWhiteSpace(StartupFile))
            UiActions.SafeRun(Loc.T("Error.OpenFile"), () => state.LoadMediaAsync(StartupFile), state);
    }

    /// <summary>当前语言包缺文案时在状态栏提一句，别让用户以为界面坏了一半。</summary>
    private static void ReportLanguagePackProblems(AppState state)
    {
        // 检查的是当前界面语言这一包，而不是系统语言：用户可能手动选了别的包
        var missing = Loc.MissingKeys(Loc.Current);
        if (missing.Count == 0)
            return;

        var message = Loc.T("Status.LangPackMissing", Loc.NameOf(Loc.Current), missing.Count);
        if (missing.Count > 40)
            state.ReportError(message + ": " + string.Join(", ", missing.Take(6)) + " …");
        else
            state.Status = message;
    }

    /// <summary>用可用语言重建底栏下拉，末尾附加「更多语言…」。</summary>
    private void BuildLanguageBox()
    {
        _languageSyncing = true;
        try
        {
            var choices = new List<LanguageChoice>
            {
                new(Loc.SystemLanguage, Loc.T("Language.System")),
            };
            choices.AddRange(Loc.Available.Select(l => new LanguageChoice(l.Code, l.Name)));
            choices.Add(new LanguageChoice(MoreLanguages, Loc.T("Language.More")));

            LanguageBox.ItemsSource = choices;

            // 记忆里存的是「system」就选跟随系统，否则选当前语言
            var stored = State?.Settings.Language ?? AsrSettingsStore.Load().Language;
            var selected = string.Equals(stored, Loc.SystemLanguage, StringComparison.OrdinalIgnoreCase)
                ? Loc.SystemLanguage
                : Loc.Current;
            LanguageBox.SelectedItem = choices.FirstOrDefault(c => c.Code == selected)
                ?? choices.FirstOrDefault(c => c.Code == Loc.Current)
                ?? choices[0];
        }
        finally
        {
            _languageSyncing = false;
        }
    }

    /// <summary>底栏语言下拉：直接切语言；选「更多语言…」则打开平铺选择窗（首次使用也是它）。</summary>
    private async void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_languageSyncing || LanguageBox.SelectedItem is not LanguageChoice choice)
            return;

        if (choice.Code != MoreLanguages)
        {
            // 等下拉收起、事件走完再换语言（换语言会重建下拉项）
            Avalonia.Threading.Dispatcher.UIThread.Post(() => State?.SetLanguage(choice.Code));
            return;
        }

        BuildLanguageBox();
        var code = await LanguagePickerWindow.PickAsync(this);
        if (!string.IsNullOrWhiteSpace(code))
            State?.SetLanguage(code);
    }

    /// <summary>关窗时把位置写进设置（最大化时记还原前的位置），下次启动原样恢复；停靠布局也一并存盘。</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 真正退出（管理器关掉 / 启动失败）：先把窗口位置、布局存好，再停后台任务收摊
        if (_closeConfirmed)
        {
            if (State is { } exiting)
            {
                var maximized = WindowState == WindowState.Maximized;
                var pos = maximized ? _lastNormalPos ?? Position : Position;
                var size = maximized ? _lastNormalSize ?? new Size(Width, Height) : new Size(Width, Height);
                exiting.SaveWindowPlacement(pos.X, pos.Y, size.Width, size.Height, maximized);
                Docking.DockLayoutStore.Save(exiting.Layout);

                // 真退出时立刻收摊：停识别、停播放、删掉预抽的音轨缓存，
                // 不留后台任务，也不在素材旁边留临时 wav。
                exiting.CancelRecognition();
                exiting.StopPlayback();
                exiting.CleanupTemporaryAudio();
                exiting.DisposePreview();
            }

            base.OnClosing(e);
            return;
        }

        // 有任务在跑（载入/识别/预抽/导出/单轨音频）时不退出，缩到托盘继续跑，
        // 免得用户手滑关窗把跑了一半的活白扔；托盘右键「关闭」才会立刻停任务并回管理器
        if (State is { HasRunningTasks: true })
        {
            e.Cancel = true;
            MinimizeToTray();
            return;
        }

        // 编辑窗口从不直接关掉：问完要不要保存，就把窗口交回项目管理器
        e.Cancel = true;

        // 从托盘退出时窗口是藏着的：先亮出来，确认框才不会挂在看不见的 owner 上
        if (!IsVisible)
            RestoreFromTray();

        PromptSaveAndReturn();
    }

    /// <summary>
    /// 关编辑窗口前问一句要不要保存：存好（或明确不存）就藏起窗口、回到项目管理器；
    /// 选取消或存盘失败就留在窗口里继续编辑。
    /// </summary>
    private async void PromptSaveAndReturn()
    {
        if (_prompting)
            return;

        _prompting = true;
        try
        {
            // 空工程（还没导入素材）不弹保存：直接回管理器；有素材且改过才问
            if (State is { IsProjectDirty: true, Media: not null } state)
            {
                var choice = await SavePromptWindow.AskAsync(this, state.ProjectName);
                switch (choice)
                {
                    case SavePromptChoice.Save:
                        // 存盘失败（比如没权限）就别关，让用户看到错误提示
                        if (!state.SaveProject())
                            return;
                        break;
                    case SavePromptChoice.DontSave:
                        break;
                    default:
                        return;
                }
            }

            // 回管理器前先把预览声音停掉：窗口藏起来后音频设备还在放，看起来像软件没关
            State?.StopPlayback();

            Hide();
            ReturnToManager?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _prompting = false;
        }
    }

    /// <summary>真正退出：下一次 Close 不再被拦，也不再回项目管理器。</summary>
    public void AllowCloseNow() => _closeConfirmed = true;

    /// <summary>缩到托盘：任务继续在后台跑，托盘右键可回到窗口或退出。</summary>
    private void MinimizeToTray()
    {
        var tray = EnsureTray();
        tray.IsVisible = true;
        Hide();
    }

    /// <summary>从托盘回到窗口；托盘图标同时收起，避免两个入口抢焦点。</summary>
    private void RestoreFromTray()
    {
        Show();

        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();

        if (_tray is { } tray)
            tray.IsVisible = false;
    }

    /// <summary>托盘菜单「关闭」：取消所有后台任务、稍后清掉临时缓存，然后回项目管理器。</summary>
    private async void ExitFromTray()
    {
        if (_tray is { } tray)
            tray.IsVisible = false;

        var cleanup = Task.CompletedTask;
        if (State is { } state)
        {
            // 取消是同步的（ffmpeg 立刻被杀）；文件句柄要等任务退出才放开，删文件交给后台重试
            cleanup = state.AbortRunningTasksAsync();

            var maximized = WindowState == WindowState.Maximized;
            var pos = maximized ? _lastNormalPos ?? Position : Position;
            var size = maximized ? _lastNormalSize ?? new Size(Width, Height) : new Size(Width, Height);
            state.SaveWindowPlacement(pos.X, pos.Y, size.Width, size.Height, maximized);
            Docking.DockLayoutStore.Save(state.Layout);
        }

        Hide();
        ReturnToManager?.Invoke(this, EventArgs.Empty);

        try
        {
            await cleanup;
        }
        catch
        {
            // 实在删不掉也没关系：下次启动的临时目录清理会按天回收
        }
    }

    /// <summary>建托盘图标（只建一次）；图标沿用窗口的那张 png，取不到也不影响使用。</summary>
    private TrayIcon EnsureTray()
    {
        if (_tray is { } existing)
            return existing;

        var tray = new TrayIcon
        {
            ToolTipText = Loc.T("Tray.Tooltip"),
            IsVisible = false,
        };

        try
        {
            tray.Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(
                new Uri("avares://SubtitleStudio/Assets/icon.png")));
        }
        catch
        {
            // 没拿到图标也能用，只是托盘里显示默认图标
        }

        // 左键单击托盘图标直接回到窗口
        tray.Clicked += (_, _) => RestoreFromTray();

        _tray = tray;
        TrayIcon.SetIcons(Application.Current!, new TrayIcons { tray });
        RefreshTrayText();
        return tray;
    }

    /// <summary>重建托盘菜单文案；语言切换后调用，菜单项和提示语都跟着换。</summary>
    private void RefreshTrayText()
    {
        if (_tray is not { } tray)
            return;

        tray.ToolTipText = Loc.T("Tray.Tooltip");

        var menu = new NativeMenu();
        menu.Add(TrayItem("Tray.OpenFile", OnTrayOpenFile));
        menu.Add(TrayItem("Tray.StartRecognition", OnTrayStartRecognition));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(TrayItem("Tray.Close", ExitFromTray));
        tray.Menu = menu;
    }

    private static NativeMenuItem TrayItem(string key, Action action)
    {
        var item = new NativeMenuItem(Loc.T(key));
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>托盘「打开文件」：先回到窗口，再走和工具栏一样的选文件流程。</summary>
    private void OnTrayOpenFile()
    {
        RestoreFromTray();

        if (State is { } state)
            UiActions.SafeRun(Loc.T("Error.OpenFile"), state.OpenFileAsync, state);
    }

    /// <summary>托盘「开始识别」：回到窗口并启动识别（已在忙时由 AppState 自己忽略）。</summary>
    private void OnTrayStartRecognition()
    {
        RestoreFromTray();

        if (State is { } state)
            UiActions.SafeRun(Loc.T("Error.Recognition"), state.RunRecognitionAsync, state);
    }

    /// <summary>底栏「重置布局」：四个面板回到默认排布。</summary>
    private void OnResetLayoutClick(object? sender, RoutedEventArgs e) => State?.ResetLayout();


    /// <summary>
    /// 还原上次的窗口位置。屏幕环境可能变了（拔副屏、改分辨率、DPI 变化），
    /// 所以尺寸先夹到当前工作区，再校验窗口在任意屏幕上还有足够的可见面积，不够就放弃还原。
    /// </summary>
    private void RestorePlacement(AsrSettings settings)
    {
        if (settings.WindowX is not { } x || settings.WindowY is not { } y
            || settings.WindowWidth <= 0 || settings.WindowHeight <= 0)
            return;

        var pos = new PixelPoint(x, y);
        var screen = Screens.ScreenFromPoint(pos) ?? Screens.Primary;
        var scale = screen is null || screen.Scaling <= 0 ? 1.0 : screen.Scaling;

        // 尺寸按 DIP 存，夹到目标屏的工作区（屏幕变小也能完整放下）
        var w = settings.WindowWidth;
        var h = settings.WindowHeight;
        if (screen is not null)
        {
            w = Math.Min(w, screen.WorkingArea.Width / scale - 40);
            h = Math.Min(h, screen.WorkingArea.Height / scale - 80);
        }

        // 可见性校验按像素算：至少露出 160px 宽、48px 高（够到标题栏就能拖回来）
        var rectPx = new PixelRect(pos, new PixelSize((int)(w * scale), (int)(h * scale)));
        var visible = Screens.All.Count == 0 || Screens.All.Any(sc =>
        {
            var inter = sc.WorkingArea.Intersect(rectPx);
            return inter.Width >= 160 && inter.Height >= 48;
        });
        if (!visible)
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = w;
        Height = h;
        Position = pos;
        _lastNormalPos = pos;
        _lastNormalSize = new Size(w, h);
        if (settings.WindowMaximized)
            WindowState = WindowState.Maximized;
        _placementRestored = true;
    }

    /// <summary>小屏（1366×768、1536×864）上默认尺寸会超出工作区，按屏幕收缩。</summary>
    private void FitToScreen()
    {
        if (Screens.Primary is not { } screen)
            return;

        var area = screen.WorkingArea;
        var scale = RenderScaling <= 0 ? 1.0 : RenderScaling;

        // 留出标题栏和任务栏的余量
        var maxWidth = area.Width / scale - 40;
        var maxHeight = area.Height / scale - 80;

        if (Width > maxWidth)
            Width = maxWidth;
        if (Height > maxHeight)
            Height = maxHeight;
    }

    /// <summary>只接受文件拖入，路径与扩展名交给媒体加载流程判断。</summary>
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    /// <summary>拖入媒体后直接加载并抽音轨；识别仍要用户手动开始。</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path) && State is { } state)
            UiActions.SafeRun(Loc.T("Error.OpenFile"), () => state.LoadMediaAsync(path), state);
    }

    /// <summary>点错误提示：把完整错误复制到剪贴板。</summary>
    private async void OnErrorClick(object? sender, PointerPressedEventArgs e)
    {
        if (State is not { Error: { Length: > 0 } error } state)
            return;

        try
        {
            if (GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(error);
                state.BusyText = Loc.T("Status.ErrorCopied");
            }
        }
        catch
        {
            // 剪贴板拿不到就算了
        }
    }

    /// <summary>权限类错误：以管理员身份重新启动自己。</summary>
    private void OnElevateClick(object? sender, RoutedEventArgs e)
    {
        var state = State;
        if (state is null || !OperatingSystem.IsWindows())
            return;

        if (Elevation.IsElevated)
        {
            state.Status = Loc.T("Status.AlreadyAdmin");
            return;
        }

        var args = state.Media?.Path is { Length: > 0 } path ? new[] { path } : Array.Empty<string>();
        if (Elevation.RelaunchElevated(args))
        {
            state.Status = Loc.T("Status.Elevated");
            // 新的 OnClosing 一律取消关闭并回管理器，提权重启必须显式放行，否则会留一个原实例
            AllowCloseNow();
            Close();
        }
        else
        {
            state.Status = Loc.T("Status.ElevationCancelled");
        }
    }
}

/// <summary>底栏语言下拉的一项：Code 为 <c>__more__</c> 时表示「更多语言…」。</summary>
public sealed record LanguageChoice(string Code, string Name);
