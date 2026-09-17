using System.IO;
using System.Windows;
using System.Security;
using System.Windows.Media;
using LightRead.Core.Config;
using Microsoft.Win32;

namespace LightRead.App.Services;

/// <summary>
/// 管理窗的调色板。刻意做成一批<b>可变的画刷实例</b>，由三个页面直接持有：
/// 换主题时只改这些实例的 Color，已经挂在控件上的引用会自己跟着变，
/// 不必遍历控件树，也不会把输入框里正在编辑的内容弄丢。
///
/// 唯一的纪律：<b>这些实例绝不能进样式或资源字典</b>。WPF 封样式、封资源字典时会把里面的
/// Freezable 一起冻结，之后再改它们的 Color 就会抛"处于只读状态"。
/// 样式那一侧一律用一次性副本（见 ManageWindow.Fresh）。
/// </summary>
internal sealed class ManagePalette
{
    public SolidColorBrush WindowBackground { get; } = new();

    public SolidColorBrush Surface { get; } = new();

    public SolidColorBrush Input { get; } = new();

    public SolidColorBrush Border { get; } = new();

    public SolidColorBrush Text { get; } = new();

    public SolidColorBrush DimText { get; } = new();

    public SolidColorBrush StrongText { get; } = new();

    public SolidColorBrush Warning { get; } = new();

    public SolidColorBrush CoverPlaceholder { get; } = new();

    /// <summary>
    /// 书架上「本地 / web」那两个来源标签的底色。两者靠<b>色相</b>分开（本地偏蓝、web 偏紫），
    /// 不只差深浅——只差深浅，一眼扫过去是分不出来的。字色不另开一档：
    /// 这两档底色在浅色下够浅、在深色下够亮，常规的 Text 在上面都读得清。
    /// </summary>
    public SolidColorBrush LocalBadge { get; } = new();

    public SolidColorBrush WebBadge { get; } = new();

    public SolidColorBrush CurrentChapter { get; } = new();

    public SolidColorBrush ErrorSurface { get; } = new();

    /// <summary>
    /// 开关的两个轨道色。单独开键、不走 Accent：Accent 是半透明叠色，铺在卡片上
    /// 只有一层淡淡的灰（浅色下 ≈ #D9D9D9），拿它当"开"根本看不出来；
    /// 而关了的时候又不描边，底色得自己立住。值与 CoverPlaceholder 相同，
    /// 但它名字里写的是封面占位——两者各自单独调，不要合并。
    /// </summary>
    public SolidColorBrush SwitchOff { get; } = new();

    public SolidColorBrush SwitchOn { get; } = new();

    public bool IsLight { get; private set; } = true;

    /// <summary>窗口标题栏用的 COLORREF（0x00BBGGRR）；深色模式下不该留一条白标题栏。</summary>
    public int CaptionRef { get; private set; }

    public int CaptionTextRef { get; private set; }

    // 资源键。样式与控件模板通过 DynamicResource 引用它们。
    public const string WindowKey = "Manage.Window";
    public const string SurfaceKey = "Manage.Surface";
    public const string InputKey = "Manage.Input";
    public const string BorderKey = "Manage.Border";
    public const string TextKey = "Manage.Text";
    public const string DimTextKey = "Manage.DimText";
    public const string StrongTextKey = "Manage.StrongText";
    public const string AccentKey = "Manage.Accent";
    public const string ErrorSurfaceKey = "Manage.ErrorSurface";
    public const string SwitchOffKey = "Manage.SwitchOff";
    public const string SwitchOnKey = "Manage.SwitchOn";

