using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using SubtitleStudio.App.Services;
using SubtitleStudio.App.ViewModels;

namespace SubtitleStudio.App.Controls;

/// <summary>时间轴的交互部分：切轨、跳转、平移、缩放、拖字幕块。</summary>
public sealed partial class TimelineControl
{
    private enum DragMode
    {
        None,
        Seek,
        Pan,
        MoveCue,
        ResizeStart,
        ResizeEnd,
        ResizeRegionStart,
        ResizeRegionEnd
    }

    private DragMode _mode = DragMode.None;
    private Point _dragOrigin;
    private double _dragValue;
    private CueItem? _dragCue;
    private double _cueStart0;
    private double _cueEnd0;
    private RegionItem? _dragRegion;
    private double _regionStart0;
    private double _regionEnd0;

    /// <summary>抓区域边界时，鼠标离竖线多近算抓住。</summary>
    private const double RegionEdgeGrab = 5;

    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor EdgeCursor = new(StandardCursorType.SizeWestEast);

    /// <summary>拖动字幕块时的活动范围：不能压到相邻字幕（按下时算好，拖动中别的块不动）。</summary>
    private double _cueMinStart;
    private double _cueMaxEnd;

    /// <summary>当前打开的字幕右键菜单；换位置再右键时先关掉它，避免多个菜单叠在一起。</summary>
    private ContextMenu? _cueMenu;

    /// <summary>这次拖动有没有记过撤销（同一次拖动只记一条）。</summary>
    private bool _moveUndoPushed;

    /// <summary>当前音轨上被点中的字幕块；顺带告诉调用方是不是抓在边缘。</summary>
    private CueItem? HitTestCue(AppState state, double x, out bool nearEdgeLeft, out bool nearEdgeRight)
    {
        nearEdgeLeft = nearEdgeRight = false;

        foreach (var cue in state.Cues)
        {
            var x0 = TimeToX(cue.Start);
            var x1 = TimeToX(cue.End);
            if (x < x0 - 3 || x > x1 + 3)
                continue;

            var width = Math.Max(6, x1 - x0);
            nearEdgeLeft = x <= x0 + EdgeGrab && width > EdgeGrab * 2;
            nearEdgeRight = x >= x1 - EdgeGrab && width > EdgeGrab * 2;
            return cue;
        }

        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var state = _hooked;
        if (state?.Media is null || state.Tracks.Count == 0)
            return;

        var pos = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        _dragOrigin = pos;
        Focus();

        // 左键/中键按到时间轴上时，右键菜单立即收起来（不等它自己淡出）
        if (!props.IsRightButtonPressed)
            _cueMenu?.Close();

        // 中键 / Alt+左键：平移时间轴
        if (props.IsMiddleButtonPressed || (props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt)))
        {
            _mode = DragMode.Pan;
            _dragValue = state.ScrollSeconds;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // 右键：字幕块上删除，空白处按点击时间新增
        if (props.IsRightButtonPressed)
        {
            ShowCueMenu(state, pos);
            e.Handled = true;
            return;
        }

        // 点哪条音轨就切到哪条：左侧列表和预览跟着换
        var row = RowFromY(pos.Y);
        if (row < 0 || row >= state.Tracks.Count)
        {
            BeginSeek(state, pos, e);
            return;
        }

        state.SelectTrack(state.Tracks[row]);

        // 自绘按钮（勾选 / 导出 / 删除）优先于字幕块和跳转
        if (TryHandleTrackButton(state, row, pos))
        {
            e.Handled = true;
            return;
        }

        if (InCueStrip(pos.Y) && TryBeginCueDrag(state, pos, e))
            return;

        if (TryBeginRegionDrag(state, pos, e))
            return;

        BeginSeek(state, pos, e);
    }

    /// <summary>点中轨道行右侧的自绘按钮：勾选框、导出该轨音频、删除整条音轨。</summary>
    private bool TryHandleTrackButton(AppState state, int row, Point pos)
    {
        var track = state.Tracks[row];
        if (!_hitRects.TryGetValue(track, out var rects))
            return false;

        if (rects.Check.Contains(pos))
        {
            track.ExportEnabled = !track.ExportEnabled;
            // 勾选决定播放/导出包含哪些音轨；已经解码好的混音作废，下次播放重新混
            state.InvalidatePlaybackMix();
            InvalidateVisual();
            return true;
        }

        // 删除先判：素材没有音轨时导出和删除共用同一个矩形，导出先命中会把删除吃掉
        if (rects.Delete.Contains(pos))
        {
            _ = DeleteTrackAsync(state, track);
            return true;
        }

        if (rects.Export.Contains(pos))
        {
            _ = ExportAudioAsync(state, track);
            return true;
        }

        return false;
    }

