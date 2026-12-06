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

    /// <summary>勾选了「导出」且真的识别出字幕的音轨。</summary>
    private List<TrackItem> ExportTargets() =>
        Tracks.Where(t => t.ExportEnabled && t.Cues.Count > 0).ToList();

    public async Task ExportOverlayAsync(OverlayFormat format)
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

        // 只导区域时：多个区域的字幕按顺序拼成一条时间轴，画面和音频也按这条时间轴出
        var windows = ExportWindows();
        var mergedVideo = windows.Count > 1;
        var mergedDuration = windows.Sum(w => Math.Max(0, w.End - w.Start));
        var written = new List<string>();

        try
        {
            IsExporting = true;
            ExportProgress = 0;
            SaveExportSettings();

            // 多区域时每条轨道只出一段（时间轴已经拼好），单区域还是按窗口各出一段
            var jobs = new List<(TrackItem Track, double Start, double End)>();
            foreach (var target in targets)
            {
                if (mergedVideo)
                {
                    jobs.Add((target, 0, mergedDuration));
                    continue;
                }

                foreach (var window in windows)
                    jobs.Add((target, window.Start, window.End));
            }

            for (var i = 0; i < jobs.Count; i++)
            {
                var (track, windowStart, windowEnd) = jobs[i];
                var duration = Math.Max(0.1, mergedVideo ? mergedDuration : windowEnd - windowStart);
                var trackCues = track.Cues.Select(c => c.Model).ToList();
                var cues = mergedVideo ? MergeRegions(trackCues, windows) : ClipCues(trackCues, windowStart, windowEnd);
                if (cues.Count == 0)
                    continue;

                // 画面尺寸只跟这条轨道的字幕有关：宽度贴最长一行，高度贴行数
                var layout = OverlayLayout.Measure(cues, Style, quality, customScale);
                var formatExt = OverlayVideoExporter.ExtensionOf(format);
                var name = ExportStem() + (multi ? $"-t{track.Number}" : string.Empty) +
                           (mergedVideo ? "-clip-merged" : ClipSuffix(windowStart, windowEnd)) + "-overlay" + formatExt;
                var output = Path.Combine(dir, name);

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

                // 多区域拼接：音频先按各区域裁出来再拼成一个 wav，画面按合并后的时间轴走
                var spliced = mergedVideo && audioSource is not null
                    ? await SpliceAudioAsync(audioSource, windows, track.Number - 1)
                    : null;

                var request = new OverlayExportRequest(
                    output, format, layout.Width, layout.Height, fps, duration, cues, Style)
                {
                    RenderScale = layout.Scale,
                    CenterVertically = true,
                    Crf = ExportCrf,
                    Bitrate = ExportBitrate,
                    Preset = SelectedPreset?.Value,
                    AudioSource = spliced ?? audioSource,
                    AudioStart = spliced is null ? windowStart : 0,
                    // 每条轨道的 Ordinal 从 1 开始，音频输入里的相对序号从 0 开始
                    AudioOrdinal = spliced is null ? Math.Max(0, track.Number - 1) : 0
                };

                try
                {
                    await OverlayVideoExporter.ExportAsync(request, progress);
                }
                finally
                {
                    if (spliced is not null)
                    {
                        try { File.Delete(spliced); } catch { /* 临时音频删不掉不影响结果 */ }
                    }
                }

                written.Add(Path.GetFileName(output));
            }

            ExportProgress = 1;
            ExportText = Loc.T("Export.Done");
            Status = written.Count == 0
                ? Loc.T("Export.NoRangeCues")
                : written.Count == 1
                    ? Loc.T("Export.SavedOne", Path.Combine(dir, written[0]))
                    : Loc.T("Export.SavedMany", written.Count, string.Join(", ", written));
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
            foreach (var track in targets)
            {
                var cues = merged
                    ? MergeRegions(track.Cues.Select(c => c.Model).ToList(), windows)
                    : ClipCues(track.Cues.Select(c => c.Model).ToList(), windows[0].Start, windows[0].End);
                if (cues.Count == 0)
                    continue;

                var content = ext switch
                {
                    "ass" => SubtitleWriters.WriteAss(cues, Style),
                    "vtt" => SubtitleWriters.WriteVtt(cues),
                    _ => SubtitleWriters.WriteSrt(cues)
                };

                var name = ExportStem() + (multi ? $"-t{track.Number}" : string.Empty) +
                           (merged ? "-clip-merged" : string.Empty) + $".{ext}";
                var path = Path.Combine(dir, name);
                SubtitleWriters.Save(content, path);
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
    public async Task ExportTrackAudioAsync(TrackItem track, string extension = AudioExporter.DefaultExtension)
    {
        if (Media is null || track.IsExportingAudio)
            return;

        var dir = await PickExportFolderAsync();
        if (dir is null)
            return;

        var ext = extension.StartsWith('.') ? extension : "." + extension;
        var name = ExportStem() + (Tracks.Count > 1 ? $"-t{track.Number}" : string.Empty) + ext;
        var output = Path.Combine(dir, name);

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
                Math.Max(0.5, Duration), progress);

            track.AudioProgress = -1;
            track.Status = Loc.T("Track.AudioExported");
            Status = Loc.T("Export.AudioSaved", track.LabelShort, output);
        }
        catch (Exception ex)
        {
            track.AudioProgress = -1;
            track.Status = Loc.T("Track.AudioExportFailed");
            Status = Loc.T("Export.AudioFailed", track.LabelShort, ex.Message);
            ReportError(Loc.T("Export.AudioFailed", track.LabelShort, ex.Message));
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

    /// <summary>多区域导出时把音轨按区域裁出来拼成一个临时 wav，导出结束后删除。</summary>
    private static async Task<string> SpliceAudioAsync(string source,
        IReadOnlyList<(double Start, double End)> windows, int ordinal)
    {
        var path = Path.Combine(Path.GetTempPath(), $".ss-audio-{Guid.NewGuid():N}.wav");
        await AudioSplicer.SpliceAsync(source, windows, path, ordinal);
        return path;
    }

    /// <summary>多个区域依次拼接：每段区域从上一段的结尾接着排，导出一条完整字幕文件。</summary>
    private static List<SubtitleCue> MergeRegions(IReadOnlyList<SubtitleCue> cues,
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
    private static List<SubtitleCue> ClipCues(IReadOnlyList<SubtitleCue> cues, double start, double end)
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

    private string? _lastWriteError;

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
        catch (Exception ex)
        {
            _lastWriteError = ex.Message;
            return false;
        }
    }
}
