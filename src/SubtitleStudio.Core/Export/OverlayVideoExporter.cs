using System.Diagnostics;
using System.Globalization;
using System.Text;
using SubtitleStudio.Core.Media;
using SubtitleStudio.Core.Models;

namespace SubtitleStudio.Core.Export;

public enum OverlayFormat
{
    /// <summary>带 alpha 的 MKV（VP9），主流剪辑软件都认。</summary>
    MatroskaVp9Alpha,

    /// <summary>带 alpha 的 MOV（ProRes 4444），体积大但兼容性最好。</summary>
    MovProRes4444,

    /// <summary>普通 MP4（无透明通道，背景为黑色）。</summary>
    Mp4H264
}

public sealed record OverlayExportRequest(
    string OutputPath,
    OverlayFormat Format,
    int Width,
    int Height,
    double Fps,
    double Duration,
    IReadOnlyList<SubtitleCue> Cues,
    CueStyle Style)
{
    /// <summary>字号倍率；0 表示按画布高度 / 1080 推算。</summary>
    public double RenderScale { get; init; }

    /// <summary>紧凑画布（画面就是字幕本身）时文字垂直居中。</summary>
    public bool CenterVertically { get; init; }

    /// <summary>质量参数 CRF：VP9 默认 30（0～63），x264 默认 20（0～51）；null 表示用默认值。</summary>
    public int? Crf { get; init; }

    /// <summary>目标码率或码率上限，例如 8M；空表示纯 CRF 恒定质量。</summary>
    public string? Bitrate { get; init; }

    /// <summary>x264 预设（ultrafast…veryslow）；不认识的值按 medium 处理。</summary>
    public string? Preset { get; init; }

    /// <summary>VP9 的 -cpu-used（0～8）：越小越慢、质量越好，默认 2。</summary>
    public int? CpuUsed { get; init; }

    /// <summary>要把原音轨混进成品的源文件；null 表示只要画面（默认）。</summary>
    public string? AudioSource { get; init; }

    /// <summary>音频起点（秒）：配合区间导出，从源文件的这个位置开始取声音。</summary>
    public double AudioStart { get; init; }

    /// <summary>要用的音轨在这条输入里的序号（0 = 第一条音轨）。</summary>
    public int AudioOrdinal { get; init; }
}

public static class OverlayVideoExporter
{
    /// <summary>白名单校验 x264 预设名，避免把界面上的任意字符串直接塞给 ffmpeg。</summary>
    private static string? NormalizePreset(string? preset) => preset?.Trim().ToLowerInvariant() switch
    {
        "ultrafast" => "ultrafast",
        "superfast" => "superfast",
        "veryfast" => "veryfast",
        "faster" => "faster",
        "fast" => "fast",
        "medium" => "medium",
        "slow" => "slow",
        "slower" => "slower",
        "veryslow" => "veryslow",
        _ => null
    };

    public static string ExtensionOf(OverlayFormat format) => format switch
    {
        OverlayFormat.MatroskaVp9Alpha => ".mkv",
        OverlayFormat.MovProRes4444 => ".mov",
        _ => ".mp4"
    };