    /// <summary>按在字幕块上：中间拖动整块，左右边缘拉伸；活动范围在按下时一次算好。</summary>
    private bool TryBeginCueDrag(AppState state, Point pos, PointerPressedEventArgs e)
    {
        if (HitTestCue(state, pos.X, out var nearLeft, out var nearRight) is not { } cue)
            return false;

        state.SelectedCue = cue;
        _dragCue = cue;
        _cueStart0 = cue.Start;
        _cueEnd0 = cue.End;
        ClampCueDragRange(state, cue);

        _mode = nearRight ? DragMode.ResizeEnd : nearLeft ? DragMode.ResizeStart : DragMode.MoveCue;
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
        return true;
    }

    /// <summary>相邻字幕与媒体边界：拖过去会重叠或越出总时长，所以在这里把活动范围夹死。</summary>
    private void ClampCueDragRange(AppState state, CueItem cue)
    {
        _cueMinStart = state.Cues
            .Where(c => !ReferenceEquals(c, cue) && c.Start < cue.Start)
            .Select(c => c.End)
            .DefaultIfEmpty(0)
            .Max();
        var nextStart = state.Cues
            .Where(c => !ReferenceEquals(c, cue) && c.Start > cue.Start)
            .Select(c => (double?)c.Start)
            .Min();
        var mediaMax = state.Duration > 0 ? state.Duration : double.MaxValue;
        _cueMaxEnd = nextStart is { } ns ? Math.Min(ns, mediaMax) : mediaMax;
    }

