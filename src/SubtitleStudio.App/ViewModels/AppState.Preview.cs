using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Export;

namespace SubtitleStudio.App.ViewModels;

/// <summary>预览与视图缩放：字幕外观改动、播放头移动都通过这里重画预览。</summary>
public sealed partial class AppState
{
    /// <summary>渲染节流：连续拖动时只在停下来 80ms 后重画一次。</summary>
    private DispatcherTimer? _previewTimer;

    private SubtitleLayerRenderer? _renderer;

    /// <summary>渲染器的画布尺寸与缩放；字幕样式或清晰度改了要重建渲染器。</summary>
    private (int W, int H) _rendererSize;

    private double _rendererScale;

    public void Initialize()
    {
        _previewTimer?.Stop();
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer!.Stop();
            RenderPreview();
        };
        // 渲染器不在建了：RenderPreview 会按视频分辨率懒建/重建

        // 从磁盘读到的设置要落到界面上（上次选的后端、本地模型）
        // 自定义提供商可能已被删（配置在别的机器上改过），指着空气就回退到本地
        if (Settings.Backend == Core.Asr.AsrBackend.Custom && Settings.ActiveCustomProvider() is null)
            Settings.Backend = Core.Asr.AsrBackend.Local;
        Backend = Settings.Backend;
        RefreshModels();
        OnPropertyChanged(nameof(ModelLabel));
        AudioInfo = DescribeBackend();

        // 上次退出时没下完的模型接着续传（.part 还在），进度在设置窗口里看
        var resumed = ModelDownloads.ResumeIncomplete();
        if (resumed > 0)
            Status = Loc.T("Status.ResumeDownloads", resumed);

        RenderPreview();
    }

    /// <summary>关窗前放掉预览渲染器和节流定时器（原生资源不归 GC 管）。</summary>
    public void DisposePreview()
    {
        _previewTimer?.Stop();
        _previewTimer = null;

        _renderer?.Dispose();
        _renderer = null;
    }

    partial void OnCurrentTimeChanged(double value)
    {
        // 时间轴顶部的「播放头 x.xx s」读数跟着当前时间走；以前只重排预览，
        // 读数要等切换语言才刷新，看起来一直停在 0.00s。
        OnPropertyChanged(nameof(PlayheadText));
        SchedulePreview();
    }

    partial void OnPreviewImageChanged(Bitmap? oldValue, Bitmap? newValue) => oldValue?.Dispose();

    /// <summary>字幕样式变了，重画预览。</summary>
    public void InvalidateStyle()
    {
        OnPropertyChanged(nameof(ExportLayoutHint));
        SchedulePreview();
    }

    public void SchedulePreview()
    {
        if (_previewTimer is null)
            return;

        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private void RenderPreview()
    {
        // 画布跟导出画布一致：宽度贴最长一行、高度贴行数，所以预览里的字号就是导出后的真实像素
        var cues = CueModels();
        var visible = cues.Where(c => c.Start <= CurrentTime && c.End > CurrentTime).ToList();
        var layout = OverlayLayout.Measure(visible.Count > 0 ? visible : cues, Style, Quality.Value, EffectiveScale);
        var size = (layout.Width, layout.Height);
        if (_renderer is null || _rendererSize != size || Math.Abs(_rendererScale - layout.Scale) > 0.0001)
        {
            // SKBitmap/SKCanvas/SKPaint 都是原生资源，换画布时先把旧的放掉，否则边播边涨内存
            _renderer?.Dispose();
            _renderer = new SubtitleLayerRenderer(layout.Width, layout.Height, layout.Scale, true);
            _rendererSize = size;
            _rendererScale = layout.Scale;
        }

        try
        {
            var png = _renderer.RenderToPng(cues, Style, CurrentTime);
            using var stream = new MemoryStream(png);
            PreviewImage = new Bitmap(stream);
            OnPropertyChanged(nameof(PreviewWidth));
            OnPropertyChanged(nameof(PreviewHeight));
        }
        catch
        {
            // 预览失败不应打断编辑
        }
    }

    /// <summary>缩放时间轴，以红线（播放头）为锚点：缩放前后播放头在屏幕上的横坐标不变。</summary>
    public void ZoomBy(double factor)
    {
        var before = PixelsPerSecond;
        var next = Math.Clamp(before * factor, 8, 1200);

        if (Math.Abs(next - before) < 0.001)
            return;

        var anchorTime = CurrentTime;
        var anchorX = (anchorTime - ScrollSeconds) * before;

        PixelsPerSecond = next;
        ScrollSeconds = ClampScroll(anchorTime - anchorX / next);
    }

    /// <summary>时间轴最多能往后滚到这里：音频末尾刚好离开左侧可见区（与缩放比例无关）。</summary>
    public double MaxScrollSeconds => Math.Max(0, Duration);

    /// <summary>把时间轴滚动位置夹在有效范围内。</summary>
    public double ClampScroll(double seconds) => Math.Clamp(seconds, 0, MaxScrollSeconds);

    /// <summary>把整条时间轴缩放到可视宽度。</summary>
    public void FitZoom(double viewWidth = 900)
    {
        if (Duration <= 0.1)
        {
            PixelsPerSecond = 100;
            return;
        }

        PixelsPerSecond = Math.Clamp((viewWidth - 24) / Duration, 8, 600);
        ScrollSeconds = 0;
    }

    /// <summary>跳到某个时间点，并选中该处的字幕；正在播放时声音也会跟着跳过去。</summary>
    public void SeekTo(double seconds)
    {
        var max = Math.Max(0, Duration - 0.01);
        CurrentTime = Math.Clamp(seconds, 0, max);

        // 播放中拖红线必须同步播放位置，否则播放定时器每 80ms 就把播放头拉回原处
        if (_playback.IsPlaying && CurrentTime < _playback.Duration)
            _playback.Position = CurrentTime;

        // 只认「入点已过、未过出点」的那条，避免跳进空隙时选中上一条
        SelectedCue = Cues.FirstOrDefault(c => CurrentTime >= c.Start && CurrentTime <= c.End);
    }
}
