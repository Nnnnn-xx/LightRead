using System.Windows;
using System.Windows.Media;

namespace LightRead.App.Views;

/// <summary>
/// 没有封面的书（txt 一律没有，epub 也可能没有）在书架上那张默认封面。
///
/// 它是<b>画出来的</b>，不是一张图片：WPF 不认识 SVG，而这一层的界面全是手写的 C#；
/// 为一张封面再引入图片资源与一套生成工具不划算——同样的取舍写在 tools/IconGen 的注释里
/// （那里也是用绘图 API 把形状重画一遍；它之所以还要落一个 .ico 文件，是因为 Win32 图标资源
/// 只能是个文件，封面没有这个约束）。画出来顺带有个好处：书架的格子是 48×64，而屏幕可能是
/// 150% 缩放，矢量在任何尺寸下都清楚。
///
/// 形状与配色对着 assets/default-cover.svg，改那边记得改这边。
/// </summary>
internal static class DefaultCover
{
    /// <summary>封面底：与 assets/lightread.svg 同一个深色，让本地书看起来和图标是同一个产品。</summary>
    private static readonly Color FieldColor = Color.FromRgb(0x1C, 0x1C, 0x1C);

    /// <summary>封面上的字与线。写死的近白色——底色是写死的深色，它们不能跟调色板走。</summary>
    private static readonly Color InkColor = Color.FromRgb(0xF3, 0xF3, 0xF3);

    /// <summary>书脊占整个宽度的比例。左边一道更亮的窄带，一眼是「一本书」而不是一个方块。</summary>
    internal const double SpineRatio = 15.0 / 120;

    /// <summary>上下两道压印线的位置与粗细，都按比例给；和图标那四行正文是同一族语言。</summary>
    private const double RuleTop = 18.0 / 160;

    /// <summary>
    /// 压印线的粗细。看着比 SVG 里厚一点是故意的：格子高 64，1px 的线会跨在两个像素上被
    /// 抗锯齿摊成两行很淡的灰（实测亮度只有 63，而下线落在整数位是 69）——加粗到 1.6 才稳。
    /// </summary>
    private const double RuleHeight = 4.0 / 160;
    private const double RuleLeft = 27.0 / 120;
    private const double RuleWidth = 72.0 / 120;

    /// <summary>书架格子的背景。铺满整格，圆角由外面那个 Border 的 CornerRadius 裁。</summary>
    internal static Brush Cover { get; } = BuildCover();

    /// <summary>格子正中那个书名首字的颜色。</summary>
    internal static Brush TitleInk { get; } = Frozen(new SolidColorBrush(InkColor));

    private static Brush BuildCover()
    {
        var art = new DrawingGroup();

        // 画的是一个单位方块（0..1），铺到格子上时拉伸——于是它与格子多大、屏幕什么 DPI 都无关。
        art.Children.Add(Fill(FieldColor, 1.0, new Rect(0, 0, 1, 1)));
        art.Children.Add(Fill(InkColor, 0.07, new Rect(0, 0, SpineRatio, 1)));
        art.Children.Add(Fill(InkColor, 0.26, new Rect(RuleLeft, RuleTop, RuleWidth, RuleHeight)));
        art.Children.Add(Fill(InkColor, 0.26, new Rect(RuleLeft, 1 - RuleTop - RuleHeight, RuleWidth, RuleHeight)));
        art.Freeze();

        return Frozen(new DrawingBrush(art)
        {
            Viewbox = new Rect(0, 0, 1, 1),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1),
            ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
            Stretch = Stretch.Fill,
        });
    }

    private static GeometryDrawing Fill(Color color, double opacity, Rect rect) =>
        new(new SolidColorBrush(color) { Opacity = opacity }, null, new RectangleGeometry(rect));

    private static T Frozen<T>(T freezable)
        where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
