using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using LightRead.App.Interop;

namespace LightRead.App.Views;

/// <summary>
/// 一个极小的输入弹窗：问一句、给一个输入框、确定或取消。
///
/// 管理窗是普通窗口，用标准模态对话框就够了，不必像阅读窗那样自绘。
/// 样式与调色板从 owner 借过来，免得弹出来是系统方角白底、和设置页两个样子。
///
/// 它自己也排录屏：从设置页弹出来的重命名框被截进图里，跟管理窗被截进去是一回事。
/// </summary>
internal static class PromptWindow
{
    /// <summary>问一句。确定返回去掉首尾空白的输入（空输入按取消处理）；取消返回 null。</summary>
    public static string? Ask(Window owner, string title, string initial)
    {
        var box = new TextBox
        {
            Text = initial,
            MinWidth = 300,
            Margin = new Thickness(0, 0, 0, 16),
        };

        var confirm = new Button { Content = "确定", MinWidth = 84, IsDefault = true, Tag = "primary" };
        var cancel = new Button
        {
            Content = "取消",
            MinWidth = 84,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true,
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
        };
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 22) };
        body.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 12),
        });
        body.Children.Add(box);
        body.Children.Add(buttons);

        var window = new Window
        {
            Title = title,
            Content = body,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,

            // ToolWindow：小对话框不需要最小化/最大化按钮。
            WindowStyle = WindowStyle.ToolWindow,
        };

        // 排录屏要在设 Owner 之前就订阅好：设 Owner 会把 HWND 提前建出来，而 HWND 一
        // 出来 SourceInitialized 就发完了——订阅写在后面就永远等不到。跟 ManageWindow
        // 那句「先订阅再碰 Handle」是同一个坑，只是触发它的从 Handle 换成了 Owner。
        window.SourceInitialized += (_, _) =>
            NativeMethods.ExcludeFromCapture(new WindowInteropHelper(window).Handle);

        window.Owner = owner;

        foreach (var dictionary in owner.Resources.MergedDictionaries)
        {
            window.Resources.MergedDictionaries.Add(dictionary);
        }

        // 调色板发布的画刷在 owner.Resources 里（不是合并字典），要单独搬过来，
        // 否则模板里的 DynamicResource 解析不到。
        var keys = new List<object>();
        foreach (var key in owner.Resources.Keys)
        {
            keys.Add(key);
        }

        foreach (var key in keys)
        {
            window.Resources[key] = owner.Resources[key];
        }

        window.Background = owner.Background;

        string? result = null;
        confirm.Click += (_, _) =>
        {
            result = box.Text.Trim();
            window.DialogResult = true;
        };

        box.SelectAll();
        box.Focus();

        return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(result) ? result : null;
    }
}