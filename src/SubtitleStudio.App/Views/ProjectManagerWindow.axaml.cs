using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SubtitleStudio.App.Services;
using SubtitleStudio.App.ViewModels;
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
public sealed record ProjectManagerResult(ProjectManagerAction Action, string? Id, string? Name, string? MediaPath = null);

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

        // 直接把视频/音频拖进管理器：按文件名新建工程，进入工程后立刻开始抽音轨
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        DragDrop.SetAllowDrop(this, true);
    }

    /// <summary>拖着文件进来时给个「可以放」的光标。</summary>
    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    /// <summary>拖进来的文件就是新工程的素材，工程名取不带后缀的文件名。</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is not { Length: > 0 } path)
            return;

        var name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name))
            return;

        Finish(new ProjectManagerResult(ProjectManagerAction.New, null, name, path));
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

    private ProjectRow? Selected => ProjectList.SelectedItem as ProjectRow;

    private void Reload()
    {
        var selectedId = Selected?.Id;
        var rows = ProjectStore.List().Select(entry => new ProjectRow(entry)).ToList();
        ProjectList.ItemsSource = rows;
        ProjectList.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId);
        EmptyHint.IsVisible = rows.Count == 0;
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

        if (item.DataContext is ProjectRow { IsEditing: true })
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

    /// <summary>右键「重命名」：就地改成可编辑的输入框，像文件管理器那样直接改。</summary>
    private void OnMenuRename(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row)
            return;

        row.EditName = row.Name;
        row.IsEditing = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (ProjectList.ContainerFromItem(row) is { } container &&
                container.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } box)
            {
                box.Focus();
                box.SelectAll();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>改名输入框：回车提交，Esc 放弃。</summary>
    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ProjectRow row } box)
            return;

        if (e.Key == Key.Enter)
        {
            CommitRename(row, box.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            row.IsEditing = false;
            e.Handled = true;
        }
    }

    /// <summary>点到别处也算改完（和资源管理器一致）；Esc 已经退出编辑时不会再提交。</summary>
    private void OnRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ProjectRow row } box)
            CommitRename(row, box.Text);
    }

    private void CommitRename(ProjectRow row, string? text)
    {
        if (!row.IsEditing)
            return;

        row.IsEditing = false;
        var name = text?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name == row.Name)
            return;

        var document = ProjectStore.Load(row.Id);
        if (document is null)
            return;

        document.Name = name;
        ProjectStore.Save(row.Id, document);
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
