using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using SubtitleStudio.App.Services;

namespace SubtitleStudio.App.Views;

/// <summary>
/// 校对快捷键：播放/暂停、上下选条、左右微调时间、删除、跳转、撤销重做。
/// 键位由 <see cref="Shortcuts"/> 统一管理（用户可在「快捷键」面板里改）。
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

        // Ctrl + 加号/减号：细调时间轴缩放（比工具栏按钮的每步 1.4 更细）
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            state.ZoomBy((e.Key is Key.OemPlus or Key.Add) ? 1.08 : 1 / 1.08);
            e.Handled = true;
            return;
        }

        var action = Shortcuts.Match(e.Key, e.KeyModifiers);
        if (action is null)
            return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var step = shift ? NudgeCoarse : NudgeFine;

        switch (action)
        {
            case ShortcutAction.TogglePlay:
                UiActions.SafeRun(Loc.T("Error.Playback"), () => state.TogglePlayAsync(), state);
                break;

            case ShortcutAction.PreviousCue:
                state.SelectRelativeCue(-1);
                break;

            case ShortcutAction.NextCue:
                state.SelectRelativeCue(1);
                break;

            case ShortcutAction.NudgeEarlier:
                state.NudgeSelectedCue(-step);
                break;

            case ShortcutAction.NudgeLater:
                state.NudgeSelectedCue(step);
                break;

            case ShortcutAction.NudgeEndEarlier:
                state.NudgeSelectedCueEnd(-step);
                break;

            case ShortcutAction.NudgeEndLater:
                state.NudgeSelectedCueEnd(step);
                break;

            case ShortcutAction.Undo:
                state.Undo();
                break;

            case ShortcutAction.Redo:
                state.Redo();
                break;

            case ShortcutAction.SeekToCueStart:
                state.SeekToSelectedCue();
                break;

            case ShortcutAction.DeleteCue:
                if (!state.RemoveSelectedCue())
                    return;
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