    /// <summary>空白处按下 / 拖动 = 移动播放头。</summary>
    private void BeginSeek(AppState state, Point pos, PointerPressedEventArgs e)
    {
        _mode = DragMode.Seek;
        state.SeekTo(XToTime(pos.X));
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <summary>时间轴右键菜单：有字幕就删，没有就按点击位置新建。</summary>
    private void ShowCueMenu(AppState state, Point pos)
    {
        // 波形区右键也能用：「新建区域」不依赖字幕条
        var row = RowFromY(pos.Y);
        if (row < 0 || row >= state.Tracks.Count)
            return;

        state.SelectTrack(state.Tracks[row]);

        // 同一时间只留一个菜单：程序化 Open 不会自动关掉上一个
        _cueMenu?.Close();

        var menu = new ContextMenu();

        var undo = new MenuItem
        {
            Header = Loc.T("Timeline.Undo"),
            InputGesture = new KeyGesture(Key.Z, KeyModifiers.Control),
            IsEnabled = state.CanUndo,
        };
        undo.Click += (_, _) => state.Undo();
        menu.Items.Add(undo);

        var redo = new MenuItem
        {
            Header = Loc.T("Timeline.Redo"),
            InputGesture = new KeyGesture(Key.Y, KeyModifiers.Control),
            IsEnabled = state.CanRedo,
        };
        redo.Click += (_, _) => state.Redo();
        menu.Items.Add(redo);

        menu.Items.Add(new Separator());

        if (InCueStrip(pos.Y) && HitTestCue(state, pos.X, out _, out _) is { } cue)
        {
            state.SelectedCue = cue;
            var delete = new MenuItem { Header = Loc.T("Timeline.DeleteCue") };
            delete.Click += (_, _) => state.RemoveCue(cue);
            menu.Items.Add(delete);
        }
        else if (InCueStrip(pos.Y))
        {
            var time = XToTime(pos.X);
            var add = new MenuItem { Header = Loc.T("Timeline.AddCue") };
            add.Click += (_, _) => state.AddCueAt(time);
            menu.Items.Add(add);
        }

        // 导出区域：右键新建，右键落在区域上可以删掉它
        menu.Items.Add(new Separator());
        var regionTime = XToTime(pos.X);
        var addRegion = new MenuItem { Header = Loc.T("Timeline.AddRegion") };
        addRegion.Click += (_, _) => state.AddRegion(regionTime);
        menu.Items.Add(addRegion);

        if (RegionAt(state, pos.X) is { } region)
        {
            var deleteRegion = new MenuItem
            {
                Header = Loc.T("Timeline.DeleteRegion"),
            };
            deleteRegion.Click += (_, _) => state.RemoveRegion(region);
            menu.Items.Add(deleteRegion);
        }

        _cueMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_cueMenu, menu))
                _cueMenu = null;
        };
        menu.Open(this);
        InvalidateVisual();
    }

    /// <summary>抓在某个导出区域的左右边界上（竖线附近 5px）。</summary>
    private bool RegionEdgeAt(AppState state, Point pos, out RegionItem? region, out bool left)
    {
        region = null;
        left = false;
        if (state.Regions.Count == 0 || RowFromY(pos.Y) < 0)
            return false;

        foreach (var candidate in state.Regions)
        {
            var x0 = TimeToX(Math.Min(candidate.Start, candidate.End));
            var x1 = TimeToX(Math.Max(candidate.Start, candidate.End));
            if (Math.Abs(pos.X - x0) <= RegionEdgeGrab)
            {
                region = candidate;
                left = true;
                return true;
            }

            if (Math.Abs(pos.X - x1) <= RegionEdgeGrab)
            {
                region = candidate;
                left = false;
                return true;
            }
        }

        return false;
    }

    private bool TryBeginRegionDrag(AppState state, Point pos, PointerPressedEventArgs e)
    {
        if (!RegionEdgeAt(state, pos, out var region, out var left) || region is null)
            return false;

        _mode = left ? DragMode.ResizeRegionStart : DragMode.ResizeRegionEnd;
        _dragRegion = region;
        _regionStart0 = Math.Min(region.Start, region.End);
        _regionEnd0 = Math.Max(region.Start, region.End);
        _dragOrigin = pos;
        e.Pointer.Capture(this);
        e.Handled = true;
        return true;
    }

    /// <summary>某个屏幕横坐标落在哪个导出区域里（右键菜单用来删除区域）。</summary>
    private RegionItem? RegionAt(AppState state, double x)
    {
        var time = XToTime(x);
        foreach (var region in state.Regions)
        {
            if (time >= Math.Min(region.Start, region.End) && time <= Math.Max(region.Start, region.End))
                return region;
        }

        return null;
    }

    /// <summary>字幕块中间显示「移动」光标，左右边缘显示「拉伸」光标。</summary>
    private void UpdateCueCursor(AppState state, Point pos)
    {
        // 区域边界跨整列、更显眼，优先给拉伸光标
        if (RegionEdgeAt(state, pos, out _, out _))
        {
            Cursor = EdgeCursor;
            return;
        }

        var row = RowFromY(pos.Y);
        if (row < 0 || row >= state.Tracks.Count
            || !ReferenceEquals(state.Tracks[row], state.SelectedTrack)
            || !InCueStrip(pos.Y)
            || HitTestCue(state, pos.X, out var nearLeft, out var nearRight) is null)
        {
            Cursor = ArrowCursor;
            return;
        }

        Cursor = nearLeft || nearRight ? EdgeCursor : MoveCursor;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var state = _hooked;
        if (state is null)
            return;

        // 悬浮在哪条轨道，决定右边那个导出按钮露不露脸
        var pos = e.GetPosition(this);
        UpdateHover(state, pos.Y);

        if (_mode == DragMode.None)
        {
            UpdateCueCursor(state, pos);
            return;
        }

        // 第一次真的动到字幕时记一条撤销，一次拖动只记一条
        if (!_moveUndoPushed && _mode is DragMode.MoveCue or DragMode.ResizeStart or DragMode.ResizeEnd)
        {
            _moveUndoPushed = true;
            state.RecordCueMove();
        }

        switch (_mode)
        {
            case DragMode.Seek:
                state.SeekTo(XToTime(pos.X));
                break;

            case DragMode.Pan:
                state.ScrollSeconds = state.ClampScroll(_dragValue - (pos.X - _dragOrigin.X) / Pps);
                break;

            case DragMode.MoveCue when _dragCue is not null:
            {
                var duration = _cueEnd0 - _cueStart0;
                var start = Math.Clamp(
                    _cueStart0 + (pos.X - _dragOrigin.X) / Pps,
                    _cueMinStart,
                    Math.Max(_cueMinStart, _cueMaxEnd - duration));
                _dragCue.SetBounds(start, start + duration);
                state.SchedulePreview();
                break;
            }

            case DragMode.ResizeStart when _dragCue is not null:
                _dragCue.SetBounds(Math.Clamp(XToTime(pos.X), _cueMinStart, _cueEnd0 - 0.2), _cueEnd0);
                state.SchedulePreview();
                break;

            case DragMode.ResizeEnd when _dragCue is not null:
                _dragCue.SetBounds(_cueStart0, Math.Clamp(XToTime(pos.X), _cueStart0 + 0.2, _cueMaxEnd));
                state.SchedulePreview();
                break;

            case DragMode.ResizeRegionStart when _dragRegion is not null:
                _dragRegion.Start = Math.Clamp(XToTime(pos.X), 0, Math.Max(0, _regionEnd0 - 0.1));
                _dragRegion.End = Math.Max(_regionEnd0, 0.1);
                state.NotifyRegionsChanged();
                break;

            case DragMode.ResizeRegionEnd when _dragRegion is not null:
                _dragRegion.Start = Math.Max(0, _regionStart0);
                _dragRegion.End = Math.Clamp(XToTime(pos.X), _dragRegion.Start + 0.1, Math.Max(_dragRegion.Start + 0.1, state.Duration));
                state.NotifyRegionsChanged();
                break;
        }

        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var hadDrag = _mode != DragMode.None;
        _mode = DragMode.None;
        _moveUndoPushed = false;
        _dragCue = null;
        _dragRegion = null;
        e.Pointer.Capture(null);

        // 松手后刻度尺下的时间提示要立刻消失，否则会一直浮在那里
        if (hadDrag)
            InvalidateVisual();
    }

    /// <summary>删除整条音轨（连同它的字幕），先二次确认。</summary>
    private async Task DeleteTrackAsync(AppState state, TrackItem track)
    {
        try
        {
            var ok = await Dialogs.ConfirmAsync(
                Dialogs.OwnerOf(this),
                Loc.T("Tracks.Delete.Title"),
                Loc.T("Tracks.Delete.Message", track.Info.Number, track.Cues.Count),
                Loc.T("Tracks.Delete.Yes"),
                Loc.T("Tracks.Delete.Cancel"));
            if (!ok)
                return;

            var name = track.Info.Number;
            var remaining = state.RemoveTrack(track);
            InvalidateVisual();

            if (remaining == 0)
                state.Status = Loc.T("Status.TrackDeleted", name);
            else
                state.Status = Loc.T("Status.TrackDeletedRemaining", name, remaining);
        }
        catch (Exception ex)
        {
            state.ReportError(Loc.T("Error.DeleteTrack", ex.Message));
        }
    }

    private static async Task ExportAudioAsync(AppState state, TrackItem track)
    {
        try
        {
            await state.ExportTrackAudioAsync(track);
        }
        catch (Exception ex)
        {
            state.ReportError(Loc.T("Error.ExportAudio", ex.Message));
        }
    }

    /// <summary>记录鼠标正在哪条轨道上，变化时重画（导出按钮跟着出现/消失）。</summary>
    private void UpdateHover(AppState state, double y)
    {
        var row = RowFromY(y);
        TrackItem? hovered = null;
        if (row >= 0 && row < state.Tracks.Count)
            hovered = state.Tracks[row];

        if (ReferenceEquals(hovered, _hoverTrack))
            return;

        _hoverTrack = hovered;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_hoverTrack is null)
            return;

        _hoverTrack = null;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        var state = _hooked;
        if (state is null)
            return;

        var pos = e.GetPosition(this);

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            // 以红线（播放头）为锚缩放：缩放前后播放头在屏幕上的横坐标不变；滚轮增量连续，缩放也连续
            var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            state.ZoomBy(Math.Pow(1.15, delta));
        }
        else
        {
            var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            state.ScrollSeconds = state.ClampScroll(state.ScrollSeconds - delta * 120 / Pps);
        }

        e.Handled = true;
        InvalidateVisual();
    }
}
