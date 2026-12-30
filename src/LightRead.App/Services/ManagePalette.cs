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
/// 整体是单色的：黑、白、灰承担全部层级，只有状态点与错误提示保留一点必要的语义色。
///
/// 唯一的纪律：<b>这些实例绝不能进样式或资源字典</b>。WPF 封样式、封资源字典时会把里面的
/// Freezable 一起冻结，之后再改它们的 Color 就会抛"处于只读状态"。
/// 样式那一侧一律用一次性副本（见 ManageWindow.Fresh）。
/// </summary>
internal sealed class ManagePalette
{
    /// <summary>窗口与侧栏底色。</summary>
    public SolidColorBrush WindowBackground { get; } = new();

    /// <summary>内容区底色。比侧栏亮一档，卡片浮在上面。</summary>
    public SolidColorBrush ContentBackground { get; } = new();

    /// <summary>卡片、面板、默认按钮底色。</summary>
    public SolidColorBrush Surface { get; } = new();

    /// <summary>输入框底色。</summary>
    public SolidColorBrush Input { get; } = new();

    /// <summary>悬停态填充。</summary>
    public SolidColorBrush Hover { get; } = new();

    /// <summary>发丝边框。</summary>
    public SolidColorBrush Border { get; } = new();

    public SolidColorBrush Text { get; } = new();

    public SolidColorBrush DimText { get; } = new();

    public SolidColorBrush StrongText { get; } = new();

    /// <summary>主操作、选中态、开关打开：浅色下是纯黑，深色下是近白。</summary>
    public SolidColorBrush Accent { get; } = new();

    /// <summary>压在 Accent 上的文字。</summary>
    public SolidColorBrush AccentText { get; } = new();

    public SolidColorBrush Warning { get; } = new();

    public SolidColorBrush CoverPlaceholder { get; } = new();

    /// <summary>来源标签（本地 / web）的底色。单色体系里两者只靠文字区分，不靠色相。</summary>
    public SolidColorBrush Badge { get; } = new();

    /// <summary>服务端状态徽章的那颗点。正常状态用前景色，异常才用克制的红。</summary>
    public SolidColorBrush StatusOk { get; } = new();

    public SolidColorBrush StatusBad { get; } = new();

    /// <summary>选中行、按下态、当前项的浅填充。</summary>
    public SolidColorBrush CurrentChapter { get; } = new();

    public SolidColorBrush ErrorSurface { get; } = new();

    public SolidColorBrush SwitchOff { get; } = new();

    public SolidColorBrush SwitchOn { get; } = new();

    public SolidColorBrush SwitchKnob { get; } = new();

    public SolidColorBrush SwitchKnobOn { get; } = new();

    // 资源键。样式与控件模板通过 DynamicResource 引用它们。
    public const string WindowKey = "Manage.Window";
    public const string ContentKey = "Manage.Content";
    public const string SurfaceKey = "Manage.Surface";
    public const string InputKey = "Manage.Input";
    public const string HoverKey = "Manage.Hover";
    public const string BorderKey = "Manage.Border";
    public const string TextKey = "Manage.Text";
    public const string DimTextKey = "Manage.DimText";
    public const string StrongTextKey = "Manage.StrongText";
    public const string AccentKey = "Manage.Accent";
    public const string AccentTextKey = "Manage.AccentText";
    public const string CurrentChapterKey = "Manage.CurrentChapter";
    public const string ErrorSurfaceKey = "Manage.ErrorSurface";
    public const string SwitchOffKey = "Manage.SwitchOff";
    public const string SwitchOnKey = "Manage.SwitchOn";
    public const string SwitchKnobKey = "Manage.SwitchKnob";
    public const string SwitchKnobOnKey = "Manage.SwitchKnobOn";
    public const string BadgeKey = "Manage.Badge";

