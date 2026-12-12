using Avalonia.Controls;
using Avalonia.Interactivity;
using SubtitleStudio.App.Services;

namespace SubtitleStudio.App.Views;

/// <summary>退出前问一句：保存 / 不保存 / 取消。</summary>
public enum SavePromptChoice
{
    Save,
    DontSave,
    Cancel
}

public partial class SavePromptWindow : Window
{
    public SavePromptWindow() => InitializeComponent();

    /// <summary>有未保存改动时在 owner 上模态询问；直接关窗按取消处理。</summary>
    public static async Task<SavePromptChoice> AskAsync(Window owner, string projectName)
    {
        var window = new SavePromptWindow();
        window.MessageText.Text = Loc.T("Project.Save.Message", projectName);
        var choice = await window.ShowDialog<SavePromptChoice?>(owner);
        return choice ?? SavePromptChoice.Cancel;
    }

    private void OnSave(object? sender, RoutedEventArgs e) => Close(SavePromptChoice.Save);

    private void OnDontSave(object? sender, RoutedEventArgs e) => Close(SavePromptChoice.DontSave);

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(SavePromptChoice.Cancel);
}