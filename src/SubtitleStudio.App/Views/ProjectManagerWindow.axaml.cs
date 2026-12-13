using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Projects;

namespace SubtitleStudio.App.Views;

/// <summary>项目管理器给出的选择。</summary>
public enum ProjectManagerAction
{
    None,
    New,
    Open
}

/// <summary>新建 / 打开哪个工程；Id 为空时表示还没存过。</summary>
public sealed record ProjectManagerResult(ProjectManagerAction Action, string? Id, string? Name);

/// <summary>
/// 项目管理器：列出本机保存过的工程。双击打开，右键重命名 / 删除，
/// 列表里的「新建项目」按钮直接新建。启动时自动弹出；直接关掉窗口就退出软件。
/// </summary>
public partial class ProjectManagerWindow : Window
{
    /// <summary>切换被拒时给用户看的提示，显示一次就清掉。</summary>
    public static string? PendingNotice { get; set; }

    public ProjectManagerWindow()
    {
        InitializeComponent();
        Reload();
        if (string.IsNullOrWhiteSpace(PendingNotice))
            NoticeText.IsVisible = false;
        else
        {
            NoticeText.Text = PendingNotice;
            PendingNotice = null;
        }


        if (ProjectList.ContextMenu is { } menu)
            menu.Opening += OnListMenuOpening;

        // 列表项自己会吃掉 PointerPressed（选中/聚焦），冒泡到 ListBox 的处理器收不到；
        // 用隧道阶段 + handledEventsToo 才能知道这次按下到底落在工程项上还是空白处。
        ProjectList.AddHandler(InputElement.PointerPressedEvent, OnListPointerPressed,
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>启动时单独显示（不挂在还没露面的主窗口上）；返回 null 表示用户直接关掉了窗口。</summary>
    public static async Task<ProjectManagerResult?> RunAsync()
    {
        var window = new ProjectManagerWindow();
        var closed = new TaskCompletionSource<ProjectManagerResult?>();
        window.Closed += (_, _) => closed.TrySetResult(window._result);
        window.Show();
        return await closed.Task;
    }

    /// <summary>用户选了什么；直接点关闭就是 null。</summary>
    private ProjectManagerResult? _result;

    /// <summary>记下选择再关窗。Close(object) 只对模态窗口有效，这里自己存结果。</summary>
    private void Finish(ProjectManagerResult? result)
    {
        _result = result;
        Close();
    }

    private ProjectEntry? Selected => ProjectList.SelectedItem as ProjectEntry;

    private void Reload()
    {
        var entries = ProjectStore.List();
        ProjectList.ItemsSource = entries;
        EmptyHint.IsVisible = entries.Count == 0;
    }

    /// <summary>这次按下是不是落在某个工程项上；落在空白处时不能动上一次的选择。</summary>
    private bool _pointerOnItem;

    /// <summary>按在工程项上就选中它；按在空白处顺势清掉选择，免得右键误作用上一项。</summary>
    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var item = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>();
        _pointerOnItem = item is not null;

        if (item is null)
        {
            ProjectList.SelectedItem = null;
            return;
        }

        if (e.GetCurrentPoint(ProjectList).Properties.IsRightButtonPressed)
            ProjectList.SelectedItem = item.DataContext;
    }

    /// <summary>空白处右键：菜单不弹，避免「删除」删掉的是上一次选中的工程。</summary>
    private void OnListMenuOpening(object? sender, CancelEventArgs e)
    {
        if (!_pointerOnItem)
            e.Cancel = true;
    }

    /// <summary>双击必须落在工程项上；双击空白不该打开任何工程。</summary>
    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>() is not { } item)
            return;

        ProjectList.SelectedItem = item.DataContext;
        OpenSelected();
    }

    private void OpenSelected()
    {
        if (Selected is { } entry)
            Finish(new ProjectManagerResult(ProjectManagerAction.Open, entry.Id, entry.Name));
    }

    private async void OnNewItemClick(object? sender, RoutedEventArgs e)
    {
        var name = await NamePromptWindow.AskAsync(this, Loc.T("Project.New"), Loc.T("Project.Name"), Loc.T("Project.Untitled"));
        if (string.IsNullOrWhiteSpace(name))
            return;

        // 这里只把名字带回去：工程文件等主线程过了「后台任务是否停稳」的守卫再写，
        // 否则切换被拒时会留下一个没人用的空工程
        Finish(new ProjectManagerResult(ProjectManagerAction.New, null, name.Trim()));
    }

    private async void OnMenuRename(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry)
            return;

        var name = await NamePromptWindow.AskAsync(this, Loc.T("Project.Rename"), Loc.T("Project.Name"), entry.Name);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var document = ProjectStore.Load(entry.Id);
        if (document is null)
            return;

        document.Name = name.Trim();
        ProjectStore.Save(entry.Id, document);
        Reload();
    }

    private async void OnMenuDelete(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry)
            return;

        var ok = await ConfirmWindow.AskAsync(this, Loc.T("Project.Delete.Title"),
            Loc.T("Project.Delete.Message", entry.Name), Loc.T("Project.Delete.Yes"));
        if (!ok)
            return;

        ProjectStore.Delete(entry.Id);
        Reload();
    }
}
