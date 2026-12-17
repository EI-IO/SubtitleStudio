using CommunityToolkit.Mvvm.ComponentModel;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Media;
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
        DurationSeconds = Media?.DurationSeconds ?? 0,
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

    /// <summary>每切一次工程 +1；后台任务收尾时拿它判断自己是不是已经过期。</summary>
    private int _projectGeneration;

    /// <summary>
    /// 切工程之前先把后台任务停下来：识别可以取消，导出打断不了就直接拒绝这次切换。
    /// 否则旧任务会把进度和状态写进刚切过来的工程。
    /// </summary>
    private async Task<bool> WaitForIdleAsync()
    {
        // 托盘退出正在取消任务：等它收尾完再判定，别把正在退出的导出当成新工程的忙碌
        if (_abortTask is { IsCompleted: false } aborting)
        {
            try { await aborting.WaitAsync(TimeSpan.FromSeconds(6)); } catch { }
        }

        // 单轨音频导出只挂在轨道上（track.AudioProgress），不会置 IsExporting，也要算后台任务
        if (IsExporting || Tracks.Any(t => t.IsExportingAudio))
        {
            Status = Loc.T("Project.Busy");
            return false;
        }

        if (!IsBusy)
            return true;

        CancelRecognition();
        for (var i = 0; i < 100 && IsBusy; i++)
            await Task.Delay(100);

        if (IsBusy)
        {
            Status = Loc.T("Project.Busy");
            return false;
        }

        return true;
    }

    /// <summary>项目管理器里新建工程：文件已经存好（id 也拿到了），这里只接管状态。</summary>
    public async Task<bool> StartNewProjectAsync(string name, string? id = null)
    {
        // 新建同样要等旧任务停下来，否则识别结果和进度会挂到新工程上
        if (!await WaitForIdleAsync())
            return false;

        if (string.IsNullOrWhiteSpace(id))
        {
            try
            {
                // 先过守卫再落盘：切换被拒时不在磁盘上留一个没人用的空工程
                id = ProjectStore.Save(null, new ProjectDocument { Name = name });
            }
            catch (Exception ex)
            {
                ReportError(Loc.T("Project.SaveFailed", ex.Message));
                return false;
            }
        }

        ProjectId = id;
        ProjectName = name;
        _projectGeneration++;
        IsProjectDirty = false;
        ClearError();

        // 从管理器切过来时上一个工程的东西必须清干净，否则新工程会接着用前一个的素材和字幕
        ResetPlayback();
        ResetTracks();
        Media = null;
        SelectedCue = null;
        HasRecognized = false;
        Style = CueStyle.Default;
        ClearUndo();
        FitZoom();
        InvalidateStyle();
        ReloadStylePanel();
        NotifyCuesChanged();
        SchedulePreview();
        Status = Loc.T("Project.Created", ProjectName);
        return true;
    }

    /// <summary>打开工程：读配置 → 载素材 → 按音轨序号回填字幕。</summary>
    public async Task<bool> OpenProjectAsync(string id)
    {
        // 识别/导出还在跑的时候切工程会拿旧音轨装新字幕（LoadMediaAsync 见 IsBusy 直接返回），
        // 先请求停掉，等它真正落下来；再等不到就拒绝这次切换
        if (!await WaitForIdleAsync())
            return false;

        ClearError();
        var document = ProjectStore.Load(id);
        if (document is null)
        {
            ReportError(Loc.T("Project.LoadFailed"));
            return false;
        }

        ProjectId = id;
        ProjectName = document.Name;
        _projectGeneration++;
        Style = document.Style ?? CueStyle.Default;
        InvalidateStyle();
        ReloadStylePanel();

        var hasMedia = false;
        var mediaMissing = false;
        var noAudio = false;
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

                hasMedia = Tracks.Count > 0;
                if (!hasMedia)
                {
                    // 文件在、但探测不到音轨：只要还有画面就留着画面，别当成素材丢失
                    if (Media is { HasVideo: true } probed)
                    {
                        noAudio = true;
                        OpenWithoutAudio(document, probed, mediaMissing: false);
                    }
                    else
                    {
                        mediaMissing = true;
                    }
                }
            }
            else
            {
                ReportError(Loc.T("Project.MediaMissing", document.MediaPath));
                mediaMissing = true;
            }

            if (!hasMedia && !noAudio)
                OpenWithoutAudio(document, keepMedia: null, mediaMissing: mediaMissing);
        }
        else
        {
            // 还没选素材的工程：不摆假时间轴，也不提示素材缺失
            OpenWithoutAudio(document, keepMedia: null, mediaMissing: false);
        }

        EnsureProjectTracks(document);
        ApplyProjectTracks(document);
        LoadTrackCheckpoints();
        ClearUndo();
        IsProjectDirty = false;
        Status = mediaMissing
            ? Loc.T("Project.OpenedSilent", ProjectName)
            : noAudio
                ? Loc.T("Project.OpenedNoAudio", ProjectName)
                : Loc.T("Project.Opened", ProjectName);
        return true;
    }

    /// <summary>
    /// 没有可用音轨时搭一套空壳音轨：不生成静音数据、不写盘，只是让字幕有地方待。
    /// keepMedia 有值（有画面没音轨）就保留画面；mediaMissing 为真则按工程记录的时长摆出时间轴。
    /// </summary>
    private void OpenWithoutAudio(ProjectDocument document, MediaInfo? keepMedia, bool mediaMissing)
    {
        ResetPlayback();
        ResetTracks();

        var source = document.Tracks ?? new List<ProjectTrack>();
        var ordinals = source.Select(track => track.Ordinal).Distinct().OrderBy(number => number).ToList();
        if (ordinals.Count == 0)
            ordinals.Add(1);

        var status = mediaMissing ? Loc.T("Project.SilentAudio") : Loc.T("Project.NoAudioTrack");

        if (keepMedia is not null)
        {
            // 有画面没音轨：画面照常显示，音轨只是空壳
            Media = keepMedia;
            FitZoom();
            SchedulePreview();
            BuildTracks(keepMedia);
        }
        else if (mediaMissing)
        {
            // 素材丢了：按工程记下的时长摆出时间轴，音轨是空壳，不写静音文件
            var duration = document.DurationSeconds > 0 ? document.DurationSeconds : CueSpan(source);
            Media = new MediaInfo(document.MediaPath, duration, 0, 0, 30, false, 0)
            {
                AudioStreams = ordinals.Select(number => new AudioStreamInfo(-1, number, "silent", 1, null, null)).ToList()
            };
            FitZoom();
            SchedulePreview();
            BuildTracks(Media);
        }
        else
        {
            // 空工程：没有素材就不摆时间轴，只把空壳音轨放进列表，字幕还能编辑
            Media = null;
            foreach (var number in ordinals)
                Tracks.Add(new TrackItem(new AudioStreamInfo(-1, number, "silent", 1, null, null)));
        }

        SelectedTrack = Tracks.Count > 0 ? Tracks[0] : null;
        HasRecognized = false;
        foreach (var track in Tracks)
        {
            track.AudioPath = null;
            track.AudioDenoised = false;
            track.Status = status;
        }
    }

    /// <summary>工程没记素材时长时，按字幕末尾推一个够用的长度。</summary>
    private static double CueSpan(List<ProjectTrack> tracks)
    {
        var end = tracks
            .SelectMany(track => track.Cues ?? new List<SubtitleCue>())
            .Select(cue => cue.End)
            .DefaultIfEmpty(0)
            .Max();
        return Math.Max(30, end + 5);
    }

    /// <summary>
    /// 工程里记着的音轨可能比当前素材多（素材被换成只有画面、或换成音轨更少的文件），
    /// 缺的那几条补成空壳音轨，字幕才有地方放，否则保存后第 2 条起就丢了。
    /// </summary>
    private void EnsureProjectTracks(ProjectDocument document)
    {
        var source = document.Tracks ?? new List<ProjectTrack>();
        if (source.Count == 0)
            return;

        var present = Tracks.Select(track => track.Number).ToHashSet();
        var added = false;
        foreach (var ordinal in source.Select(track => track.Ordinal).Distinct().OrderBy(number => number))
        {
            if (!present.Add(ordinal))
                continue;

            // Index 用 -1 当哨兵：这种空壳轨没有对应的音轨流，识别和导出都必须拦下来
            Tracks.Add(new TrackItem(new AudioStreamInfo(-1, ordinal, "silent", 1, null, null))
            {
                Status = Loc.T("Project.NoAudioTrack")
            });
            added = true;
        }

        if (!added)
            return;

        var ordered = Tracks.OrderBy(track => track.Number).ToList();
        Tracks.Clear();
        foreach (var track in ordered)
            Tracks.Add(track);

        SelectedTrack ??= Tracks.FirstOrDefault();
    }

    /// <summary>把工程里的字幕放回对应音轨（按音轨序号对应）。</summary>
    private void ApplyProjectTracks(ProjectDocument document)
    {
        var source = document.Tracks ?? new List<ProjectTrack>();
        foreach (var track in Tracks)
        {
            var saved = source.FirstOrDefault(item => item.Ordinal == track.Number);
            if (saved is null)
                continue;

            track.Cues.Clear();
            foreach (var cue in (saved.Cues ?? new List<SubtitleCue>()).OrderBy(c => c.Start))
                track.Cues.Add(NewCue(cue));
        }

        OnPropertyChanged(nameof(Tracks));
        SelectedCue = Cues.FirstOrDefault();
        NotifyCuesChanged();
        SchedulePreview();
    }
}