    /// <summary>
    /// 把这一档的颜色以<b>副本</b>写进资源字典。必须是副本：进了资源字典的画刷会被 WPF 冻结，
    /// 而三个页面直接持有的是本类里那几个可变实例——两者绝不能是同一个对象，
    /// 否则换主题时改 Color 就会抛"处于只读状态"。
    /// 换主题＝替换字典里的副本，走 DynamicResource 的样式与模板会自己重新解析。
    /// </summary>
    public void Publish(ResourceDictionary target)
    {
        target[WindowKey] = new SolidColorBrush(WindowBackground.Color);
        target[SurfaceKey] = new SolidColorBrush(Surface.Color);
        target[InputKey] = new SolidColorBrush(Input.Color);
        target[BorderKey] = new SolidColorBrush(Border.Color);
        target[TextKey] = new SolidColorBrush(Text.Color);
        target[DimTextKey] = new SolidColorBrush(DimText.Color);
        target[StrongTextKey] = new SolidColorBrush(StrongText.Color);
        target[AccentKey] = new SolidColorBrush(CurrentChapter.Color);
        target[ErrorSurfaceKey] = new SolidColorBrush(ErrorSurface.Color);
        target[SwitchOffKey] = new SolidColorBrush(SwitchOff.Color);
        target[SwitchOnKey] = new SolidColorBrush(SwitchOn.Color);
    }

    public void ApplyTheme(ManageThemeMode mode)
    {
        Apply(mode switch
        {
            ManageThemeMode.Light => true,
            ManageThemeMode.Dark => false,
            _ => IsSystemLightTheme(),
        });
    }

    public void Apply(bool light)
    {
        IsLight = light;

        if (light)
        {
            Set(WindowBackground, 0xF3, 0xF3, 0xF3);
            Set(Surface, 0xFF, 0xFF, 0xFF);
            Set(Input, 0xFF, 0xFF, 0xFF);
            Set(Border, 0xD8, 0xD8, 0xD8);
            Set(Text, 0x1A, 0x1A, 0x1A);
            Set(DimText, 0x6A, 0x6A, 0x6A);
            Set(StrongText, 0x00, 0x00, 0x00);
            Set(Warning, 0xB2, 0x50, 0x00);
            Set(CoverPlaceholder, 0xE2, 0xE2, 0xE2);
            Set(LocalBadge, 0xD5, 0xE7, 0xF8);
            Set(WebBadge, 0xE5, 0xDC, 0xF7);
            Set(ErrorSurface, 0xFD, 0xE7, 0xE7);
            Set(SwitchOff, 0xE2, 0xE2, 0xE2);
            // 浅色下用绿 300（#81C784）。不用更浅的绿 200：那个亮度（对比度 ≈ 1.35）
            // 和原来的灰差不多，等于换了个色调、没解决"看不清"。
            Set(SwitchOn, 0x81, 0xC7, 0x84);
            CurrentChapter.Color = Color.FromArgb(0x26, 0x00, 0x00, 0x00);
        }
        else
        {
            Set(WindowBackground, 0x20, 0x20, 0x20);
            Set(Surface, 0x2C, 0x2C, 0x2C);
            Set(Input, 0x33, 0x33, 0x33);
            Set(Border, 0x45, 0x45, 0x45);
            Set(Text, 0xD0, 0xD0, 0xD0);
            Set(DimText, 0x92, 0x92, 0x92);
            Set(StrongText, 0xFF, 0xFF, 0xFF);
            Set(Warning, 0xE0, 0x90, 0x60);
            Set(CoverPlaceholder, 0x3A, 0x3A, 0x3A);
            Set(LocalBadge, 0x2A, 0x4A, 0x70);
            Set(WebBadge, 0x4A, 0x3A, 0x7A);
            Set(ErrorSurface, 0x5A, 0x28, 0x28);
            Set(SwitchOff, 0x3A, 0x3A, 0x3A);
            // 深色下同一颗绿要压深一档：浅绿铺在 #2C2C2C 上会变成一颗很亮的胶囊。
            Set(SwitchOn, 0x4C, 0x8F, 0x5C);
            CurrentChapter.Color = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        }

        var caption = WindowBackground.Color;
        CaptionRef = (caption.B << 16) | (caption.G << 8) | caption.R;
        var captionText = Text.Color;
        CaptionTextRef = (captionText.B << 16) | (captionText.G << 8) | captionText.R;
    }

    /// <summary>读系统的"应用使用浅色主题"。读不到就按浅色算，那是 Windows 的默认。</summary>
    private static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void Set(SolidColorBrush brush, byte r, byte g, byte b) =>
        brush.Color = Color.FromRgb(r, g, b);
}
