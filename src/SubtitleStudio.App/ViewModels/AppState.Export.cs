using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Export;
using SubtitleStudio.Core.Media;
using SubtitleStudio.Core.Models;
using SubtitleStudio.Core.Subtitles;

namespace SubtitleStudio.App.ViewModels;

/// <summary>导出：透明字幕视频（按勾选的音轨一轨一段）、字幕文件、单轨音频。</summary>
public sealed partial class AppState
{
    private static string? _lastExportDir;

    /// <summary>整批叠加视频导出用；托盘退出时取消它，ffmpeg 被杀掉，半成品也删掉。</summary>
    private CancellationTokenSource? _exportCts;

    /// <summary>单条音轨导出列表：每条导出各有 CTS/Task，互不覆盖、都能被统一取消与等待。</summary>
    private readonly List<(CancellationTokenSource Cts, Task Task)> _trackAudioRuns = new();

    /// <summary>托盘退出时挂起的取消+清理任务；切工程前先等它收尾。</summary>
    private Task? _abortTask;

    /// <summary>正在跑的整批导出；取消时要等它们真的退出再清缓存。</summary>
    private Task? _exportTask;

    /// <summary>等待托盘清理结束（供直开文件模式安全退出使用）。</summary>
    public Task WaitAbortCleanupAsync() => _abortTask ?? Task.CompletedTask;

    /// <summary>勾选了「导出」且真的识别出字幕的音轨。</summary>
    private List<TrackItem> ExportTargets() =>
        Tracks.Where(t => t.ExportEnabled && t.Cues.Count > 0).ToList();

    public Task ExportOverlayAsync(OverlayFormat format)
    {
        _exportTask = ExportOverlayCoreAsync(format);
        return _exportTask;
    }

    private async Task ExportOverlayCoreAsync(OverlayFormat format)
    {
        if (IsExporting)
            return;

        var targets = ExportTargets();
        if (targets.Count == 0)
        {
            Status = Tracks.Count == 0
                ? Loc.T("Export.NoCues")
                : Loc.T("Export.NoTracks");
            return;
        }

        var dir = await PickExportFolderAsync();
        if (dir is null)
            return;

        var quality = Quality.Value;
        // 自定义档用自己的倍率，其它档用档位自带的（EffectiveScale 已经统一好了）
        var customScale = EffectiveScale;
        var multi = Tracks.Count > 1;
        var fps = Media?.Fps ?? 30;

        // 带音频导出：素材有音轨、且用户勾了才混；音频起点跟着区间走
        var audioSource = ExportWithAudio && Media is { HasAudio: true } media ? media.Path : null;

        // 区域导出：每个区域各出一段视频，视频按所在音轨编号放进不同文件夹
        var windows = ExportWindows();
        var perTrackFolders = ExportRangeOnly && Regions.Count > 0;
        var written = new List<string>();

        var cts = new CancellationTokenSource();
        _exportCts = cts;

        try
        {
            IsExporting = true;
            ExportProgress = 0;
            SaveExportSettings();

            var jobs = new List<(TrackItem Track, double Start, double End)>();
            foreach (var target in targets)
                foreach (var window in windows)
                    jobs.Add((target, window.Start, window.End));

            for (var i = 0; i < jobs.Count; i++)
            {
                var (track, windowStart, windowEnd) = jobs[i];
                var duration = Math.Max(0.1, windowEnd - windowStart);
                var cues = ClipCues(track.Cues.Select(c => c.Model).ToList(), windowStart, windowEnd);
                if (cues.Count == 0)
                    continue;

                // 画面尺寸只跟这条轨道的字幕有关：宽度贴最长一行，高度贴行数
                var layout = OverlayLayout.Measure(cues, Style, quality, customScale);
                var formatExt = OverlayVideoExporter.ExtensionOf(format);
                var name = ExportStem() + (multi ? $"-t{track.Number}" : string.Empty) +
                           ClipSuffix(windowStart, windowEnd) + "-overlay" + formatExt;
                // 区域导出时视频放进「音轨编号」文件夹，导出后一眼能看出片段属于哪条轨
                var trackDir = Path.Combine(dir, track.Number.ToString());
                if (perTrackFolders)
                    Directory.CreateDirectory(trackDir);

                var output = Path.Combine(perTrackFolders ? trackDir : dir, name);

                ExportText = multi
                    ? Loc.T("Export.PreparingTrack", track.LabelShort)
                    : Loc.T("Export.Preparing");
                var index = i;
                var progress = new Progress<ExportProgress>(p =>
                {
                    // 导出可能在收尾阶段遇到窗口关闭，界面属性更新不能把程序带崩
                    try
                    {
                        ExportProgress = (index + p.Fraction) / jobs.Count;
                        if (!string.IsNullOrEmpty(p.Message))
                            ExportText = multi ? $"{track.LabelShort}: {p.Message}" : p.Message;
                    }
                    catch
                    {
                        // 忽略
                    }
                });

                // 空壳音轨（Index < 0）没有音轨流可映射：这条轨导出时不带音频，
                // 否则 ffmpeg 会失败并连带中断整批导出
                var trackAudio = track.Info.Index >= 0 ? audioSource : null;

                var request = new OverlayExportRequest(
                    output, format, layout.Width, layout.Height, fps, duration, cues, Style)
                {
                    RenderScale = layout.Scale,
                    CenterVertically = true,
                    Preset = SelectedPreset?.Value,
                    AudioSource = trackAudio,
                    AudioStart = windowStart,
                    // 每条轨道的 Ordinal 从 1 开始，音频输入里的相对序号从 0 开始
                    AudioOrdinal = Math.Max(0, track.Number - 1)
                };

                await OverlayVideoExporter.ExportAsync(request, progress, cts.Token);
                written.Add(perTrackFolders
                    ? $"{track.Number}/{Path.GetFileName(output)}"
                    : Path.GetFileName(output));
            }

            ExportProgress = 1;
            ExportText = Loc.T("Export.Done");
            Status = written.Count == 0
                ? Loc.T("Export.NoRangeCues")
                : written.Count == 1
                    ? Loc.T("Export.SavedOne", Path.Combine(dir, written[0]))
                    : Loc.T("Export.SavedMany", written.Count, string.Join(", ", written));
        }
        catch (OperationCanceledException)
        {
            // 托盘退出/停任务打断：不再报错，半成品已在取消时删掉
            Status = Loc.T("Export.Cancelled");
            ExportText = string.Empty;
        }
        catch (Exception ex)
        {
            Status = Loc.T("Export.Failed", ex.Message);
            ReportError(Loc.T("Export.Failed", ex.Message));
            ExportText = string.Empty;
        }
        finally
        {
            IsExporting = false;
            if (ReferenceEquals(_exportCts, cts))
                _exportCts = null;
            cts.Dispose();
        }
    }

