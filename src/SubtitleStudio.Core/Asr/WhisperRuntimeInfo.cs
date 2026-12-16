namespace SubtitleStudio.Core.Asr;

/// <summary>
/// 本机能不能用 Vulkan 跑 whisper：只看原生库文件，不真正加载。
/// Whisper.net 1.9.1 会在 LibraryPath 所在目录下面找 runtimes\vulkan\win-x64，
/// 所以原生库统一放在 &lt;root&gt;\runtimes\vulkan\win-x64（whisper.dll、ggml-vulkan-whisper.dll 等）。
/// </summary>
public static class WhisperRuntimeInfo
{
    private const string VulkanLib = "ggml-vulkan-whisper.dll";

    private static bool? _vulkanLoader;
    private static string? _vulkanFolder;
    private static bool _scanned;

    /// <summary>系统里有没有 Vulkan 运行时（vulkan-1.dll）；显卡驱动一般会自带。</summary>
    public static bool VulkanLoaderPresent => _vulkanLoader ??= DetectVulkanLoader();

    /// <summary>Vulkan 版 whisper 原生库的根目录（真正 dll 在它下面的 runtimes\vulkan\win-x64）；没装就是 null。</summary>
    public static string? VulkanLibraryFolder { get { Scan(); return _vulkanFolder; } }

    public static bool VulkanAvailable => VulkanLibraryFolder is not null;

    /// <summary>有 Vulkan 版原生库时才谈得上 GPU 加速。</summary>
    public static bool GpuAvailable => VulkanAvailable;

    /// <summary>
    /// 应用内下载组件的安装根目录：放在用户数据目录里，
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

    /// <summary>原生库实际所在的目录：Whisper.net 1.9.1 固定按 runtimes\vulkan\win-x64 的布局找。</summary>
    public static string VulkanRuntimeDirectory => RuntimeDirectory(InstallDirectory);

    /// <summary>给定根目录时，原生库应该放在哪个子目录。</summary>
    public static string RuntimeDirectory(string root) => Path.Combine(root, "runtimes", "vulkan", "win-x64");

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

        // 旧版本把 5 个 dll 平铺在根目录，Whisper.net 1.9.1 找不到它们；
        // 顺手挪进它要求的 runtimes\vulkan\win-x64，用户不用重新下载 35 MB。
        var custom = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_WHISPER_LIB");
        MigrateFlatLayout(InstallDirectory);
        if (!string.IsNullOrWhiteSpace(custom))
        {
            MigrateFlatLayout(custom);
            MigrateFlatLayout(Path.Combine(custom, "vulkan"));
        }
        MigrateFlatLayout(Path.Combine(AppContext.BaseDirectory, "whisper", "vulkan"));

        foreach (var dir in Roots())
        {
            if (HasBackend(dir))
            {
                _vulkanFolder = dir;
                return;
            }
        }
    }

    private static bool HasBackend(string root)
    {
        try
        {
            var dir = RuntimeDirectory(root);
            return Directory.Exists(dir)
                   && File.Exists(Path.Combine(dir, "whisper.dll"))
                   && File.Exists(Path.Combine(dir, VulkanLib));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>老布局（dll 直接铺在根目录）就地搬到 runtimes\vulkan\win-x64；搬不动就按没有处理。</summary>
    private static void MigrateFlatLayout(string root)
    {
        try
        {
            if (!Directory.Exists(root))
                return;
            if (!File.Exists(Path.Combine(root, "whisper.dll")) || !File.Exists(Path.Combine(root, VulkanLib)))
                return;

            var runtime = RuntimeDirectory(root);
            Directory.CreateDirectory(runtime);
            foreach (var dll in Directory.GetFiles(root, "*.dll"))
            {
                var destination = Path.Combine(runtime, Path.GetFileName(dll));
                try
                {
                    if (!File.Exists(destination))
                        File.Move(dll, destination);
                }
                catch
                {
                    // 单个文件搬不动就留着，后面按有没有完整库判断
                }
            }
        }
        catch
        {
            // 迁移失败就按没有处理
        }
    }

    /// <summary>候选根目录：先看用户指定的，再看程序里自带的。</summary>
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

        // 程序目录自带（runtimes\vulkan\win-x64 直接放在 exe 旁边）
        yield return baseDir;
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
