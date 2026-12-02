using System.Runtime.InteropServices;

namespace SubtitleStudio.Core.Media;

/// <summary>一段判定为「有声」的区间（秒，整条音轨的时间轴）。</summary>
public readonly record struct SpeechRegion(double StartSeconds, double EndSeconds)
{
    public double Duration => EndSeconds - StartSeconds;
}

/// <summary>
/// 极简 VAD：按 20ms 窗算峰值，连续有声窗并成区间，再把挨得近的句子并成一片。
/// 只用来少送静音给识别模型（少出幻觉字幕、省时间），不追求精确的语音端点。
/// </summary>
public static class VadCutter
{
    /// <summary>窗口长度（毫秒）：20ms 够判断有没有声音，又不至于切得太碎。</summary>
    private const int WindowMs = 20;

    /// <summary>有声门限（PCM16 峰值，约 -36 dBFS）。</summary>
    private const int PeakThreshold = 500;

    /// <summary>中间的静音短于这个就并成同一段。</summary>
    private const double MinGapSeconds = 0.4;

    /// <summary>相邻两段挨得这么近也并进同一片：少切几次、少启几次识别。</summary>
    private const double MergeGapSeconds = 1.0;

    /// <summary>片段前后各留一点余量，别把字头字尾切掉。</summary>
    private const double PadSeconds = 0.15;

    /// <summary>
    /// 短于这个的孤立脉冲（咔哒声、爆音）按噪音丢掉。
    /// 按「加余量之前」的原始长度算：加完 0.15s 余量后 0.1s 的咔哒声会变成 0.4s，那样就永远筛不掉了。
    /// </summary>
    private const double MinRegionSeconds = 0.15;

    /// <summary>碎得像噪音时（片数过多）就不再切，交给整段识别。</summary>
    private const int MaxRegions = 400;

    /// <summary>规划有声区间；没有可用区间时返回空表，调用方退回整段识别。</summary>
    public static IReadOnlyList<SpeechRegion> Plan(byte[] pcm16, int sampleRate)
    {
        if (pcm16.Length < 2 || sampleRate <= 0)
            return Array.Empty<SpeechRegion>();

        // 整段样本一次转换（Windows 小端，与 WAV 一致），比逐样本 BitConverter 快得多
        var samples = MemoryMarshal.Cast<byte, short>(pcm16.AsSpan());
        var window = Math.Max(1, sampleRate * WindowMs / 1000);
        var runs = new List<(double Start, double End)>();

        for (var offset = 0; offset < samples.Length; offset += window)
        {
            var count = Math.Min(window, samples.Length - offset);
            var audible = false;
            for (var i = 0; i < count; i++)
            {
                if (Math.Abs((int)samples[offset + i]) >= PeakThreshold)
                {
                    audible = true;
                    break;
                }
            }

            if (!audible)
                continue;

            var start = (double)offset / sampleRate;
            var end = (double)(offset + count) / sampleRate;
            if (runs.Count > 0 && start - runs[^1].End <= MinGapSeconds)
                runs[^1] = (runs[^1].Start, end);
            else
                runs.Add((start, end));
        }

        if (runs.Count == 0)
            return Array.Empty<SpeechRegion>();

        var total = (double)samples.Length / sampleRate;
        var regions = new List<SpeechRegion>();
        foreach (var (start, end) in runs)
        {
            // 先按原始长度筛：太短的孤立脉冲不是语音，加完余量再筛就筛不掉了
            if (end - start < MinRegionSeconds)
                continue;

            var from = Math.Max(0, start - PadSeconds);
            var to = Math.Min(total, end + PadSeconds);

            if (regions.Count > 0 && from - regions[^1].EndSeconds <= MergeGapSeconds)
            {
                regions[^1] = new SpeechRegion(regions[^1].StartSeconds, Math.Max(regions[^1].EndSeconds, to));
                continue;
            }

            regions.Add(new SpeechRegion(from, to));
        }

        // 片段多到不像语音：不切了，让调用方整段识别
        return regions.Count > MaxRegions ? Array.Empty<SpeechRegion>() : regions;
    }
}