    public async Task ExportSubtitlesAsync(string extension)
    {
        var targets = ExportTargets();
        if (targets.Count == 0)
        {
            Status = Loc.T("Export.NoCues");
            return;
        }

        var dir = await PickExportFolderAsync();
        if (dir is null)
            return;

        var ext = extension.TrimStart('.').ToLowerInvariant();
        var multi = Tracks.Count > 1;
        var written = new List<string>();

        // 字幕文件也认「区间导出」：多个区域按时间顺序首尾拼接成一条时间轴
        var windows = ExportWindows();
        var merged = ExportRangeOnly && Regions.Count > 0;

        try
        {
            string Render(IReadOnlyList<SubtitleCue> list) => ext switch
            {
                "ass" => SubtitleWriters.WriteAss(list, Style),
                "vtt" => SubtitleWriters.WriteVtt(list),
                _ => SubtitleWriters.WriteSrt(list)
            };

            foreach (var track in targets)
            {
                var trackCues = track.Cues.Select(c => c.Model).ToList();
                var cues = merged
                    ? MergeRegions(trackCues, windows)
                    : ClipCues(trackCues, windows[0].Start, windows[0].End);
                if (cues.Count == 0)
                    continue;

                var name = ExportStem() + (multi ? $"-t{track.Number}" : string.Empty) +
                           (merged ? "-clip-merged" : string.Empty) + $".{ext}";
                var path = Path.Combine(dir, name);
                SubtitleWriters.Save(Render(cues), path);
                written.Add(Path.GetFileName(path));
            }

            Status = written.Count == 0
                ? Loc.T("Export.NothingToWrite")
                : Loc.T("Export.SavedOne", string.Join(", ", written));
        }
        catch (Exception ex)
        {
            Status = Loc.T("Export.Failed", CrashReporter.Flatten(ex));
            ReportError(Status);
        }
    }

    /// <summary>把单条音轨原样导出成音频文件（默认 m4a）。</summary>
    public Task ExportTrackAudioAsync(TrackItem track, string extension = AudioExporter.DefaultExtension)
    {
        var cts = new CancellationTokenSource();
        var task = ExportTrackAudioCoreAsync(track, extension, cts);
        _trackAudioRuns.Add((cts, task));
        return task;
    }

