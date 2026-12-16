using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace SubtitleStudio.Core.Asr;

/// <summary>Vulkan 运行时组件的下载进度。</summary>
public sealed record RuntimeDownloadProgress(string SourceName, long Received, long Total, double Fraction);

/// <summary>
/// 按需下载 Whisper.net 的 Vulkan 版原生库（约 35 MB），装到用户可写目录，
/// 不跟着安装包分发，避免整个软件被撑大。多个镜像按顺序降级，全部失败才报错。
/// 包完整性用代码里固化的 SHA512 校验，不依赖网络取哈希。
/// </summary>
public static class WhisperRuntimeDownloader
{
    public const string PackageId = "Whisper.net.Runtime.Vulkan";
    public const string PackageVersion = "1.9.1";

    /// <summary>
    /// 与 <see cref="PackageVersion"/> 一一对应：换版本时这两行必须一起改，否则所有源都会校验失败。
    /// 官方 .sha512 地址实测 404，只有镜像能取到，所以直接把哈希固化在代码里，
    /// 校验不再依赖网络。格式是 128 位小写十六进制（SHA512 的 64 字节）。
    /// </summary>
    private const string ExpectedSha512Hex =
        "85161bae3efacb4f60dfcc1971c19bdc3bcd89e9a960caba65fe855ff80acf18d2d857f525e4d9fd7492b89d14814d77abf4c0b03fc697f0adbb43e635c16374";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    private static string PackageIdLower => PackageId.ToLowerInvariant();

    /// <summary>下载源，按顺序试。SUBTITLESTUDIO_RUNTIME_MIRRORS 可覆盖（分号分隔）。</summary>
    public static IReadOnlyList<DownloadSource> Sources
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_RUNTIME_MIRRORS");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                var list = custom
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select((url, i) => new DownloadSource($"镜像 {i + 1}", url))
                    .ToList();

                if (list.Count > 0)
                    return list;
            }

            var id = PackageIdLower;
            var file = $"{id}.{PackageVersion}.nupkg";
            return new[]
            {
                new DownloadSource("NuGet", $"https://api.nuget.org/v3-flatcontainer/{id}/{PackageVersion}/{file}"),
                new DownloadSource("NuGet v2", $"https://www.nuget.org/api/v2/package/{PackageId}/{PackageVersion}"),
                // 华为云的 PackageBaseAddress 就是这个 artifactory 前缀
                new DownloadSource("华为云镜像", $"https://mirrors.huaweicloud.com/artifactory/api/nuget/v3/nuget-remote/{id}/{PackageVersion}/{file}"),
            };
        }
    }

    private static int _running;

    /// <summary>同时只允许一个下载任务。</summary>
    public static bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>下载并解包到 <see cref="WhisperRuntimeInfo.VulkanRuntimeDirectory"/>；成功返回 true。</summary>
    public static async Task<bool> DownloadAsync(
        IProgress<RuntimeDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            return false;

        var errors = new List<string>();

        try
        {
            foreach (var source in Sources)
            {
                var temp = Path.Combine(Path.GetTempPath(), $"whisper-vulkan-{Guid.NewGuid():N}.nupkg");
                try
                {
                    await DownloadFileAsync(source, temp, progress, cancellationToken).ConfigureAwait(false);

                    // 与内置哈希逐字节比对，对不上直接换源
                    await VerifyAsync(temp, cancellationToken).ConfigureAwait(false);

                    Extract(temp, WhisperRuntimeInfo.VulkanRuntimeDirectory);
                    WhisperRuntimeInfo.Refresh();

                    if (!WhisperRuntimeInfo.VulkanAvailable)
                        throw new InvalidOperationException("解包后没找到 whisper 原生库");

                    return true;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{source.Name}: {ex.Message}");
                }
                finally
                {
                    try { File.Delete(temp); } catch { /* 删不掉无所谓 */ }
                }
            }

            throw new InvalidOperationException("所有镜像都下载失败：" + string.Join("；", errors));
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private static async Task DownloadFileAsync(DownloadSource source, string path,
        IProgress<RuntimeDownloadProgress>? progress, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source.UrlTemplate);
        request.Headers.UserAgent.ParseAdd("SubtitleStudio/1.0");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? 0;
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = File.Create(path);

        var buffer = new byte[1 << 16];
        long received = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0)
                break;

            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            received += read;
            progress?.Report(new RuntimeDownloadProgress(source.Name, received, total,
                total > 0 ? Math.Clamp(received / (double)total, 0, 1) : 0));
        }
    }

    /// <summary>用代码里固化的 SHA512 校验包：所有镜像下来的包过同一把尺子，不匹配就判这个源失败。</summary>
    private static async Task VerifyAsync(string packagePath, CancellationToken token)
    {
        string actual;
        await using (var stream = File.OpenRead(packagePath))
        {
            var hash = await SHA512.HashDataAsync(stream, token).ConfigureAwait(false);
            actual = Convert.ToHexStringLower(hash);
        }

        if (!string.Equals(actual, ExpectedSha512Hex, StringComparison.Ordinal))
            throw new InvalidDataException("包校验失败（SHA512 与内置哈希不匹配）");
    }

    /// <summary>
    /// nupkg 就是 zip：只挑 Windows x64 的 dll 铺平放进目标目录。
    /// 包里的目录既可能是 runtimes\<平台>，也可能是 build\<平台>，
    /// 所以按「路径里有平台段就必须是 win-x64」判断，避免别的架构同名 dll 互相覆盖。
    /// </summary>
    private static void Extract(string packagePath, string target)
    {
        Directory.CreateDirectory(target);

        using var archive = ZipFile.OpenRead(packagePath);
        foreach (var entry in archive.Entries)
        {
            if (!entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!IsWindowsX64(entry.FullName))
                continue;

            entry.ExtractToFile(Path.Combine(target, entry.Name), overwrite: true);
        }
    }

    /// <summary>路径里带平台目录时只接受 win-x64；完全平铺的条目照收。</summary>
    private static bool IsWindowsX64(string fullName)
    {
        var segments = fullName.Replace('\\', '/').ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries);

        // 托管程序集（lib/net10.0/Whisper.net.dll）不是原生库，别混进安装目录
        if (segments.Any(s => s == "lib" || (s.StartsWith("net", StringComparison.Ordinal) && s.Length > 3 && char.IsDigit(s[3]))))
            return false;

        var hasPlatform = segments.Any(IsPlatformSegment);
        if (!hasPlatform)
            return true;

        return segments.Any(s => s == "win-x64");
    }

    private static bool IsPlatformSegment(string segment) =>
        segment is "win-x64" or "win-x86" or "win-arm64" or "win-arm"
        || segment.StartsWith("linux", StringComparison.Ordinal)
        || segment.StartsWith("osx", StringComparison.Ordinal)
        || segment.StartsWith("macos", StringComparison.Ordinal)
        || segment.StartsWith("android", StringComparison.Ordinal)
        || segment.StartsWith("ios", StringComparison.Ordinal)
        || segment.StartsWith("maccatalyst", StringComparison.Ordinal)
        || segment.StartsWith("tvos", StringComparison.Ordinal);
}
