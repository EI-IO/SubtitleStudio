using System.Text.Json;

namespace SubtitleStudio.Core.Projects;

/// <summary>一条音轨的识别断点：模型/素材标识 + 已识别出的原始段，再次识别时接着往后跑。</summary>
public sealed class RecognitionCheckpoint
{
    public string ModelKey { get; set; } = string.Empty;

    public string MediaKey { get; set; } = string.Empty;

    /// <summary>下次从这一段秒数开始识别（通常是最后一段的结束时间）。</summary>
    public double ResumeSeconds { get; set; }

    /// <summary>这条音轨是否已经完整识别过；完成后下次识别会从头来。</summary>
    public bool Complete { get; set; }

    public string? Language { get; set; }

    /// <summary>原始识别段（尚未经过幻觉过滤/标点/断句），恢复时在此基础上继续累加。</summary>
    public List<RecognitionCheckpointSegment> Segments { get; set; } = new();
}

public sealed class RecognitionCheckpointSegment
{
    public string Text { get; set; } = string.Empty;

    public double Start { get; set; }

    public double End { get; set; }
}

/// <summary>断点文件：放在工程目录下的 .checkpoints 里，每个工程（或无工程时的素材）一个 json。</summary>
public static class RecognitionCheckpointStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string Folder => Path.Combine(ProjectStore.Root, ".checkpoints");

    public static Dictionary<int, RecognitionCheckpoint> Load(string key)
    {
        try
        {
            var path = PathOf(key);
            if (!File.Exists(path))
                return new Dictionary<int, RecognitionCheckpoint>();

            var map = JsonSerializer.Deserialize<Dictionary<int, RecognitionCheckpoint>>(File.ReadAllText(path), Options)
                      ?? new Dictionary<int, RecognitionCheckpoint>();
            foreach (var checkpoint in map.Values)
                checkpoint.Segments ??= new List<RecognitionCheckpointSegment>();
            return map;
        }
        catch
        {
            // 断点文件坏了/读不到就当没有，下次识别从头来
            return new Dictionary<int, RecognitionCheckpoint>();
        }
    }

    public static void Save(string key, Dictionary<int, RecognitionCheckpoint> map)
    {
        Directory.CreateDirectory(Folder);
        var path = PathOf(key);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(map, Options));
        File.Move(temp, path, overwrite: true);
    }

    public static void Delete(string key)
    {
        try
        {
            var path = PathOf(key);
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 删不掉不影响主流程
        }
    }

    private static string PathOf(string key)
    {
        if (string.IsNullOrWhiteSpace(key)
            || key.Contains("..", StringComparison.Ordinal)
            || key.IndexOfAny(['/', '\\', ':']) >= 0
            || key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("无效的断点标识。", nameof(key));
        }

        return Path.Combine(Folder, key + ".json");
    }
}