    private async Task ExportTrackAudioCoreAsync(TrackItem track, string extension, CancellationTokenSource cts)
    {
        if (track.IsExportingAudio)
        {
            cts.Dispose();
            return;
        }

        // 空工程 / 素材没有音轨 / 素材文件已经不在了：直接说明白，不要拿空路径去调 ffmpeg
        if (Media is null)
        {
            Status = Loc.T("Export.AudioNoMedia");
            cts.Dispose();
            return;
        }

        if (!File.Exists(Media.Path))
        {
            Status = Loc.T("Status.NoPlayableMedia");
            cts.Dispose();
            return;
        }

        if (!Media.HasAudio)
        {
            Status = Loc.T("Export.AudioNoStream");
            cts.Dispose();
            return;
        }

        // Index < 0 是空壳音轨（素材音轨变少时补出来的），没有音轨流可映射
        if (track.Info.Index < 0)
        {
            Status = Loc.T("Export.AudioNoStream");
            cts.Dispose();
            return;
        }

        var dir = await PickExportFolderAsync();
        if (dir is null)
        {
            cts.Dispose();
            return;
        }

        var ext = extension.StartsWith('.') ? extension : "." + extension;
        var name = ExportStem() + (Tracks.Count > 1 ? $"-t{track.Number}" : string.Empty) + ext;
        var output = Path.Combine(dir, name);

        var generation = _projectGeneration;

        try
        {
            track.AudioProgress = 0;
            track.Status = Loc.T("Track.ExportingAudio");
            Status = Loc.T("Export.Audioing", track.LabelShort);

            var progress = new Progress<double>(p =>
            {
                try
                {
                    track.AudioProgress = p;
                }
                catch
                {
                    // 忽略
                }
            });

            await AudioExporter.ExportTrackAsync(Media.Path, output, track.Info.Index,
                Math.Max(0.5, Duration), progress, cts.Token);

            track.AudioProgress = -1;
            track.Status = Loc.T("Track.AudioExported");
            if (generation == _projectGeneration)
                Status = Loc.T("Export.AudioSaved", track.LabelShort, output);
        }
        catch (OperationCanceledException)
        {
            track.AudioProgress = -1;
            track.Status = Loc.T("Track.AudioExportCancelled");
            // 工程已经切走时不要把「已取消」写进新工程的状态栏
            if (generation == _projectGeneration)
                Status = Loc.T("Export.Cancelled");
        }
        catch (Exception ex)
        {
            track.AudioProgress = -1;
            track.Status = Loc.T("Track.AudioExportFailed");
            if (generation == _projectGeneration)
            {
                Status = Loc.T("Export.AudioFailed", track.LabelShort, ex.Message);
                ReportError(Loc.T("Export.AudioFailed", track.LabelShort, ex.Message));
            }
        }
        finally
        {
            _trackAudioRuns.RemoveAll(r => ReferenceEquals(r.Cts, cts));
            cts.Dispose();
        }
    }

    /// <summary>
    /// 托盘退出：立刻取消所有后台任务，等它们放开文件句柄后再删临时缓存。
    /// 取消本身是同步发生的，调用方可以先把窗口藏起来再 await 返回的任务。
    /// </summary>
    public Task AbortRunningTasksAsync()
    {
        _abortTask = AbortCoreAsync();
        return _abortTask;
    }

