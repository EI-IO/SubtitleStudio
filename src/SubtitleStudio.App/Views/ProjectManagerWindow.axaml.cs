using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
/// 项目管理器：列出本机保存过的工程，可以新建、打开、重命名、删除。
/// 启动时自动弹出；直接关掉窗口就退出软件。
/// </summary>
public partial class ProjectManagerWindow : Window
{
    public ProjectManagerWindow()
    {
        InitializeComponent();
        Reload();
    }

    /// <summary>在 owner 上模态显示；返回 null 表示用户直接关掉了窗口。</summary>
    public static async Task<ProjectManagerResult?> PickAsync(Window owner)
        => await new ProjectManagerWindow().ShowDialog<ProjectManagerResult?>(owner);

    private ProjectEntry? Selected => ProjectList.SelectedItem as ProjectEntry;

    private void Reload()
    {
        var entries = ProjectStore.List();
        ProjectList.ItemsSource = entries;
        EmptyHint.IsVisible = entries.Count == 0;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var has = Selected is not null;
        OpenButton.IsEnabled = has;
        RenameButton.IsEnabled = has;
        DeleteButton.IsEnabled = has;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void OnListDoubleTapped(object? sender, TappedEventArgs e) => OpenSelected();

    private void OnOpenClick(object? sender, RoutedEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        if (Selected is { } entry)
            Close(new ProjectManagerResult(ProjectManagerAction.Open, entry.Id, entry.Name));
    }

    private async void OnNewClick(object? sender, RoutedEventArgs e)
    {
        var name = await NamePromptWindow.AskAsync(this, Loc.T("Project.New"), Loc.T("Project.Name"), Loc.T("Project.Untitled"));
        if (string.IsNullOrWhiteSpace(name))
            return;

        var document = new ProjectDocument { Name = name.Trim() };
        var id = ProjectStore.Save(null, document);
        Close(new ProjectManagerResult(ProjectManagerAction.New, id, document.Name));
    }

    private async void OnRenameClick(object? sender, RoutedEventArgs e)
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

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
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

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(null);
}