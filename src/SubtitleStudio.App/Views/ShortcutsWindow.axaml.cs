using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SubtitleStudio.App.Services;

namespace SubtitleStudio.App.Views;

/// <summary>快捷键面板：列出所有可改键位，点右边那个键位按钮后按下新键就改掉。</summary>
public partial class ShortcutsWindow : Window
{
    private readonly Dictionary<ShortcutAction, Button> _buttons = new();
    private ShortcutAction? _capturing;

    public ShortcutsWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnCaptureKey, RoutingStrategies.Tunnel);
        BuildRows();
    }

    public static async Task ShowAsync(Window owner)
    {
        var window = new ShortcutsWindow();
        await window.ShowDialog(owner);
    }

    private void BuildRows()
    {
        foreach (var def in Shortcuts.Definitions)
        {
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Margin = new Thickness(0, 2, 0, 2)
            };

            var label = new TextBlock
            {
                Text = Loc.T(def.LabelKey),
                FontSize = 13,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };

            var button = new Button
            {
                Content = Shortcuts.Display(Shortcuts.Get(def.Action)),
                Padding = new Thickness(12, 4),
                MinWidth = 120,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
            };
            button.Click += (_, _) => BeginCapture(def.Action);
            Grid.SetColumn(button, 1);

            row.Children.Add(label);
            row.Children.Add(button);
            RowsPanel.Children.Add(row);
            _buttons[def.Action] = button;
        }
    }

    private void BeginCapture(ShortcutAction action)
    {
        _capturing = action;
        NoticeText.IsVisible = false;
        foreach (var (key, button) in _buttons)
            button.Content = key == action ? Loc.T("Shortcuts.Press") : Shortcuts.Display(Shortcuts.Get(key));
    }

    private void EndCapture()
    {
        _capturing = null;
        foreach (var (key, button) in _buttons)
            button.Content = Shortcuts.Display(Shortcuts.Get(key));
    }

    private void OnCaptureKey(object? sender, KeyEventArgs e)
    {
        if (_capturing is not { } action)
            return;

        // 只按了修饰键（Ctrl / Shift / Alt / Win）时继续等真正的那个键
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.None)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;

        // Esc 只算取消，不被当成键位绑上
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            EndCapture();
            return;
        }

        var mods = e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta);
        // 不带 Ctrl/Alt/Win 的键位不记 Shift：Shift 仍然是粗调
        if ((mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0)
            mods &= ~KeyModifiers.Shift;

        var gesture = new KeyGesture(e.Key, mods);
        if (Shortcuts.Conflict(action, gesture) is { } conflict)
        {
            NoticeText.Text = Loc.T("Shortcuts.Conflict", Loc.T(LabelKeyOf(conflict)), Shortcuts.Display(gesture));
            NoticeText.IsVisible = true;
            EndCapture();
            return;
        }

        Shortcuts.Set(action, gesture);
        EndCapture();
    }

    private static string LabelKeyOf(ShortcutAction action) =>
        Shortcuts.Definitions.First(def => def.Action == action).LabelKey;

    private void OnResetAll(object? sender, RoutedEventArgs e)
    {
        Shortcuts.ResetAll();
        EndCapture();
        NoticeText.Text = Loc.T("Shortcuts.ResetDone");
        NoticeText.IsVisible = true;
    }

    private void OnDone(object? sender, RoutedEventArgs e) => Close();
}

