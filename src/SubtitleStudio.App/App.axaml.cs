using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SubtitleStudio.App.Services;
using SubtitleStudio.App.ViewModels;
using SubtitleStudio.App.Views;
using SubtitleStudio.Core.Asr;

namespace SubtitleStudio.App;

/// <summary>应用启动装配：装载主题、接管未捕获异常、准备字体与语言，再创建主窗口。</summary>
public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        CrashReporter.Install();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 用户导入的字体按文件加载，不进系统字体库
            SubtitleStudio.Core.Export.SubtitleLayerRenderer.FontFileResolver = FontInstaller.Resolve;

            // 语言要在建窗口前定下来：XAML 里的 DynamicResource 第一次就能取到正确文案
            var settings = AsrSettingsStore.Load();
            Loc.Load();

            var envLanguage = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_LANG");
            Loc.Use(string.IsNullOrWhiteSpace(envLanguage) ? settings.Language : envLanguage);

            // 从没选过语言（也没被环境变量指定）→ 首次启动弹平铺选择窗
            var firstRun = string.IsNullOrWhiteSpace(envLanguage) && string.IsNullOrWhiteSpace(settings.Language);

            var state = new AppState();
            var window = new MainWindow { DataContext = state };
            // 命令行带文件参数时直接打开（便于"右键 → 打开方式"或自动化验证）
            var startupFile = desktop.Args?.FirstOrDefault(a => !a.StartsWith("-", StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(startupFile) && File.Exists(startupFile))
                window.StartupFile = Path.GetFullPath(startupFile);
            // 命令行直接带了文件（右键打开或自动化验证）就跳过项目管理器：
            // 这一路没有管理器循环，关窗时等托盘清理完再收尾退出
            if (window.StartupFile is not null)
            {
                window.ReturnToManager += async (_, _) =>
                {
                    await state.WaitAbortCleanupAsync();
                    window.AllowCloseNow();
                    window.Close();
                };
                desktop.MainWindow = window;
                base.OnFrameworkInitializationCompleted();
                return;
            }

            // 不预先把编辑窗口设成 MainWindow：Avalonia 启动时会直接把 MainWindow 显示出来，
            // 那一瞬间就是开机先闪一下编辑窗口。等用户真的选了工程，再交给 lifetime 并显示。
            base.OnFrameworkInitializationCompleted();
            _ = StartWithoutProjectAsync();

            // 启动流程：先选语言（首次），再进项目管理器循环；直到用户关掉管理器才退出。
            async Task StartWithoutProjectAsync()
            {
                // 第一次启动先选语言，选完再进项目管理器。此时主窗口还没有露面，用独立的选择窗。
                if (firstRun)
                {
                    var code = await LanguagePickerWindow.PickAsync();
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        state.SetLanguage(code);
                    }
                    else
                    {
                        // 直接关掉也算选过了：记下当前（跟随系统）的语言，下次不再弹
                        state.PersistLanguage();
                    }
                }

                // 编辑窗口关掉后回管理器，直到用户把管理器关掉才真的退出
                TaskCompletionSource? returnWaiter = null;
                window.ReturnToManager += (_, _) => returnWaiter?.TrySetResult();
                var ffmpegChecked = false;

                while (true)
                {
                    var choice = await ProjectManagerWindow.RunAsync();
                    if (choice is null || choice.Action == ProjectManagerAction.None)
                    {
                        // 项目管理器直接被关掉 = 退出软件
                        window.AllowCloseNow();
                        window.Close();
                        desktop.Shutdown();
                        return;
                    }

                    // 先建 waiter 再亮窗口：载入期间用户点 X 会立刻发 ReturnToManager，
                    // waiter 晚建的话这一次事件会被 ?. 吞掉，循环就永远等下去了
                    var waiter = new TaskCompletionSource();
                    returnWaiter = waiter;

                    // 先亮出主窗口：大素材抽音轨要好几秒，别让人以为软件闪退了
                    desktop.MainWindow = window;
                    window.Show();
                    window.Activate();

                    if (!ffmpegChecked)
                    {
                        ffmpegChecked = true;
                        if (!Core.Media.FfmpegTools.Available && !await FfmpegSetup.PromptAsync(window))
                            state.Status = Loc.T("Status.FfmpegMissing");
                    }

                    var switched = true;
                    try
                    {
                        if (choice.Action == ProjectManagerAction.New && !string.IsNullOrWhiteSpace(choice.Name))
                            switched = await state.StartNewProjectAsync(choice.Name, choice.Id);
                        else if (choice.Action == ProjectManagerAction.Open && !string.IsNullOrWhiteSpace(choice.Id))
                            switched = await state.OpenProjectAsync(choice.Id);
                    }
                    catch (Exception ex)
                    {
                        // 工程读坏了也别停在半截状态：回管理器并带出错误提示
                        switched = false;
                        state.ReportError(Loc.T("Project.LoadFailed") + " " + ex.Message);
                    }

                    if (!switched)
                    {
                        // 后台任务没停下来：退回管理器，并把这句原因带到管理器上显示
                        // 读工程失败这类是 ReportError（只写 Error 不写 Status），优先把真正的错误带过去，
                        // 否则管理器顶部会显示上一次的「就绪 / 已保存」，用户看不到原因
                        ProjectManagerWindow.PendingNotice = string.IsNullOrWhiteSpace(state.ErrorText) ? state.Status : state.ErrorText;
                        returnWaiter = null;
                        window.Hide();
                        continue;
                    }

                    // 从管理器拖进来的文件：工程建好后直接载入素材，导入时就会开始抽音轨
                    if (choice.MediaPath is { Length: > 0 } droppedPath)
                        await state.LoadMediaAsync(droppedPath);

                    // 等用户关掉这个工程（关闭时先问保存，确认后再发 ReturnToManager）；
                    // 载入期间就关掉的话 waiter 已经完成，这里不会阻塞
                    await waiter.Task;
                    returnWaiter = null;
                    window.Hide();
                }
            }

            return;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