    /// <summary>
    /// 把这一档的颜色以<b>副本</b>写进资源字典。必须是副本：进了资源字典的画刷会被 WPF 冻结，
    /// 而三个页面直接持有的是本类里那几个可变实例——两者绝不能是同一个对象，
    /// 否则换主题时改 Color 就会抛"处于只读状态"。
    /// 换主题＝替换字典里的副本，走 DynamicResource 的样式与模板会自己重新解析。
    /// </summary>
    public void Publish(ResourceDictionary target)
    {
        target[WindowKey] = new SolidColorBrush(WindowBackground.Color);
        target[ContentKey] = new SolidColorBrush(ContentBackground.Color);
        target[SurfaceKey] = new SolidColorBrush(Surface.Color);
        target[InputKey] = new SolidColorBrush(Input.Color);
        target[HoverKey] = new SolidColorBrush(Hover.Color);
        target[BorderKey] = new SolidColorBrush(Border.Color);
        target[TextKey] = new SolidColorBrush(Text.Color);
        target[DimTextKey] = new SolidColorBrush(DimText.Color);
        target[StrongTextKey] = new SolidColorBrush(StrongText.Color);
        target[AccentKey] = new SolidColorBrush(Accent.Color);
        target[AccentTextKey] = new SolidColorBrush(AccentText.Color);
        target[CurrentChapterKey] = new SolidColorBrush(CurrentChapter.Color);
        target[ErrorSurfaceKey] = new SolidColorBrush(ErrorSurface.Color);
        target[SwitchOffKey] = new SolidColorBrush(SwitchOff.Color);
        target[SwitchOnKey] = new SolidColorBrush(SwitchOn.Color);
        target[SwitchKnobKey] = new SolidColorBrush(SwitchKnob.Color);
        target[SwitchKnobOnKey] = new SolidColorBrush(SwitchKnobOn.Color);
        target[BadgeKey] = new SolidColorBrush(Badge.Color);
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
        if (light)
        {
            Set(WindowBackground, 0xF2, 0xF2, 0xF2);
            Set(ContentBackground, 0xFA, 0xFA, 0xFA);
            Set(Surface, 0xFF, 0xFF, 0xFF);
            Set(Input, 0xFF, 0xFF, 0xFF);
            Set(Hover, 0xEB, 0xEB, 0xEB);
            Set(Border, 0xE4, 0xE4, 0xE4);
            Set(Text, 0x1C, 0x1C, 0x1C);
            Set(DimText, 0x6A, 0x6A, 0x6A);
            Set(StrongText, 0x0A, 0x0A, 0x0A);
            Set(Accent, 0x11, 0x11, 0x11);
            Set(AccentText, 0xFF, 0xFF, 0xFF);
            Set(Warning, 0x9A, 0x5B, 0x00);
            Set(CoverPlaceholder, 0xED, 0xED, 0xED);
            Set(Badge, 0xF0, 0xF0, 0xF0);
            Set(StatusOk, 0x11, 0x11, 0x11);
            Set(StatusBad, 0xC0, 0x39, 0x2B);
            Set(CurrentChapter, 0xE1, 0xE1, 0xE1);
            Set(ErrorSurface, 0xFB, 0xED, 0xED);
            Set(SwitchOff, 0xD4, 0xD4, 0xD4);
            Set(SwitchOn, 0x11, 0x11, 0x11);
            Set(SwitchKnob, 0xFF, 0xFF, 0xFF);
            Set(SwitchKnobOn, 0xFF, 0xFF, 0xFF);
        }
        else
        {
            Set(WindowBackground, 0x11, 0x11, 0x12);
            Set(ContentBackground, 0x16, 0x16, 0x17);
            Set(Surface, 0x1C, 0x1C, 0x1E);
            Set(Input, 0x23, 0x23, 0x25);
            Set(Hover, 0x29, 0x29, 0x2D);
            Set(Border, 0x2E, 0x2E, 0x31);
            Set(Text, 0xE4, 0xE4, 0xE6);
            Set(DimText, 0x9A, 0x9A, 0x9F);
            Set(StrongText, 0xFF, 0xFF, 0xFF);
            Set(Accent, 0xF2, 0xF2, 0xF2);
            Set(AccentText, 0x11, 0x11, 0x12);
            Set(Warning, 0xD9, 0xA0, 0x5B);
            Set(CoverPlaceholder, 0x2A, 0x2A, 0x2D);
            Set(Badge, 0x2A, 0x2A, 0x2D);
            Set(StatusOk, 0xF2, 0xF2, 0xF2);
            Set(StatusBad, 0xE5, 0x73, 0x68);
            Set(CurrentChapter, 0x34, 0x34, 0x3A);
            Set(ErrorSurface, 0x3A, 0x1F, 0x1F);
            Set(SwitchOff, 0x3A, 0x3A, 0x3E);
            Set(SwitchOn, 0xF2, 0xF2, 0xF2);
            Set(SwitchKnob, 0x1C, 0x1C, 0x1E);
            Set(SwitchKnobOn, 0x11, 0x11, 0x12);
        }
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
