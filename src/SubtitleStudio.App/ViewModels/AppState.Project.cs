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

    /// <summary>项目管理器里新建工程：文件已经存好（id 也拿到了），这里只接管状态。</summary>
    public void StartNewProject(string name, string? id = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            var document = new ProjectDocument { Name = name };
            id = ProjectStore.Save(null, document);
        }

        ProjectId = id;
        ProjectName = name;
        IsProjectDirty = false;
        Status = Loc.T("Project.Created", ProjectName);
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
        ReloadStylePanel();

        var hasMedia = false;
        var mediaMissing = false;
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
                mediaMissing = !hasMedia;
            }
            else
            {
                ReportError(Loc.T("Project.MediaMissing", document.MediaPath));
                mediaMissing = true;
            }

            // 素材没了也别把字幕丢掉：用等长无声音轨顶住，照样能改、能导出字幕
            if (!hasMedia)
                OpenAsSilent(document, mediaMissing: true);
        }
        else
        {
            // 还没选素材的工程：只把字幕轨道搭出来，不提示「素材缺失」
            OpenAsSilent(document, mediaMissing: false);
        }

        ApplyProjectTracks(document);
        IsProjectDirty = false;
        Status = mediaMissing
            ? Loc.T("Project.OpenedSilent", ProjectName)
            : Loc.T("Project.Opened", ProjectName);
        return true;
    }

    /// <summary>素材找不到时：按工程里的音轨号建轨，音频换成等长静音，字幕照旧回填。</summary>
    private void OpenAsSilent(ProjectDocument document, bool mediaMissing)
    {
        ResetPlayback();
        ResetTracks();

        var cuesEnd = document.Tracks
            .SelectMany(track => track.Cues)
            .Select(cue => cue.End)
            .DefaultIfEmpty(0)
            .Max();
        // 优先用工程里记的素材时长（原视频多长就补多长）；老工程没记过才按字幕推
        var duration = document.DurationSeconds > 0
            ? document.DurationSeconds
            : Math.Max(30, cuesEnd + 5);

        var ordinals = document.Tracks.Select(track => track.Ordinal).Distinct().OrderBy(n => n).ToList();
        if (ordinals.Count == 0)
            ordinals.Add(1);

        var info = new MediaInfo(document.MediaPath, duration, 0, 0, 30, false, 0)
        {
            AudioStreams = ordinals
                .Select(ordinal => new AudioStreamInfo(0, ordinal, "silent", 1, null, null))
                .ToList()
        };

        Media = info;
        FitZoom();
        SchedulePreview();
        BuildTracks(info);
        SelectedTrack = Tracks[0];
        HasRecognized = false;

        foreach (var track in Tracks)
        {
            try
            {
                var wav = TempWorkspace.CreateFilePath(document.MediaPath, ".wav");
                WriteSilence(wav, duration);
                track.AudioPath = wav;
                track.AudioDenoised = false;
                if (mediaMissing)
                    track.Status = Loc.T("Project.SilentAudio");
            }
            catch
            {
                // 连临时目录都建不出来就只留空音轨，字幕照样在
            }
        }
    }

    /// <summary>写一个 8kHz 单声道 16bit 的静音 wav（和素材等长，识别和播放都能当普通音轨用）。</summary>
    private static void WriteSilence(string path, double seconds)
    {
        const int rate = 8000;
        var samples = (long)Math.Clamp(seconds * rate, rate, (double)rate * 3600 * 4);
        var dataSize = (int)(samples * 2);

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataSize);
        writer.Write(new byte[dataSize]);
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
