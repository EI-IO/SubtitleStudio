using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SubtitleStudio.App.Views;

/// <summary>二次确认窗（删除工程这类不可恢复的操作）。</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow() => InitializeComponent();

    /// <summary>问一句要不要做；点确认返回 true。</summary>
    public static async Task<bool> AskAsync(Window owner, string title, string message, string yesLabel)
    {
        var window = new ConfirmWindow();
        window.Title = title;
        window.MessageText.Text = message;
        window.YesButton.Content = yesLabel;
        return await window.ShowDialog<bool>(owner);
    }

    private void OnYes(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}