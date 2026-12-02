using SubtitleStudio.App.Services;

namespace SubtitleStudio.App.ViewModels;

/// <summary>校对用的细粒度编辑：键盘上下选条、左右微调时间、删除、跳转。</summary>
public sealed partial class AppState
{
    /// <summary>在当前音轨里上下挪一条字幕（delta = ±1）；到头就停在原地。</summary>
    public void SelectRelativeCue(int delta)
    {
        var cues = Cues;
        if (cues.Count == 0)
            return;

        var index = SelectedCue is null ? -1 : cues.IndexOf(SelectedCue);
        var next = index < 0
            ? (delta < 0 ? cues.Count - 1 : 0)
            : Math.Clamp(index + delta, 0, cues.Count - 1);

        SelectedCue = cues[next];

        // 播放头跟到这条字幕的开头：边听边校对标得准
        SeekTo(cues[next].Start);
    }

    /// <summary>把选中字幕整体平移 delta 秒：不越前一条的结尾，也不压后一条的开头。</summary>
    public void NudgeSelectedCue(double delta)
    {
        if (SelectedCue is not { } cue || SelectedTrack is not { } track)
            return;

        var duration = cue.End - cue.Start;
        var previousEnd = track.Cues
            .Where(c => !ReferenceEquals(c, cue) && c.End <= cue.Start + 0.001)
            .Select(c => c.End)
            .DefaultIfEmpty(0)
            .Max();
        var nextStart = track.Cues
            .Where(c => !ReferenceEquals(c, cue) && c.Start >= cue.End - 0.001)
            .Select(c => (double?)c.Start)
            .Min() ?? (Duration > 0 ? Duration : double.MaxValue);

        var lowest = Math.Max(0, previousEnd);
        var highest = Math.Max(lowest, nextStart - duration);
        var start = Math.Clamp(cue.Start + delta, lowest, highest);
        if (Math.Abs(start - cue.Start) < 0.0001)
            return;

        PushUndo(Loc.T("Action.MoveCue"), 0.8);
        cue.MoveTo(start, start + duration);
        SeekTo(start);
        NotifyCuesChanged();
        SchedulePreview();
    }

    /// <summary>只调选中字幕的结束时间（delta 秒）：最短 0.1 秒，不越过下一条。</summary>
    public void NudgeSelectedCueEnd(double delta)
    {
        if (SelectedCue is not { } cue || SelectedTrack is not { } track)
            return;

        var nextStart = track.Cues
            .Where(c => !ReferenceEquals(c, cue) && c.Start >= cue.End - 0.001)
            .Select(c => (double?)c.Start)
            .Min() ?? (Duration > 0 ? Duration : double.MaxValue);

        var lowest = cue.Start + 0.1;
        var end = Math.Clamp(cue.End + delta, lowest, Math.Max(lowest, nextStart));
        if (Math.Abs(end - cue.End) < 0.0001)
            return;

        PushUndo(Loc.T("Action.MoveCue"), 0.8);
        cue.SetBounds(cue.Start, end);
        NotifyCuesChanged();
        SchedulePreview();
    }

    /// <summary>删除选中字幕（Delete 键）；返回是否真的删掉了。</summary>
    public bool RemoveSelectedCue() => SelectedCue is { } cue && RemoveCue(cue);

    /// <summary>播放头跳到选中字幕的开头（Enter 键）。</summary>
    public void SeekToSelectedCue()
    {
        if (SelectedCue is { } cue)
            SeekTo(cue.Start);
    }
}