    private async Task AbortCoreAsync()
    {
        CancelRecognition();
        CancelWaveform();
        _exportCts?.Cancel();
        foreach (var (cts, _) in _trackAudioRuns.ToList())
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        // 不在这里清 track.AudioProgress：导出任务自己的 catch/finally 会清，
        // 提前清会让 WaitForIdleAsync 误判空闲，旧任务的取消收尾就会写进新工程。
        // 取消后还要等它们真的退出：不然切工程时 IsExportingAudio 仍为 true，刚点的切换会被拒。
        var pendingExports = _trackAudioRuns.Select(r => r.Task)
            .Append(_exportTask)
            .Where(t => t is { IsCompleted: false })
            .Cast<Task>()
            .ToArray();
        if (pendingExports.Length > 0)
        {
            try { await Task.WhenAll(pendingExports).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }

        StopPlayback();

        var pendingAudio = DetachTemporaryAudio();

        // 识别/预抽线程收尾要一点时间：句柄放开前删除会静默失败，所以重试到删掉为止（上限约 5 秒）
        foreach (var path in pendingAudio)
        {
            for (var attempt = 0; attempt < 50 && File.Exists(path); attempt++)
            {
                TempWorkspace.TryDelete(path);
                if (!File.Exists(path))
                    break;
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    /// <summary>导出用的时间窗口列表（秒）。没开区域导出就整段素材；开了就按时间顺序返回各区域。</summary>
    private List<(double Start, double End)> ExportWindows()
    {
        var total = Math.Max(0.5, Duration);
        var whole = new List<(double Start, double End)> { (0, total) };
        if (!ExportRangeOnly || Regions.Count == 0)
            return whole;

        var windows = new List<(double Start, double End)>();
        foreach (var region in Regions.OrderBy(r => r.Start))
        {
            var start = Math.Clamp(Math.Min(region.Start, region.End), 0, Math.Max(0, total - 0.1));
            var end = Math.Clamp(Math.Max(region.Start, region.End), start + 0.1, total);
            if (end - start > 0.05)
                windows.Add((start, end));
        }

        return windows.Count == 0 ? whole : windows;
    }

    /// <summary>多个区域依次拼接：每段区域从上一段的结尾接着排，导出一条完整字幕文件。</summary>
    internal static List<SubtitleCue> MergeRegions(IReadOnlyList<SubtitleCue> cues,
        IReadOnlyList<(double Start, double End)> windows)
    {
        var result = new List<SubtitleCue>();
        var offset = 0d;
        foreach (var (start, end) in windows)
        {
            var part = ClipCues(cues, start, end);
            if (part.Count == 0)
                continue;

            foreach (var cue in part)
            {
                cue.Start += offset;
                cue.End += offset;
            }

            result.AddRange(part);
            offset += end - start;
        }

        return result;
    }

    /// <summary>把字幕裁到窗口内，并把时间轴挪到 0：片段第 0 秒就是窗口起点。</summary>
    internal static List<SubtitleCue> ClipCues(IReadOnlyList<SubtitleCue> cues, double start, double end)
    {
        var list = new List<SubtitleCue>();
        foreach (var cue in cues)
        {
            if (cue.End <= start || cue.Start >= end)
                continue;

            var from = Math.Max(cue.Start, start) - start;
            var to = Math.Min(cue.End, end) - start;
            if (to - from < 0.05)
                continue;

            var copy = cue.Clone();
            copy.Start = from;
            copy.End = to;
            list.Add(copy);
        }

        return list;
    }

    /// <summary>文件名里的区间后缀（-clip-1m30s-2m10s）；没开区间导出时为空。</summary>
    private string ClipSuffix(double start, double end)
    {
        if (!ExportRangeOnly)
            return string.Empty;

        return $"-clip-{Clock(start)}-{Clock(end)}";
    }

    private static string Clock(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalMinutes}m{ts.Seconds:00}s";
    }

    /// <summary>导出文件名主干：媒体名（不含扩展名）。</summary>
    private string ExportStem()
    {
        var stem = Path.GetFileNameWithoutExtension(Media?.Path ?? "subtitle");
        return string.IsNullOrWhiteSpace(stem) ? "subtitle" : stem;
    }

    private async Task<string?> PickExportFolderAsync()
    {
        // 自动化 / 命令行场景可以直接指定导出目录（界面里仍然弹选择框）
        var forced = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_EXPORT_DIR");

        string? dir;
        if (!string.IsNullOrWhiteSpace(forced))
        {
            dir = forced;
        }
        else if (PickFolder is not null)
        {
            dir = await PickFolder();
        }
        else
        {
            return _lastExportDir;
        }

        if (string.IsNullOrWhiteSpace(dir))
            return null;

        dir = EnsureWritableDirectory(dir);
        _lastExportDir = dir;
        return dir;
    }

    /// <summary>
    /// 目录写不了（受控文件夹、OneDrive 重定向、权限不足）就按候选列表自动换一个，
    /// 而不是直接失败；候选都不行才抛。
    /// </summary>
    private string EnsureWritableDirectory(string dir)
    {
        if (CanWrite(dir))
            return dir;

        // 先问清楚为什么写不进去：是权限（受控文件夹 / ACL）还是别的
        var cause = ExportDiagnostics.Diagnose(dir);

        var stem = ExportStem();
        var candidates = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SubtitleStudio", "exports", stem),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "SubtitleStudio", stem),
            Path.Combine(AppContext.BaseDirectory, "exports", stem),
            Path.Combine(Path.GetTempPath(), "subtitle-studio", "exports", stem)
        };

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !CanWrite(candidate))
                continue;

            var message = Loc.T("Export.DirNotWritable", dir, cause.Explain, candidate);
            Status = Loc.T("Export.AutoMoved", candidate);
            ReportError(message, cause.IsPermission);
            return candidate;
        }

        throw new IOException(Loc.T("Export.NoWritableDir", dir, cause.Explain));
    }

    private bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".ss-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
