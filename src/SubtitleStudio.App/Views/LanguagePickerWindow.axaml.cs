using Avalonia.Controls;
using Avalonia.Layout;
using SubtitleStudio.App.Services;

namespace SubtitleStudio.App.Views;

/// <summary>
/// 语言选择窗：每种可用语言一块平铺按钮（含运行时新放进 lang/ 的语言包）。
/// 首次启动自动弹出；以后可以点状态栏语言下拉里的「更多语言…」再次打开。
/// </summary>
public partial class LanguagePickerWindow : Window
{
    public LanguagePickerWindow()
    {
        InitializeComponent();

        // 运行中补装的语言包也能立刻出现在列表里
        Loc.LoadFromFiles();
        Build();
    }

    /// <summary>在 owner 上模态显示，返回选中的语言代码；owner 为 null 时独立显示（启动时主窗口还没露面）。</summary>
    public static async Task<string?> PickAsync(Window? owner = null)
    {
        var picker = new LanguagePickerWindow();
        if (owner is not null)
        {
            picker._dialog = true;
            return await picker.ShowDialog<string?>(owner);
        }

        var closed = new TaskCompletionSource<string?>();
        picker.Closed += (_, _) => closed.TrySetResult(picker._result);
        picker.Show();
        return await closed.Task;
    }

    private string? _result;
    private bool _dialog;

    private void Choose(string code)
    {
        if (_dialog)
            Close(code);
        else
        {
            _result = code;
            Close();
        }
    }

    private void Build()
    {
        LanguageButtons.Children.Clear();

        foreach (var language in Loc.Available)
        {
            // 语言包缺文案就标在按钮上，一眼看出哪个包要补
            var missing = Loc.MissingKeys(language.Code);
            var label = missing.Count > 0
                ? language.Name + "\n" + Loc.T("Lang.Picker.Missing", missing.Count)
                : language.Name;

            var button = new Button
            {
                Content = label,
                Width = 150,
                Height = 54,
                Margin = new Avalonia.Thickness(0, 0, 10, 10),
                FontSize = 15,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };

            // 当前语言给个视觉标记，一眼看出现在用的是哪个
            if (string.Equals(language.Code, Loc.Current, StringComparison.OrdinalIgnoreCase))
                button.Classes.Add("accent");

            var code = language.Code;
            button.Click += (_, _) => Choose(code);
            LanguageButtons.Children.Add(button);
        }
    }
}
