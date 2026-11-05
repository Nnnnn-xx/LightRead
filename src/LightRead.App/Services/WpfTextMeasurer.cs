using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LightRead.Core.Text;

namespace LightRead.App.Services;

/// <summary>
/// 真实字体度量。分页算法唯一的不可确定性来源就在这里，接缝上换成假实现之后其余全是纯逻辑。
///
/// 两个高度都要给出去：<see cref="LineHeight"/> 是行盒（相邻两行起点之差），
/// <see cref="TextHeight"/> 是一行字真正占的高度。分页靠后者算页底还剩多少，
/// 前者只决定行与行之间隔多远。把两者混成一个数，页底就会空出一条看着像少装一行的白带。
///
/// 字距在这里以"每字符额外推进量"的方式加进去，渲染层用同一个约定逐字画，
/// 所以分页算出来的断行和窗口上看到的断行是一致的——也包括西文比例字体那种
/// "整串量"和"逐字量"会差出零点几像素的情况。
/// </summary>
internal sealed class WpfTextMeasurer : ITextMeasurer
{
    /// <summary>字距在这个量级以下就当没设：整串一次量比逐字量快得多，而且更接近排版引擎的连字/字偶距。</summary>
    private const double LetterSpacingEpsilon = 0.01;

    private readonly Typeface _typeface;
    private readonly double _fontSize;
    private readonly double _letterSpacing;
    private readonly double _pixelsPerDip;

    /// <summary>逐字宽度缓存。字距打开时每行要量几十个字，逐个建 FormattedText 太贵。</summary>
    private readonly Dictionary<char, double> _charWidths = new();

    public WpfTextMeasurer(Typeface typeface, double fontSize, double lineHeight, double letterSpacing, double pixelsPerDip)
    {
        _typeface = typeface;
        _fontSize = fontSize;
        _letterSpacing = letterSpacing;
        _pixelsPerDip = pixelsPerDip <= 0 ? 1 : pixelsPerDip;

        TextHeight = MeasureNaturalLineHeight();

        // 行距比字体的自然行高还小的时候，相邻两行会真的叠在一起（字号 16、行距 1.0 时
        // 行盒只有 16，而一行字要 20.3）。行距是"至少留这么宽"，不是"必须挤这么紧"。
        LineHeight = Math.Max(lineHeight, TextHeight);
    }

    public double LineHeight { get; }

    public double TextHeight { get; }

    public double MeasureWidth(string text, int start, int length)
    {
        if (length <= 0)
        {
            return 0;
        }

        if (Math.Abs(_letterSpacing) < LetterSpacingEpsilon)
        {
            return Format(text.Substring(start, length)).WidthIncludingTrailingWhitespace;
        }

        // 有字距时渲染层是逐字画的，量宽也必须逐字加，否则整串量出来的宽度
        // 和画出来的宽度差一点，一行就会莫名其妙提前折行（或溢出到盒子外面）。
        var width = 0.0;
        for (var i = start; i < start + length; i++)
        {
            width += CharWidth(text[i]);
        }

        return width + (_letterSpacing * (length - 1));
    }

    /// <summary>一行的自然行高：字体卖的行距就在这个高度里（WPF 的 FormattedText.Height）。</summary>
    private double MeasureNaturalLineHeight()
    {
        var height = Format("汉").Height;
        return height > 0 ? height : _fontSize;
    }

    private double CharWidth(char c)
    {
        if (_charWidths.TryGetValue(c, out var cached))
        {
            return cached;
        }

        var width = Format(c.ToString()).WidthIncludingTrailingWhitespace;
        _charWidths[c] = width;
        return width;
    }

    private FormattedText Format(string run) => new(
        run,
        CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        _typeface,
        _fontSize,
        Brushes.Black,
        _pixelsPerDip);
}