    /// <summary>把透明字幕图层逐帧喂给 ffmpeg，编码成可直接叠加的视频。</summary>
    public static async Task ExportAsync(
        OverlayExportRequest request,
        IProgress<ExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var ffmpeg = FfmpegTools.FfmpegPath
                     ?? throw new InvalidOperationException("找不到 ffmpeg，请把 ffmpeg 放到 tools/ffmpeg/bin 目录。");

        var width = Math.Max(2, request.Width - request.Width % 2);
        var height = Math.Max(2, request.Height - request.Height % 2);
        var fps = Math.Clamp(request.Fps, 1, 120);
        var totalFrames = Math.Max(1, (int)Math.Ceiling(request.Duration * fps));

        // 编码参数：界面上填了就按填的来，没填用各格式的老默认值
        var bitrate = string.IsNullOrWhiteSpace(request.Bitrate) ? null : request.Bitrate.Trim();
        var preset = NormalizePreset(request.Preset);
        var cpuUsed = Math.Clamp(request.CpuUsed ?? 2, 0, 8);

        var dir = Path.GetDirectoryName(request.OutputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            EnsureWritable(dir);
        }

        var args = new List<string>
        {
            "-hide_banner", "-y",
            "-f", "rawvideo",
            "-pixel_format", "bgra",
            "-video_size", $"{width}x{height}",
            "-framerate", fps.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", "pipe:0"
        };

        // 带音频导出：再挂一路源文件当音频输入；-ss 只作用于这一路（画面是逐帧喂进来的）
        var audioSource = string.IsNullOrWhiteSpace(request.AudioSource) ? null : request.AudioSource.Trim();
        if (audioSource is null)
        {
            args.Add("-an");
        }
        else
        {
            if (request.AudioStart > 0)
            {
                args.Add("-ss");
                args.Add(request.AudioStart.ToString("0.###", CultureInfo.InvariantCulture));
            }

            args.Add("-i");
            args.Add(audioSource);
            args.Add("-map");
            args.Add("0:v:0");
            args.Add("-map");
            args.Add($"1:a:{Math.Max(0, request.AudioOrdinal)}");
        }

        switch (request.Format)
        {
            case OverlayFormat.MatroskaVp9Alpha:
                args.AddRange(new[]
                {
                    "-c:v", "libvpx-vp9",
                    "-pix_fmt", "yuva420p",
                    "-auto-alt-ref", "0",
                    "-b:v", "0",
                    "-crf", Math.Clamp(request.Crf ?? 30, 0, 63).ToString(CultureInfo.InvariantCulture),
                    "-row-mt", "1",
                    "-deadline", "good",
                    "-cpu-used", cpuUsed.ToString(CultureInfo.InvariantCulture)
                });
                break;

            case OverlayFormat.MovProRes4444:
                args.AddRange(new[]
                {
                    "-c:v", "prores_ks",
                    "-profile:v", "4444",
                    "-pix_fmt", "yuva444p10le",
                    "-vendor", "apl0"
                });
                break;

            default:
                args.AddRange(new[]
                {
                    "-c:v", "libx264",
                    "-pix_fmt", "yuv420p",
                    "-preset", preset ?? "medium",
                    "-crf", Math.Clamp(request.Crf ?? 20, 0, 51).ToString(CultureInfo.InvariantCulture),
                    "-movflags", "+faststart"
                });
                break;
        }

        // 填了码率就作为码率上限（VP9 / x264 都认）；不填则纯 CRF 质量优先
        if (bitrate is not null)
        {
            args.Add("-b:v");
            args.Add(bitrate);
        }

        // 容器决定音频编码：MKV 里装 Opus（也认 Vorbis），MOV 走 PCM，MP4 走 AAC
        if (audioSource is not null)
        {
            switch (request.Format)
            {
                case OverlayFormat.MatroskaVp9Alpha:
                    args.AddRange(new[] { "-c:a", "libopus", "-b:a", "128k" });
                    break;

                case OverlayFormat.MovProRes4444:
                    args.AddRange(new[] { "-c:a", "pcm_s16le" });
                    break;

                default:
                    args.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
                    break;
            }

            // 声音比画面长时按画面长度截断（画面长度由喂进去的帧数决定）
            args.Add("-t");
            args.Add(request.Duration.ToString("0.###", CultureInfo.InvariantCulture));
        }

        args.Add("-progress");
        args.Add("pipe:1");
        args.Add("-nostats");
        args.Add(request.OutputPath);

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        foreach (var a in args)
            process.StartInfo.ArgumentList.Add(a);

        process.Start();

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var progressTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line["out_time_us=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
                {
                    var done = us / 1_000_000d / request.Duration;
                    progress?.Report(new ExportProgress(Math.Clamp(done, 0, 1), $"编码中… {done * 100:0}%"));
                }
            }
        }, cancellationToken);

        var renderScale = request.RenderScale > 0 ? request.RenderScale : height / CueStyle.BaseHeight;
        using var renderer = new SubtitleLayerRenderer(width, height, renderScale, request.CenterVertically);
        var stdin = process.StandardInput.BaseStream;

        // ffmpeg 可能因为输出路径不可写、已经跑起来等原因提前退出，
        // 这时写 stdin 会抛「管道已结束」。这里把它记下来，换成能看懂的错误。
        Exception? writeFailure = null;
        try
        {
            for (var i = 0; i < totalFrames; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var time = i / fps;
                renderer.Render(request.Cues, request.Style, time);
                var pixels = renderer.GetBgra();
                await stdin.WriteAsync(pixels.AsMemory(), cancellationToken).ConfigureAwait(false);

                if (i % 10 == 0)
                {
                    var fraction = (double)i / totalFrames;
                    progress?.Report(new ExportProgress(fraction, $"渲染帧 {i + 1}/{totalFrames}"));
                }
            }

            await stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            FfmpegTools.TryKill(process);
            throw;
        }
        catch (Exception ex)
        {
            writeFailure = ex;
        }
        finally
        {
            try { stdin.Close(); } catch { /* 进程已经退出 */ }
        }

        if (writeFailure is not null)
            FfmpegTools.TryKill(process);

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await progressTask.ConfigureAwait(false); } catch { /* 进程结束时读取循环可能被取消 */ }
        var stderr = await stderrTask.ConfigureAwait(false);

        if (writeFailure is not null)
        {
            TryDelete(request.OutputPath);
            var reason = writeFailure is IOException
                ? "编码器提前退出（管道已关闭）"
                : writeFailure.Message;
            throw new InvalidOperationException(
                $"导出失败：{reason}\nffmpeg 输出：\n{ProcessText.Tail(stderr)}", writeFailure);
        }

        if (process.ExitCode != 0 || !File.Exists(request.OutputPath))
        {
            TryDelete(request.OutputPath);
            throw new InvalidOperationException(
                $"导出失败 (exit {process.ExitCode})\nffmpeg 输出：\n{ProcessText.Tail(stderr)}");
        }

        progress?.Report(new ExportProgress(1, "导出完成"));
    }

    /// <summary>目标目录真的能写吗？很多「管道已结束」其实是这儿的问题。</summary>
    private static void EnsureWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".ss-write-test-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe)) { }
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new IOException($"导出目录不可写：{dir}（{ex.Message}）", ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 删不掉就留着，用户自己处理
        }
    }
}

public sealed record ExportProgress(double Fraction, string Message);
