using System.Text.Json;
using SubtitleStudio.Core.Models;

namespace SubtitleStudio.Core.Projects;

/// <summary>项目管理器列表里的一行：id、名字、素材路径、保存时间。</summary>
public sealed record ProjectEntry(string Id, string Name, string MediaPath, DateTime SavedAt);

/// <summary>工程读写：一个工程一个 .ssproj，全放在本地应用数据目录下。</summary>
public static class ProjectStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>工程目录：%LOCALAPPDATA%\SubtitleStudio\projects；自动化测试可用 SUBTITLESTUDIO_PROJECTS 覆盖。</summary>
    public static string Root { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        var custom = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_PROJECTS");
        if (!string.IsNullOrWhiteSpace(custom))
            return custom;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SubtitleStudio", "projects");
    }

    /// <summary>列出全部工程，最近保存的排前面；坏文件跳过不影响其它工程。</summary>
    public static IReadOnlyList<ProjectEntry> List()
    {
        var list = new List<ProjectEntry>();
        if (!Directory.Exists(Root))
            return list;

        foreach (var file in Directory.EnumerateFiles(Root, "*.ssproj"))
        {
            try
            {
                var document = JsonSerializer.Deserialize<ProjectDocument>(File.ReadAllText(file), Options);
                if (document is null)
                    continue;

                var id = Path.GetFileNameWithoutExtension(file);
                list.Add(new ProjectEntry(
                    id,
                    string.IsNullOrWhiteSpace(document.Name) ? id : document.Name,
                    document.MediaPath ?? string.Empty,
                    document.SavedAt));
            }
            catch (Exception)
            {
                // 手改坏或半截文件：列不出来就算了
            }
        }

        return list.OrderByDescending(entry => entry.SavedAt).ToList();
    }

    /// <summary>读一个工程；文件不存在或读不出来时返回 null。</summary>
    public static ProjectDocument? Load(string id)
    {
        try
        {
            var path = PathOf(id);
            if (!File.Exists(path))
                return null;

            var document = JsonSerializer.Deserialize<ProjectDocument>(File.ReadAllText(path), Options);
            if (document is null)
                return null;

            // 手改过的工程可能缺 Style / Tracks / Cues：补成默认值，别让打开时抛 NullReferenceException
            document.Style ??= CueStyle.Default;
            document.Tracks ??= new List<ProjectTrack>();
            foreach (var track in document.Tracks)
                track.Cues ??= new List<SubtitleCue>();

            return document;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>写工程；id 为空时新建一个，返回实际用的 id。</summary>
    public static string Save(string? id, ProjectDocument document)
    {
        Directory.CreateDirectory(Root);
        var key = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id;
        document.SavedAt = DateTime.Now;
        // 先写临时文件再改名：写到一半中断也不会留下半截 .ssproj
        var path = PathOf(key);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(document, Options));
        File.Move(temp, path, overwrite: true);
        return key;
    }

    /// <summary>删除工程文件。</summary>
    public static void Delete(string id)
    {
        try
        {
            var path = PathOf(id);
            if (File.Exists(path))
                File.Delete(path);
            RecognitionCheckpointStore.Delete("project-" + id);
        }
        catch (Exception)
        {
            // 删不掉就留在列表里，下次再试
        }
    }

    private static string PathOf(string id)
    {
        if (string.IsNullOrWhiteSpace(id)
            || id.Contains("..", StringComparison.Ordinal)
            || id.IndexOfAny(['/', '\\', ':']) >= 0
            || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("无效的工程标识。", nameof(id));
        }

        return Path.Combine(Root, id + ".ssproj");
    }
}