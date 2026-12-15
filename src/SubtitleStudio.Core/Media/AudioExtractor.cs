using System.Globalization;

namespace SubtitleStudio.Core.Media;

public static class AudioExtractor
{
    public const int SampleRate = 16000;

    /// <summary>抽取一条音轨为 16kHz / 单声道 / 16bit PCM wav（Whisper 的输入格式）。</summary>
    /// <param name="audioStreamIndex">ffmpeg 全局流索引；小于 0 表示取第一条音轨（0:a:0）。</param>
    /// <param name="denoise">抽的时候顺带降噪：高通砍掉低频轰声，afftdn 压底噪，嘈杂素材识别更准。</param>
    public static async Task<string> ExtractWavAsync(
        string inputPath,
        string outputWavPath,
        double totalSeconds,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        int audioStreamIndex = -1,
        bool denoise = false)
    {
        var ffmpeg = FfmpegTools.FfmpegPath
                     ?? throw new InvalidOperationException("找不到 ffmpeg，请把 ffmpeg 放到 tools/ffmpeg/bin 目录。");

        var dir = Path.GetDirectoryName(outputWavPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var map = FfmpegTools.StreamMap(audioStreamIndex);

        var args = new List<string>
        {
            "-hide_banner", "-y",
            "-i", inputPath,
            "-map", map,
            "-vn",
            "-ac", "1",
            "-ar", SampleRate.ToString(CultureInfo.InvariantCulture)
        };

        // 滤镜链放在编码参数前面：先把输入降到 16k 单声道再跑 highpass（去 80Hz 以下轰声）
        // 和 afftdn（FFT 降噪，nf=-25 比默认略狠一点）。
        // 不先降采样的话 afftdn 会按原始采样率/声道数（常见 48k 立体声）做 FFT，
        // 运算量翻几倍；统一到 16k 单声道后再降噪，结果格式本来就一样，但快不少。
        // 下混要用 rematrix_maxval=1 归一化：输出端 -ac 1 的下混系数是 0.5+0.5，
        // 而滤镜里默认下混（中间是浮点时）是 0.707+0.707，立体声会凭空大 3dB、大音量还会削波。
        if (denoise)
            args.AddRange(new[] { "-af", "aresample=16000:out_chlayout=mono:rematrix_maxval=1.0,highpass=f=80,afftdn=nf=-25" });

        args.AddRange(new[]
        {
            "-c:a", "pcm_s16le",
            "-progress", "pipe:1",
            "-nostats",
            outputWavPath
        });

        using var process = FfmpegTools.Start(ffmpeg, args, redirectStdout: true);

        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            // ffmpeg 的 -progress 每行一条 key=value，读到 null 说明进程结束了
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line["out_time_us=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) &&
                    totalSeconds > 0)
                {
                    progress?.Report(Math.Clamp(us / 1_000_000d / totalSeconds, 0, 1));
                }
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消时必须杀掉 ffmpeg，否则长视频的抽取会在后台继续跑满 CPU/磁盘
            FfmpegTools.TryKill(process);
            try { await stderrTask.ConfigureAwait(false); } catch { /* 进程被杀后读取随之结束 */ }
            throw;
        }

        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 || !File.Exists(outputWavPath))
            throw new InvalidOperationException($"抽取音轨失败 (exit {process.ExitCode})：{ProcessText.Tail(stderr)}");

        progress?.Report(1);
        return outputWavPath;
    }
}
