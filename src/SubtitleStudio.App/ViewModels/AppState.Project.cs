using CommunityToolkit.Mvvm.ComponentModel;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Models;
using SubtitleStudio.Core.Projects;

namespace SubtitleStudio.App.ViewModels;

/// <summary>项目管理：当前工程的身份、未保存标记，以及存盘 / 读盘。</summary>
public sealed partial class AppState
{
    /// <summary>工程 id（.ssproj 的文件名）；空表示还没存过。</summary>
    [ObservableProperty]
    private string? _projectId;

    /// <summary>工程名。</summary>
    [ObservableProperty]
    private string _projectName = Loc.T("Project.Untitled");

    /// <summary>上次保存之后是否有未保存的改动。</summary>
    [ObservableProperty]
    private bool _isProjectDirty;

    /// <summary>标记有未保存改动；已经在脏状态时不再重复通知。</summary>
    public void MarkDirty()
    {
        if (!IsProjectDirty)
            IsProjectDirty = true;
    }

    /// <summary>把当前编辑状态整理成可存盘的工程文档。</summary>
    public ProjectDocument ToProject() => new()
    {
        Name = ProjectName,
        MediaPath = Media?.Path ?? string.Empty,
        Style = Style,
        Tracks = Tracks
            .Select(track => new ProjectTrack
            {
                Ordinal = track.Number,
                Cues = track.Cues.Select(cue => cue.Model.Clone()).ToList()
            })
            .ToList()
    };

    /// <summary>存盘；没有 id 时新建一个工程文件。</summary>
    public bool SaveProject()
    {
        try
        {
            ProjectId = ProjectStore.Save(ProjectId, ToProject());
            IsProjectDirty = false;
            Status = Loc.T("Project.Saved", ProjectName);
            return true;
        }
        catch (Exception ex)
        {
            ReportError(Loc.T("Project.SaveFailed", ex.Message));
            return false;
        }
    }

    /// <summary>新建空工程（项目管理器里点「新建」）。</summary>
    public void StartNewProject(string name)
    {
        var document = new ProjectDocument { Name = name };
        ProjectId = ProjectStore.Save(null, document);
        ProjectName = document.Name;
        IsProjectDirty = false;
    }

    /// <summary>打开工程：读配置 → 载素材 → 按音轨序号回填字幕。</summary>
    public async Task<bool> OpenProjectAsync(string id)
    {
        var document = ProjectStore.Load(id);
        if (document is null)
        {
            ReportError(Loc.T("Project.LoadFailed"));
            return false;
        }

        ProjectId = id;
        ProjectName = document.Name;
        Style = document.Style ?? CueStyle.Default;
        InvalidateStyle();

        if (!string.IsNullOrWhiteSpace(document.MediaPath))
        {
            if (File.Exists(document.MediaPath))
            {
                try
                {
                    await LoadMediaAsync(document.MediaPath);
                }
                catch (Exception ex)
                {
                    ReportError(Loc.T("Project.MediaFailed", ex.Message));
                }
            }
            else
            {
                ReportError(Loc.T("Project.MediaMissing", document.MediaPath));
            }
        }

        ApplyProjectTracks(document);
        IsProjectDirty = false;
        Status = Loc.T("Project.Opened", ProjectName);
        return true;
    }

    /// <summary>把工程里的字幕放回对应音轨（按音轨序号对应）。</summary>
    private void ApplyProjectTracks(ProjectDocument document)
    {
        foreach (var track in Tracks)
        {
            var saved = document.Tracks.FirstOrDefault(item => item.Ordinal == track.Number);
            if (saved is null)
                continue;

            track.Cues.Clear();
            foreach (var cue in saved.Cues)
                track.Cues.Add(NewCue(cue));
        }

        OnPropertyChanged(nameof(Tracks));
        SelectedCue = Cues.FirstOrDefault();
        NotifyCuesChanged();
        SchedulePreview();
    }
}