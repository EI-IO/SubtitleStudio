using Avalonia.Controls;
using Avalonia.Interactivity;

namespace SubtitleStudio.App.Views;

/// <summary>单行文字输入窗（新建/重命名工程用）。</summary>
public partial class NamePromptWindow : Window
{
    public NamePromptWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            Input.Focus();
            Input.SelectAll();
        };
    }

    /// <summary>问一句拿个名字；取消或直接关窗返回 null。</summary>
    public static async Task<string?> AskAsync(Window owner, string title, string prompt, string initial)
    {
        var window = new NamePromptWindow();
        window.Title = title;
        window.PromptText.Text = prompt;
        window.Input.Text = initial;
        return await window.ShowDialog<string?>(owner);
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        var text = Input.Text?.Trim();
        Close(string.IsNullOrWhiteSpace(text) ? null : text);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}