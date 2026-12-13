using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Models;

namespace SubtitleStudio.App.ViewModels;

/// <summary>
/// 撤销 / 重做：每次改动前把「所有音轨的字幕 + 选中位置」整份拍个快照。
/// 字幕量不大（几千条也就几 MB），整份快照比逐条记补丁简单得多，也不会漏记。
/// </summary>
public sealed partial class AppState
{
    /// <summary>单条字幕的快照值；不引用 CueItem，免得还原时把界面对象一起换掉。</summary>
    private readonly record struct CueSnapshot(double Start, double End, string Text);

    private sealed record EditorSnapshot(
        string Label, List<List<CueSnapshot>> Tracks, int TrackIndex, int CueIndex);

    /// <summary>撤销栈深度：够回退一整轮手改，又不至于把内存吃掉。</summary>
    private const int MaxUndoDepth = 100;

    /// <summary>撤销栈里字幕条目的总量上限：多音轨长片时只留最近几步。</summary>
    private const int MaxUndoCues = 400_000;

    private readonly List<EditorSnapshot> _undo = new();
    private readonly List<EditorSnapshot> _redo = new();
    private int _undoCues;

    private string _lastPushLabel = string.Empty;
    private object? _lastPushKey;
    private DateTime _lastPushAt = DateTime.MinValue;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>
    /// 改动前留快照。同一个动作（同 label、同 key）在 coalesceSeconds 内连发只记一条，
    /// 免得连续拖字幕或连续打字把撤销栈灌满。
    /// </summary>
    private void PushUndo(string label, double coalesceSeconds = 0, object? key = null)
    {
        var now = DateTime.UtcNow;
        if (coalesceSeconds > 0
            && string.Equals(label, _lastPushLabel, StringComparison.Ordinal)
            && (key is null || ReferenceEquals(key, _lastPushKey))
            && (now - _lastPushAt).TotalSeconds < coalesceSeconds)
        {
            _lastPushAt = now;
            return;
        }

        // 动过字幕就算有未保存改动（存盘后清掉）
        MarkDirty();

        AddUndoSnapshot(Capture(label));

        _redo.Clear();
        _lastPushLabel = label;
        _lastPushKey = key;
        _lastPushAt = now;
        NotifyUndoState();
    }

    /// <summary>拖动字幕前后调用：同一次拖动只记一条撤销。</summary>
    public void RecordCueMove() => PushUndo(Loc.T("Action.MoveCue"), 0.8);

    /// <summary>清空撤销/重做栈（切换工程或载入新素材时调用）。</summary>
    public void ClearUndo()
    {
        _undo.Clear();
        _redo.Clear();
        _undoCues = 0;
        ResetCoalesce();
        NotifyUndoState();
    }

    /// <summary>回退一步；栈空时只在状态栏说一句。</summary>
    public void Undo()
    {
        if (_undo.Count == 0)
        {
            Status = Loc.T("Status.UndoNone");
            return;
        }

        var snapshot = _undo[^1];
        var current = Capture(snapshot.Label);

        // 音轨数变了（删音轨本身没进撤销栈）就还原不了，这一步留在栈里不动
        if (!Restore(snapshot))
        {
            Status = Loc.T("Status.UndoNone");
            return;
        }

        _undo.RemoveAt(_undo.Count - 1);
        _undoCues -= CountCues(snapshot);
        _redo.Add(current);
        MarkDirty();
        ResetCoalesce();
        Status = Loc.T("Status.Undo", snapshot.Label);
        NotifyUndoState();
    }

    /// <summary>重做一步。</summary>
    public void Redo()
    {
        if (_redo.Count == 0)
        {
            Status = Loc.T("Status.RedoNone");
            return;
        }

        var snapshot = _redo[^1];
        var current = Capture(snapshot.Label);
        if (!Restore(snapshot))
        {
            _redo.RemoveAt(_redo.Count - 1);
            Status = Loc.T("Status.RedoNone");
            NotifyUndoState();
            return;
        }

        _redo.RemoveAt(_redo.Count - 1);
        AddUndoSnapshot(current);
        MarkDirty();
        ResetCoalesce();
        Status = Loc.T("Status.Redo", snapshot.Label);
        NotifyUndoState();
    }

    private void NotifyUndoState()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    /// <summary>撤销/重做之后不该再跟之前的编辑合并成一条。</summary>
    private void ResetCoalesce()
    {
        _lastPushAt = DateTime.MinValue;
        _lastPushKey = null;
        _lastPushLabel = string.Empty;
    }

    private void AddUndoSnapshot(EditorSnapshot snapshot)
    {
        _undo.Add(snapshot);
        _undoCues += CountCues(snapshot);

        // 超深度或超总量时从最老的一步开始丢，优先保住最近的编辑
        while (_undo.Count > MaxUndoDepth || (_undoCues > MaxUndoCues && _undo.Count > 1))
        {
            _undoCues -= CountCues(_undo[0]);
            _undo.RemoveAt(0);
        }
    }

    private static int CountCues(EditorSnapshot snapshot)
    {
        var total = 0;
        foreach (var track in snapshot.Tracks)
            total += track.Count;

        return total;
    }

    private EditorSnapshot Capture(string label)
    {
        var tracks = Tracks
            .Select(track => track.Cues.Select(cue => new CueSnapshot(cue.Start, cue.End, cue.Text)).ToList())
            .ToList();

        var trackIndex = SelectedTrack is null ? -1 : Tracks.IndexOf(SelectedTrack);
        var cueIndex = trackIndex >= 0 && SelectedCue is not null
            ? Tracks[trackIndex].Cues.IndexOf(SelectedCue)
            : -1;

        return new EditorSnapshot(label, tracks, trackIndex, cueIndex);
    }

    /// <summary>把快照写回界面；轨道数变了（删了音轨）就不还原——字幕和轨道对不上号。</summary>
    private bool Restore(EditorSnapshot snapshot)
    {
        // 轨道数对不上就不还原：字幕和轨道会错位
        if (snapshot.Tracks.Count != Tracks.Count)
            return false;

        for (var i = 0; i < Tracks.Count; i++)
        {
            var track = Tracks[i];
            var wanted = snapshot.Tracks[i];

            // 条数一样就原地改：选中的那块和列表滚动位置都留住
            if (track.Cues.Count == wanted.Count)
            {
                for (var j = 0; j < wanted.Count; j++)
                {
                    var cue = track.Cues[j];
                    var value = wanted[j];
                    if (cue.Start == value.Start && cue.End == value.End && cue.Text == value.Text)
                        continue;

                    cue.Apply(value.Start, value.End, value.Text);
                }

                continue;
            }

            track.Cues.Clear();
            foreach (var value in wanted)
                track.Cues.Add(NewCue(new SubtitleCue { Start = value.Start, End = value.End, Text = value.Text }));
        }

        if (snapshot.TrackIndex >= 0 && snapshot.TrackIndex < Tracks.Count)
        {
            var track = Tracks[snapshot.TrackIndex];
            SelectedTrack = track;
            SelectedCue = snapshot.CueIndex >= 0 && snapshot.CueIndex < track.Cues.Count
                ? track.Cues[snapshot.CueIndex]
                : track.Cues.FirstOrDefault();
        }

        NotifyCuesChanged();
        SchedulePreview();
        return true;
    }
}