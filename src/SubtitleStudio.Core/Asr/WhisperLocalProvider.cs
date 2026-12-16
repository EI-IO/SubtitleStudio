using System.Diagnostics;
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

        if (useGpu && WhisperRuntimeInfo.VulkanAvailable)
        {
            order.Add(RuntimeLibrary.Vulkan);
            // Whisper.net 1.9.1 只取 LibraryPath 的目录部分，再去拼 runtimes\vulkan\win-x64，
            // 所以这里给根目录下的一个文件名，让它算出根目录（不要求这个文件真的存在）。
            RuntimeOptions.LibraryPath = Path.Combine(WhisperRuntimeInfo.VulkanLibraryFolder, "whisper.dll");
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

    public async Task<AsrResult> TranscribeAsync(
        string wavPath,
        AsrOptions options,
        IProgress<AsrProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _factory ??= CreateFactory();

        var builder = _factory.CreateBuilder()
            .WithThreads(_threads)
            .WithSegmentEventHandler(segment => { });

        if (!string.IsNullOrWhiteSpace(options.Language) &&
            !string.Equals(options.Language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            builder = builder.WithLanguage(options.Language);
        }

        if (!string.IsNullOrWhiteSpace(options.InitialPrompt))
            builder = builder.WithPrompt(options.InitialPrompt);

        using var processor = builder.Build();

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
                segments.Add(new AsrSegment(
                    text,
                    result.Start.TotalSeconds,
                    result.End.TotalSeconds));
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

    public void Dispose()
    {
        _factory?.Dispose();
        _factory = null;
    }
}
