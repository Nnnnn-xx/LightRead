using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LightRead.Core.Text;

namespace LightRead.App.Services;

/// <summary>
/// 真实字体度量。分页算法唯一的不可确定性来源就在这里，接缝上换成假实现之后其余全是纯逻辑。
///
/// 字距在这里以"每字符额外推进量"的方式加进去，渲染层用同一个约定画，
/// 所以分页算出来的断行和窗口上看到的断行是一致的。
/// </summary>
internal sealed class WpfTextMeasurer : ITextMeasurer
{
    private readonly Typeface _typeface;
    private readonly double _fontSize;
    private readonly double _letterSpacing;
    private readonly double _pixelsPerDip;

    public WpfTextMeasurer(Typeface typeface, double fontSize, double lineHeight, double letterSpacing, double pixelsPerDip)
    {
        _typeface = typeface;
        _fontSize = fontSize;
        _letterSpacing = letterSpacing;
        _pixelsPerDip = pixelsPerDip <= 0 ? 1 : pixelsPerDip;
        LineHeight = lineHeight;
    }

    public double LineHeight { get; }

    public double MeasureWidth(string text, int start, int length)
    {
        if (length <= 0)

        {
            return 0;
        }

        var run = text.Substring(start, length);
        var formatted = new FormattedText(
            run,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            _typeface,
            _fontSize,
            Brushes.Black,
            _pixelsPerDip);

        return formatted.WidthIncludingTrailingWhitespace + (_letterSpacing * Math.Max(0, length - 1));
    }
}
