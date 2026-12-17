using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Media;
using SubtitleStudio.Core.Models;

namespace SubtitleStudio.App.ViewModels;

/// <summary>时间轴上的一个音轨：自带波形、字幕和识别状态，互不干扰。</summary>
public sealed partial class TrackItem : ObservableObject
{
    public TrackItem(AudioStreamInfo info)
    {
        Info = info;
        Cues.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCues));
            OnPropertyChanged(nameof(Label));
        };
    }

    public AudioStreamInfo Info { get; }

    public int Number => Info.Ordinal;

    /// <summary>「音轨 N」，状态栏和对话框里用（跟着语言切换）。</summary>
    public string LabelShort => Loc.T("Track.Number", Number);

    public string Label => Loc.T("Track.Label", LabelShort, Info.Codec, ChannelsText());

    public ObservableCollection<CueItem> Cues { get; } = new();

    public bool HasCues => Cues.Count > 0;

    [ObservableProperty] private WaveformData? _waveform;

    /// <summary>识别状态短句，例如「完成 · 12 条 · zh」。</summary>
    [ObservableProperty] private string _status = Loc.T("Track.Waiting");

    private string ChannelsText() => Info.Channels switch
    {
        <= 0 => Loc.T("Track.ChannelsUnknown"),
        1 => Loc.T("Track.ChannelsMono"),
        2 => Loc.T("Track.ChannelsStereo"),
        var channels => Loc.T("Track.ChannelsN", channels)
    };

    /// <summary>语言切换后重算拼出来的轨道名。</summary>
    public void ApplyLanguage()
    {
        OnPropertyChanged(nameof(LabelShort));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(Cues));
    }

    /// <summary>整段语言，识别完才有值。</summary>
    [ObservableProperty] private string? _language;

    [ObservableProperty] private double _progress;

    /// <summary>导入后预先抽好的 16kHz 单声道 wav；识别直接复用，没有就现场抽。</summary>
    public string? AudioPath { get; set; }

    /// <summary>上面那份缓存音轨抽的时候有没有降噪；用户改了降噪设置就得重抽。</summary>
    public bool AudioDenoised { get; set; }

    /// <summary>识别断点（未完成时再次识别会从 ResumeSeconds 接着跑）。</summary>
    public SubtitleStudio.Core.Projects.RecognitionCheckpoint? Checkpoint { get; set; }

    /// <summary>导出透明字幕视频时是否包含这条音轨。</summary>
    [ObservableProperty] private bool _exportEnabled = true;

    /// <summary>单独导出这条音轨的音频时的进度；-1 表示没在导出。</summary>
    [ObservableProperty] private double _audioProgress = -1;

    /// <summary>正在导出这条音轨的音频（防止重复点击）。</summary>
    public bool IsExportingAudio => AudioProgress >= 0;

    partial void OnAudioProgressChanged(double value) => OnPropertyChanged(nameof(IsExportingAudio));
}
