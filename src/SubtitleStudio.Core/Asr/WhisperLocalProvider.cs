using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SubtitleStudio.Core.Media;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace SubtitleStudio.Core.Asr;

/// <summary>基于 whisper.cpp（Whisper.net）的本地识别。</summary>
public sealed class WhisperLocalProvider : IAsrProvider, IDisposable
{
    private static readonly Lock RuntimeLock = new();
    private readonly string _modelPath;
    private readonly int _threads;
    private readonly bool _useGpu;
    private WhisperFactory? _factory;

    public WhisperLocalProvider(string modelPath, int? threads = null, bool useGpu = true)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException("找不到 Whisper 模型文件", modelPath);

        _modelPath = modelPath;

        // 线程数按用户要求固定用一半核心（whisper.cpp 在这类机器上多线程收益有限，
        // 留出余量给界面和 ffmpeg），只有命令行显式 --threads 才覆盖。
        _threads = threads is > 0
            ? Math.Clamp(threads.Value, 1, 64)
            : Math.Clamp(Environment.ProcessorCount / 2, 2, 12);

        _useGpu = useGpu;
        ConfigureRuntime(useGpu);
    }

    /// <summary>
    /// 选原生库：有 Vulkan 版 whisper 就把 Vulkan 排在 CPU 前面（NVIDIA / AMD / Intel 共用这一套），
    /// 没有就是纯 CPU。原生库放在 &lt;root&gt;\runtimes\vulkan\win-x64，WhisperRuntimeInfo 负责找到根目录。
    /// </summary>
    private static void ConfigureRuntime(bool useGpu)
    {
        var order = new List<RuntimeLibrary>();

        if (useGpu && WhisperRuntimeInfo.VulkanAvailable && WhisperRuntimeInfo.VulkanLibraryFolder is { } folder)
        {
            order.Add(RuntimeLibrary.Vulkan);
            // Whisper.net 1.9.1 只取 LibraryPath 的目录部分，再去拼 runtimes\vulkan\win-x64，
            // 所以这里给根目录下的一个文件名，让它算出根目录（不要求这个文件真的存在）。
            RuntimeOptions.LibraryPath = Path.Combine(folder, "whisper.dll");
        }

        order.Add(RuntimeLibrary.Cpu);
        order.Add(RuntimeLibrary.CpuNoAvx);
        RuntimeOptions.RuntimeLibraryOrder = order;
    }

    /// <summary>GPU 后端加载失败（缺 cudart、驱动不支持之类）时退回纯 CPU 再试一次。</summary>
    private static void ConfigureCpuOnly()
    {
        RuntimeOptions.LibraryPath = null;
        RuntimeOptions.RuntimeLibraryOrder = new List<RuntimeLibrary>
        {
            RuntimeLibrary.Cpu,
            RuntimeLibrary.CpuNoAvx,
        };
    }

    private WhisperFactory CreateFactory()
    {
        lock (RuntimeLock)
        {
            ConfigureRuntime(_useGpu);
            try
            {
                return WhisperFactory.FromPath(_modelPath);
            }
            catch when (_useGpu && WhisperRuntimeInfo.VulkanAvailable)
            {
                // Vulkan 那套 dll 在但加载不起来（缺运行库、驱动太旧）：退回 CPU，不把识别带崩
                ConfigureCpuOnly();
                return WhisperFactory.FromPath(_modelPath);
            }
        }
    }

    public string Name => $"本地 Whisper ({ModelName})";

    private string ModelName => Path.GetFileNameWithoutExtension(_modelPath).Replace("ggml-", string.Empty);

    public Task<AsrResult> TranscribeAsync(
        string wavPath,
        AsrOptions options,
        IProgress<AsrProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => TranscribeAsync(wavPath, options, progress, cancellationToken, null);

    /// <summary>带逐段回调的版本：每识别出一段就立刻交给调用方（流式字幕用）。</summary>
    public async Task<AsrResult> TranscribeAsync(
        string wavPath,
        AsrOptions options,
        IProgress<AsrProgress>? progress,
        CancellationToken cancellationToken,
        Action<AsrSegment>? onSegment)
    {
        _factory ??= CreateFactory();

        if (onSegment is not null)
            return await TranscribeChunkedAsync(wavPath, options, progress, cancellationToken, onSegment);

        using var processor = CreateProcessor(options);

        var segments = new List<AsrSegment>();
        var language = options.Language ?? "auto";
        var sw = Stopwatch.StartNew();

        await using var stream = File.OpenRead(wavPath);

        await foreach (var result in processor.ProcessAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var text = (result.Text ?? string.Empty).Trim();
            if (text.Length > 0)
            {
                language = string.IsNullOrEmpty(result.Language) ? language : result.Language;
                var segment = new AsrSegment(
                    text,
                    result.Start.TotalSeconds,
                    result.End.TotalSeconds);
                segments.Add(segment);
                onSegment?.Invoke(segment);
            }

            if (stream.Length > 0)
            {
                var fraction = Math.Clamp(stream.Position / (double)stream.Length, 0, 1);
                progress?.Report(new AsrProgress(fraction, $"识别中… {fraction * 100:0}%"));
            }
        }

        sw.Stop();
        progress?.Report(new AsrProgress(1, $"识别完成，用时 {sw.Elapsed.TotalSeconds:0.0}s"));
        return new AsrResult(language, segments);
    }

    private WhisperProcessor CreateProcessor(AsrOptions options)
    {
        var builder = _factory!.CreateBuilder()
            .WithThreads(_threads)
            .WithSegmentEventHandler(segment => { });

        var language = options.Language?.Trim();
        if (string.IsNullOrWhiteSpace(language) ||
            string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            // Whisper.net 的 WithLanguageDetection() 在这里会按英语转写；传 "auto" 才会真正检测语言
            builder = builder.WithLanguage("auto");
        }
        else
        {
            builder = builder.WithLanguage(language);
        }

        if (!string.IsNullOrWhiteSpace(options.InitialPrompt))
            builder = builder.WithPrompt(options.InitialPrompt);

        return builder.Build();
    }

    /// <summary>
    /// 流式模式：把音频按十秒级切成小片，同一套已加载的模型逐片识别，
    /// 每片识别完立刻把段落交给回调（Whisper.net 对整段音频只在全部算完后才吐段，达不到边识别边出字幕）。
    /// 切片点选在附近最安静的一小段，尽量避免把词切开；每片把上一片末尾文本作为上下文提示，
    /// 让跨片断句更连贯（按片重建 processor，模型本身仍只加载一次）。
    /// </summary>
    private async Task<AsrResult> TranscribeChunkedAsync(
        string wavPath,
        AsrOptions options,
        IProgress<AsrProgress>? progress,
        CancellationToken cancellationToken,
        Action<AsrSegment> onSegment)
    {
        var pcm = WavPcm.ReadPcm16(wavPath);
        var totalSamples = pcm.Length / 2;
        if (totalSamples == 0)
            return new AsrResult(options.Language ?? "auto", Array.Empty<AsrSegment>());

        var rate = AudioExtractor.SampleRate;
        var chunks = PlanChunks(pcm, rate, 15.0);
        var basePrompt = string.IsNullOrWhiteSpace(options.InitialPrompt)
            ? null
            : options.InitialPrompt!.Trim();
        var history = new StringBuilder();
        const int MaxContextChars = 24;

        var segments = new List<AsrSegment>();
        var language = options.Language ?? "auto";
        var sw = Stopwatch.StartNew();

        foreach (var (from, to) in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var count = to - from;
            if (count <= 0)
                continue;

            var offset = from / (double)rate;
            var chunkSeconds = count / (double)rate;
            var buffer = ToFloatSamples(pcm, from, count);
            var prompt = BuildChunkPrompt(basePrompt, history.ToString());
            var chunkOptions = prompt is null ? options : options with { InitialPrompt = prompt };
            var chunk = await RecognizeChunkAsync(chunkOptions, buffer, offset, cancellationToken).ConfigureAwait(false);
            if (prompt is not null && !ChunkFits(chunk.Segments, offset, chunkSeconds))
            {
                // 上下文提示偶尔会让模型在片尾循环并给出越界时间戳：去掉上下文再识别一次，
                // 仍越界则把时间戳夹回本片范围，保证后续片段的时间轴不被挤乱。
                chunk = await RecognizeChunkAsync(options, buffer, offset, cancellationToken).ConfigureAwait(false);
            }

            if (!string.IsNullOrEmpty(chunk.Language))
                language = chunk.Language;

            foreach (var segment in chunk.Segments)
            {
                var start = Math.Clamp(segment.Start, offset, offset + chunkSeconds);
                var end = Math.Clamp(segment.End, start, offset + chunkSeconds);
                var fixedSegment = new AsrSegment(segment.Text, start, end);
                segments.Add(fixedSegment);
                onSegment(fixedSegment);
            }

            if (chunk.Text.Length > 0)
            {
                history.Append(chunk.Text);
                if (history.Length > MaxContextChars)
                    history.Remove(0, history.Length - MaxContextChars);
            }

            var fraction = Math.Clamp(to / (double)totalSamples, 0, 1);
            progress?.Report(new AsrProgress(fraction, $"识别中… {fraction * 100:0}%"));
        }

        sw.Stop();
        progress?.Report(new AsrProgress(1, $"识别完成，用时 {sw.Elapsed.TotalSeconds:0.0}s"));
        return new AsrResult(language, segments);
    }

    /// <summary>识别一个音频片段并收集结果；不直接回调，交给调用方校验后再发出。</summary>
    private async Task<(List<AsrSegment> Segments, string Text, string? Language)> RecognizeChunkAsync(
        AsrOptions options,
        float[] buffer,
        double offset,
        CancellationToken cancellationToken)
    {
        using var processor = CreateProcessor(options);
        var segments = new List<AsrSegment>();
        var text = new StringBuilder();
        string? language = null;
        await foreach (var result in processor.ProcessAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var raw = result.Text ?? string.Empty;
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
                continue;
            if (!string.IsNullOrEmpty(result.Language))
                language = result.Language;
            segments.Add(new AsrSegment(trimmed, offset + result.Start.TotalSeconds, offset + result.End.TotalSeconds));
            text.Append(raw);
        }

        return (segments, text.ToString(), language);
    }

    /// <summary>片段时间戳是否落在本片范围内（留 0.5 秒余量）；越界通常说明模型陷入了循环。</summary>
    private static bool ChunkFits(IReadOnlyList<AsrSegment> segments, double offset, double chunkSeconds)
    {
        var limit = offset + chunkSeconds + 0.5;
        foreach (var segment in segments)
        {
            if (segment.End > limit || segment.Start > limit || segment.End < segment.Start)
                return false;
        }

        return true;
    }

    /// <summary>把用户给的初始提示和上一片末尾文本拼成这一片的上下文提示。</summary>
    private static string? BuildChunkPrompt(string? basePrompt, string history)
    {
        var tail = history.Trim();
        if (tail.Length == 0)
            return basePrompt;
        if (string.IsNullOrWhiteSpace(basePrompt))
            return tail;
        return $"{basePrompt} {tail}";
    }

    private static float[] ToFloatSamples(byte[] pcm, int fromSample, int count)
    {
        var buffer = new float[count];
        for (var i = 0; i < count; i++)
        {
            var index = (fromSample + i) * 2;
            if (index + 1 >= pcm.Length)
                break;
            buffer[i] = BitConverter.ToInt16(pcm, index) / 32768f;
        }

        return buffer;
    }

    /// <summary>按目标时长切片；边界在目标前后 1.5 秒内找最安静的 20ms 窗口。</summary>
    private static List<(int From, int To)> PlanChunks(byte[] pcm, int sampleRate, double chunkSeconds)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
        var total = samples.Length;
        var result = new List<(int From, int To)>();
        var targetSamples = Math.Max(sampleRate, (int)(chunkSeconds * sampleRate));
        var window = Math.Max(1, sampleRate / 50);
        var margin = (int)(1.5 * sampleRate);
        var minChunk = sampleRate * 5;
        var pos = 0;

        while (pos < total)
        {
            var target = pos + targetSamples;
            if (target >= total - window)
            {
                result.Add((pos, total));
                break;
            }

            var from = Math.Max(pos + minChunk, target - margin);
            var to = Math.Min(total - window, target + margin);
            var cut = to > from ? FindQuietCut(samples, from, to, window) : Math.Min(total, target);
            if (cut <= pos || cut >= total)
                cut = Math.Min(total, target);
            if (cut <= pos)
                break;

            result.Add((pos, cut));
            pos = cut;
        }

        return result;
    }

    private static int FindQuietCut(ReadOnlySpan<short> samples, int from, int to, int window)
    {
        var best = from;
        var bestPeak = int.MaxValue;
        for (var i = Math.Max(0, from); i <= to && i + window <= samples.Length; i += window)
        {
            var peak = 0;
            for (var j = 0; j < window; j++)
            {
                var value = Math.Abs((int)samples[i + j]);
                if (value > peak)
                    peak = value;
            }

            if (peak < bestPeak)
            {
                bestPeak = peak;
                best = i;
                if (peak == 0)
                    break;
            }
        }

        return best;
    }

    public void Dispose()
    {
        _factory?.Dispose();
        _factory = null;
    }
}
