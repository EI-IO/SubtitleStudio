namespace SubtitleStudio.Core.Asr;

/// <summary>
/// 本机能不能用 Vulkan 跑 whisper：只看原生库文件，不真正加载。
/// 原生库放在 whisper\vulkan（含 whisper.dll 与 ggml-vulkan-whisper.dll），
/// 搜索顺序是 SUBTITLESTUDIO_WHISPER_LIB、程序目录、runtimes\win-x64（兼容旧的手动放置）。
/// </summary>
public static class WhisperRuntimeInfo
{
    private const string VulkanLib = "ggml-vulkan-whisper.dll";

    private static bool? _vulkanLoader;
    private static string? _vulkanFolder;
    private static bool _scanned;

    /// <summary>系统里有没有 Vulkan 运行时（vulkan-1.dll）；显卡驱动一般会自带。</summary>
    public static bool VulkanLoaderPresent => _vulkanLoader ??= DetectVulkanLoader();

    /// <summary>Vulkan 版 whisper 原生库所在目录；没装就是 null。</summary>
    public static string? VulkanLibraryFolder { get { Scan(); return _vulkanFolder; } }

    public static bool VulkanAvailable => VulkanLibraryFolder is not null;

    /// <summary>有 Vulkan 版原生库时才谈得上 GPU 加速。</summary>
    public static bool GpuAvailable => VulkanAvailable;

    /// <summary>
    /// 应用内下载组件的安装目录：放在用户数据目录里，
    /// 因为安装到 Program Files / MSIX 时程序目录是只读的。
    /// </summary>
    public static string InstallDirectory
    {
        get
        {
            // 允许用环境变量指定（离线和测试时方便）
            var custom = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_WHISPER_LIB");
            if (!string.IsNullOrWhiteSpace(custom))
                return custom;

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var root = string.IsNullOrWhiteSpace(local)
                ? Path.Combine(Path.GetTempPath(), "subtitle-studio")
                : Path.Combine(local, "SubtitleStudio");

            return Path.Combine(root, "whisper", "vulkan");
        }
    }

    /// <summary>刚下载完组件后调用：丢掉缓存，重新扫描一次。</summary>
    public static void Refresh()
    {
        _scanned = false;
        _vulkanFolder = null;
        _vulkanLoader = null;
    }

    private static void Scan()
    {
        if (_scanned)
            return;

        _scanned = true;

        foreach (var dir in Roots())
        {
            if (HasBackend(dir))
            {
                _vulkanFolder = dir;
                return;
            }
        }
    }

    private static bool HasBackend(string dir)
    {
        try
        {
            return Directory.Exists(dir)
                   && File.Exists(Path.Combine(dir, "whisper.dll"))
                   && File.Exists(Path.Combine(dir, VulkanLib));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>候选目录：先看用户指定的，再看程序里自带的。</summary>
    private static IEnumerable<string> Roots()
    {
        var custom = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_WHISPER_LIB");
        var baseDir = AppContext.BaseDirectory;

        if (!string.IsNullOrWhiteSpace(custom))
        {
            yield return custom;
            yield return Path.Combine(custom, "vulkan");
        }

        // 应用内下载的组件装在这里
        yield return InstallDirectory;

        // 发布目录里：whisper\vulkan
        yield return Path.Combine(baseDir, "whisper", "vulkan");

        // 兼容直接丢在程序目录 / runtimes\win-x64 的老做法
        yield return baseDir;
        yield return Path.Combine(baseDir, "runtimes", "win-x64");
        yield return Path.Combine(baseDir, "runtimes", "win-x64", "native");
    }

    private static bool DetectVulkanLoader()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var candidates = new[]
        {
            Environment.SystemDirectory,
            Path.Combine(windows, "SysWOW64"),
            AppContext.BaseDirectory,
        };

        foreach (var dir in candidates)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "vulkan-1.dll")))
                    return true;
            }
            catch
            {
                // 读不了就当没有
            }
        }

        return false;
    }
}
