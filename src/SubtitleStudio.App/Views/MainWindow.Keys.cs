using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SubtitleStudio.App.Services;

namespace SubtitleStudio.App.Views;

/// <summary>
/// 校对快捷键：播放/暂停、上下选条、左右微调时间、删除、跳转、撤销重做。
/// 走隧道阶段（AddHandler 在构造里挂），面板里的按钮和列表不会先把空格、方向键吃掉；
/// 焦点落在可输入的控件上时全部让路。
/// </summary>
public partial class MainWindow
{
    /// <summary>左右键微调步长（秒）；按住 Shift 是粗调。</summary>
    private const double NudgeFine = 0.05;
    private const double NudgeCoarse = 0.5;

    private void OnShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || State is not { } state)
            return;

        // 正在打字 / 正在操作控件（包括复合控件内部模板子元素）：把键交回去
        if (IsInputControl(e.Source as Visual) || IsInputControl(FocusManager?.GetFocusedElement() as Visual))
            return;

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var step = shift ? NudgeCoarse : NudgeFine;

        switch (e.Key)
        {
            case Key.Space when !control && !alt:
                UiActions.SafeRun(Loc.T("Error.Playback"), () => state.TogglePlayAsync(), state);
                break;

            case Key.Up when !control && !alt:
                state.SelectRelativeCue(-1);
                break;

            case Key.Down when !control && !alt:
                state.SelectRelativeCue(1);
                break;

            case Key.Left when control:
                state.Undo();
                break;

            case Key.Right when control:
                state.Redo();
                break;

            case Key.Left when alt:
                state.NudgeSelectedCueEnd(-step);
                break;

            case Key.Right when alt:
                state.NudgeSelectedCueEnd(step);
                break;

            case Key.Left:
                state.NudgeSelectedCue(-step);
                break;

            case Key.Right:
                state.NudgeSelectedCue(step);
                break;

            case Key.Enter when !control && !alt:
                state.SeekToSelectedCue();
                break;

            case Key.Delete when !control && !alt:
                if (!state.RemoveSelectedCue())
                    return;
                break;

            case Key.Z when control:
                if (shift)
                    state.Redo();
                else
                    state.Undo();
                break;

            case Key.Y when control:
                state.Redo();
                break;

            default:
                return;
        }

        e.Handled = true;
    }

    private static bool IsInputControl(Visual? visual)
    {
        for (var v = visual; v is not null; v = v.GetVisualParent())
        {
            if (v is TextBox or NumericUpDown or ComboBox or Button or Slider or CheckBox)
                return true;
        }

        return false;
    }
}