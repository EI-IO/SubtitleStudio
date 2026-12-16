using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SubtitleStudio.Core.Asr;

namespace SubtitleStudio.App.Services;

/// <summary>想勾「GPU 加速」但机器上缺东西时给出的说明：缺什么装什么，别让人对着勾选框猜。</summary>
public static class GpuHint
{
    /// <summary>Vulkan 官方下载页（LunarG）：显卡驱动一般自带运行时，缺了可以到这里补。</summary>
    public const string VulkanUrl = "https://vulkan.lunarg.com/";

    /// <summary>原生库实际安装的目录：和下载器用的是同一个（用户数据目录，安装目录只读）。</summary>
    public static string WhisperLibFolder => WhisperRuntimeInfo.VulkanRuntimeDirectory;

    public static async Task ShowAsync(Window owner)
    {
        var hasLoader = WhisperRuntimeInfo.VulkanLoaderPresent;

        var dialog = new Window
        {
            Title = Loc.T("Gpu.Title"),
            Width = 580,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1B1B1F"))
        };

        var body = new TextBlock
        {
            Text = Loc.T(hasLoader ? "Gpu.Body.InstallWhisper" : "Gpu.Body.InstallRuntime"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#C9D4E3"))
        };

        var children = new List<Control> { body };

        // 缺 Vulkan 运行时的时候，先把安装入口摆出来（通配：AMD / Intel / NVIDIA 都适用）
        if (!hasLoader)
        {
            var link = new Button
            {
                Content = VulkanUrl,
                FontSize = 12,
                Padding = new Thickness(10, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = new SolidColorBrush(Color.Parse("#6CB4FF"))
            };

            link.Click += async (_, _) =>
            {
                try
                {
                    if (TopLevel.GetTopLevel(owner)?.Launcher is { } launcher)
                        await launcher.LaunchUriAsync(new Uri(VulkanUrl));
                }
                catch
                {
                    // 打不开浏览器就算，用户可以直接复制上面的地址
                }
            };

            children.Add(new TextBlock
            {
                Text = Loc.T("Gpu.DownloadHint"),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#8FA0B8"))
            });
            children.Add(link);
        }

        children.Add(new TextBlock
        {
            Text = Loc.T("Gpu.PathHint", WhisperLibFolder),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.Parse("#8FA0B8"))
        });

        var ok = new Button
        {
            Content = Loc.T("Common.OK"),
            MinWidth = 90,
            HorizontalAlignment = HorizontalAlignment.Right,
            Classes = { "accent" }
        };
        ok.Click += (_, _) => dialog.Close();
        children.Add(ok);

        var panel = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        foreach (var child in children)
            panel.Children.Add(child);

        dialog.Content = panel;
        await dialog.ShowDialog(owner);
    }
}
