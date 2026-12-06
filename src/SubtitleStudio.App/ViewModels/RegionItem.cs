namespace SubtitleStudio.App.ViewModels;

/// <summary>时间轴上的一个导出区域：左右两条深蓝竖线之间的浅蓝片段。</summary>
public sealed class RegionItem
{
    public double Start { get; set; }

    public double End { get; set; }

    public double Duration => Math.Max(0, End - Start);
}