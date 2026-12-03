using Avalonia.Controls;
using Avalonia.Interactivity;
using SubtitleStudio.App.Services;
using SubtitleStudio.App.ViewModels;
using SubtitleStudio.Core.Export;

namespace SubtitleStudio.App.Views;

/// <summary>预览面板视图：主按钮走默认 MKV 透明导出，下拉菜单按标签分发其余格式。</summary>
public partial class PreviewView : UserControl
{
    public PreviewView()
    {
        InitializeComponent();
    }

    private AppState? State => (DataContext as PreviewViewModel)?.State;

    private void OnExportDefault(object? sender, RoutedEventArgs e)
    {
        if (State is { } state)
            UiActions.SafeRun(Loc.T("Error.Export"), () => state.ExportOverlayAsync(OverlayFormat.MatroskaVp9Alpha), state);
    }

    private void OnUseSelectedRange(object? sender, RoutedEventArgs e)
    {
        State?.UseSelectedCueRange();
    }
    private void OnExportOverlay(object? sender, RoutedEventArgs e)
    {
        if (State is not { } state || sender is not MenuItem { Tag: string tag })
            return;

        var format = tag switch
        {
            "mkv" => OverlayFormat.MatroskaVp9Alpha,
            "mov" => OverlayFormat.MovProRes4444,
            "mp4" => OverlayFormat.Mp4H264,
            _ => OverlayFormat.MatroskaVp9Alpha
        };

        UiActions.SafeRun(Loc.T("Error.Export"), () => state.ExportOverlayAsync(format), state);
    }

    private void OnExportSubtitle(object? sender, RoutedEventArgs e)
    {
        if (State is not { } state || sender is not MenuItem { Tag: string tag })
            return;

        UiActions.SafeRun(Loc.T("Error.ExportSubtitles"), () => state.ExportSubtitlesAsync(tag), state);
    }
}
