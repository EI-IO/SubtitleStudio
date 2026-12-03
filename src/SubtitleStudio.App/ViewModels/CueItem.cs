using CommunityToolkit.Mvvm.ComponentModel;
using SubtitleStudio.Core.Models;

namespace SubtitleStudio.App.ViewModels;

/// <summary>时间轴上的一条字幕，包一层以便界面绑定和编辑。</summary>
public sealed class CueItem : ObservableObject
{
    public CueItem(SubtitleCue model)
    {
        Model = model;
    }

    public SubtitleCue Model { get; }

    /// <summary>Preview 的子串拼接结果。列表滚动时这个属性每条每帧都被读，缓存起来省掉每次的字符串分配。</summary>
    private string? _preview;

    /// <summary>文本即将被写入（写入前触发）：撤销栈靠它留快照。</summary>
    public event EventHandler? TextEditing;

    /// <summary>文本被编辑时通知外层刷新预览与时间轴。</summary>
    public event EventHandler? Edited;

    public double Start => Model.Start;

    public double End => Model.End;

    public string Text
    {
        get => Model.Text;
        set
        {
            if (Model.Text == value)
                return;
            // 改之前先让撤销栈留快照（写进去之后再留就晚了）
            TextEditing?.Invoke(this, EventArgs.Empty);
            Model.Text = value ?? string.Empty;
            _preview = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Preview));
            Edited?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>列表里只显示中点时间：起止都摆出来太挤，中点足够定位这条字幕在时间轴上的位置。</summary>
    public string TimeLabel => Format((Model.Start + Model.End) / 2);

    public string Preview => _preview ??= Model.Text.Length <= 28 ? Model.Text : Model.Text[..28] + "…";

    public void MoveTo(double start, double end)
    {
        Model.Start = Math.Max(0, start);
        Model.End = Math.Max(Model.Start + 0.1, end);
        RefreshTime();
    }

    public void SetBounds(double start, double end)
    {
        Model.Start = Math.Max(0, start);
        Model.End = Math.Max(Model.Start + 0.1, end);
        RefreshTime();
    }

    /// <summary>整条写回（撤销/重做用）：时间与文本一起换，然后通知外层刷新。</summary>
    public void Apply(double start, double end, string text)
    {
        Model.Start = Math.Max(0, start);
        Model.End = Math.Max(Model.Start + 0.1, end);
        Model.Text = text ?? string.Empty;
        _preview = null;

        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Preview));
        RefreshTime();
        Edited?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshTime()
    {
        OnPropertyChanged(nameof(Start));
        OnPropertyChanged(nameof(End));
        OnPropertyChanged(nameof(TimeLabel));
    }

    private static string Format(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }
}
