using CommunityToolkit.Mvvm.ComponentModel;
using SubtitleStudio.Core.Projects;

namespace SubtitleStudio.App.ViewModels;

/// <summary>项目管理器列表里的一行：对应的工程条目，以及就地重命名时的编辑状态。</summary>
public sealed partial class ProjectRow : ObservableObject
{
    public ProjectRow(ProjectEntry entry) => Entry = entry;

    public ProjectEntry Entry { get; }

    public string Id => Entry.Id;

    public string Name => Entry.Name;

    /// <summary>这一行正在改名：显示输入框而不是名字。</summary>
    [ObservableProperty]
    private bool _isEditing;

    /// <summary>改名输入框里的草稿，回车或失焦时提交。</summary>
    [ObservableProperty]
    private string _editName = "";
}
