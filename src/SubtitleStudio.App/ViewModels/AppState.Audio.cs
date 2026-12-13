using CommunityToolkit.Mvvm.ComponentModel;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Media;
using SubtitleStudio.Core.Models;

namespace SubtitleStudio.App.ViewModels;

/// <summary>
/// 导入素材后立刻把每条音轨抽成 16kHz 单声道 wav：
/// 识别时直接复用，用户也能马上看到「音轨已就绪」。
/// </summary>
public sealed partial class AppState
{
    private readonly Dictionary<TrackItem, Task> _audioPreparation = new();
    private readonly SemaphoreSlim _audioGate = new(1, 1);
    private CancellationTokenSource? _audioCts;

    /// <summary>导入后正在预抽音轨：时间轴上的圆环进度条在这段时间也要显示。</summary>
    [ObservableProperty] private bool _isPreparingAudio;

    /// <summary>忙（识别/载入）或者正在预抽音轨——两种情况都要显示进度圆环。</summary>
    public bool IsWorking => IsBusy || IsPreparingAudio;

    /// <summary>有任何后台任务在跑（载入/识别/预抽/整批导出/单轨音频导出）：关窗时缩托盘而不是退。</summary>
    public bool HasRunningTasks => IsWorking || IsExporting || Tracks.Any(t => t.IsExportingAudio);

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsWorking));

    partial void OnIsPreparingAudioChanged(bool value) => OnPropertyChanged(nameof(IsWorking));

    /// <summary>导入后预抽音轨；同时抽多条会抢 CPU，这里排成队列一条条来。</summary>
    private void PrepareAudio(MediaInfo info)
    {
        ClearPreparedAudio();

        var cts = new CancellationTokenSource();
        _audioCts = cts;

        var tracks = Tracks.ToList();
        if (tracks.Count == 0)
            return;

        // 抽音轨也要有反馈：没有它，导入长视频时会像卡住一样
        IsPreparingAudio = true;
        Progress = 0;
        BusyText = Loc.T("Busy.PreparingAudio");

        var tasks = new List<Task>(tracks.Count);
        for (var i = 0; i < tracks.Count; i++)
        {
            var task = PrepareTrackAudioAsync(info.Path, tracks[i], info.DurationSeconds, i, tracks.Count, cts, cts.Token);
            _audioPreparation[tracks[i]] = task;
            tasks.Add(task);
        }

        _ = FinishPreparingAsync(tasks, cts);
    }

    /// <summary>全部音轨抽完（或取消）后收起圆环，别把「正在提取」留在界面上。</summary>
    private async Task FinishPreparingAsync(List<Task> tasks, CancellationTokenSource cts)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // 单条失败已经各自处理过
        }

        // 已经切工程/换素材了：这份任务作废，别把新工程正在跑的预抽进度清掉
        if (!ReferenceEquals(_audioCts, cts))
            return;

        IsPreparingAudio = false;

        // 识别可能已经接手了进度显示，这种情况不要清
        if (!IsBusy)
        {
            Progress = 0;
            BusyText = string.Empty;
        }
    }

    private async Task PrepareTrackAudioAsync(string path, TrackItem track, double duration,
        int index, int total, CancellationTokenSource cts, CancellationToken token)
    {
        var wav = TempWorkspace.CreateFilePath(path, ".wav");
        try
        {
            await _audioGate.WaitAsync(token);
            try
            {
                var denoise = Settings.Denoise;
                track.Status = Loc.T("Track.Extracting");
                track.Progress = 0;

                var progress = new Progress<double>(p =>
                {
                    track.Progress = p;

                    // 识别没在跑的时候，圆环显示抽音轨的整体进度（多音轨按条数均分）
                    if (!IsBusy && ReferenceEquals(_audioCts, cts))
                    {
                        Progress = (index + Math.Clamp(p, 0, 1)) / total;
                        BusyText = Loc.T("Busy.ExtractingTrack", track.LabelShort);
                    }
                });
                await AudioExtractor.ExtractWavAsync(path, wav, duration, progress, token,
                    audioStreamIndex: track.Info.Index, denoise: denoise);

                token.ThrowIfCancellationRequested();

                track.AudioPath = wav;
                track.AudioDenoised = denoise;
                track.Progress = 0;
                track.Status = Loc.T("Track.AudioReady");
            }
            finally
            {
                _audioGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            TempWorkspace.TryDelete(wav);
            track.Status = Loc.T("Track.Waiting");
            track.Progress = 0;
        }
        catch
        {
            // 抽失败就算了：点「开始识别」时会按老路现场再抽一次
            TempWorkspace.TryDelete(wav);
            track.Status = Loc.T("Track.Waiting");
            track.Progress = 0;
        }
    }

    /// <summary>识别前等这条轨的预抽任务收尾，保证拿到的是最终结果。</summary>
    private async Task WaitAudioPreparationAsync(TrackItem track)
    {
        if (!_audioPreparation.TryGetValue(track, out var task))
            return;

        try
        {
            await task;
        }
        catch
        {
            // 预抽失败按「没有缓存」处理，识别会自己再抽一次
        }
    }

    private void CancelPreparedAudio()
    {
        _audioCts?.Cancel();
        _audioPreparation.Clear();
        IsPreparingAudio = false;
    }

    /// <summary>关窗时清掉预抽的 wav，别在素材旁边留垃圾。</summary>
    public void CleanupTemporaryAudio() => ClearPreparedAudio();

    /// <summary>
    /// 取消预抽并交出临时 wav 路径，但先别删：识别线程可能还握着文件句柄，
    /// 这时删会静默失败，文件就成了没人引用的孤儿。调用方等任务退出来再删。
    /// </summary>
    public List<string> DetachTemporaryAudio()
    {
        var paths = Tracks
            .Select(t => t.AudioPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();

        CancelPreparedAudio();
        _audioCts?.Dispose();
        _audioCts = null;

        foreach (var track in Tracks)
        {
            track.AudioPath = null;
            track.AudioDenoised = false;
        }

        return paths;
    }

    /// <summary>换素材或退出时删掉预抽的 wav，别在素材旁边留垃圾。</summary>
    private void ClearPreparedAudio()
    {
        CancelPreparedAudio();
        _audioCts?.Dispose();
        _audioCts = null;

        foreach (var track in Tracks)
        {
            TempWorkspace.TryDelete(track.AudioPath);
            track.AudioPath = null;
            track.AudioDenoised = false;
        }
    }
}
