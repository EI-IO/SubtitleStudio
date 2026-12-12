using SubtitleStudio.Core.Models;

namespace SubtitleStudio.Core.Projects;

/// <summary>工程里的一条音轨：音轨序号 + 该轨字幕。</summary>
public sealed class ProjectTrack
{
    /// <summary>音轨序号（与 AudioStreamInfo.Ordinal 对应，从 1 开始）。</summary>
    public int Ordinal { get; set; }

    /// <summary>这条音轨上的字幕。</summary>
    public List<SubtitleCue> Cues { get; set; } = new();
}

/// <summary>存成 .ssproj 的工程：媒体路径 + 各音轨字幕 + 字幕样式。</summary>
public sealed class ProjectDocument
{
    /// <summary>工程名（项目管理器列表里显示的名字）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>素材的绝对路径；空字符串表示还没选素材。</summary>
    public string MediaPath { get; set; } = string.Empty;

    /// <summary>素材时长（秒）；素材丢失时按这个长度补等长静音轨道。</summary>
    public double DurationSeconds { get; set; }

    /// <summary>字幕样式。</summary>
    public CueStyle Style { get; set; } = CueStyle.Default;

    /// <summary>各音轨的字幕。</summary>
    public List<ProjectTrack> Tracks { get; set; } = new();

    /// <summary>上次保存时间（项目管理器按它倒序排）。</summary>
    public DateTime SavedAt { get; set; } = DateTime.Now;
}