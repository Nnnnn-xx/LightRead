using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LightRead.Core.Text;

namespace LightRead.App.Services;

/// <summary>
/// 把分页器算出来的行原样画出来——渲染层不再自己断行，所以窗口上看到的分页永远和
/// 分页算法算出来的一致（这也正是"页码会随窗口大小变、但阅读锚点不变"能成立的前提）。
///
/// 纵向几何只有两个数：<c>pitch</c>（相邻两行起点之差）和 <c>textHeight</c>（一行字
/// 真正占的高度）。一行占的是"字高 + 下面那段行距"，所以最后一行下面不该再补一整段行距。
/// 页面底部剩的零头（不足一个行盒）摊回行距里，翻页时不会留出一条看着像少装一行的白带；
/// 版面不会被压，因为摊的只是多余的那点空隙。
///
/// 字距为零时整行一次成型；有字距时逐字推进，因为 WPF 的文本控件不支持字符间距。
/// </summary>
internal sealed class PageRenderer : FrameworkElement
{
    private IReadOnlyList<RenderedLine> _lines = [];
    private Typeface _typeface = new("Microsoft YaHei UI");
    private double _fontSize = 16;
    private double _lineHeight = 27;
    private double _textHeight = 21;

    /// <summary>正文整体下移多少（章节首页要把第一行让给章节名）。</summary>
    public double TopOffset { get; set; }

    /// <summary>段间距（与字号同单位）。与分页用的是同一个值，否则装不下的内容会被画出去。</summary>
    public double ParagraphSpacing { get; set; }

    private double _letterSpacing;
    private Brush _foreground = Brushes.Gainsboro;
    /// <summary>整行 FormattedText 缓存：重绘（如浮层开合）时不必重新造几十个对象。</summary>
    private readonly Dictionary<(string Text, double Dip), FormattedText> _lineCache = new();
    /// <summary>字距模式下的单字缓存：同一页里重复字符很多，逐字新建太贵。</summary>
    private readonly Dictionary<(char Char, double Dip), FormattedText> _charCache = new();

    public void Update(
        IReadOnlyList<RenderedLine> lines,
        Typeface typeface,
        double fontSize,
        double lineHeight,
        double textHeight,
        double letterSpacing,
        Brush foreground)
    {
        // 每次 RenderPage 都会新建画刷，SolidColorBrush 按引用比会永远不等；按颜色比才能跨重绘命中缓存。
        var brushChanged = _foreground is SolidColorBrush oldBrush && foreground is SolidColorBrush newBrush
            ? oldBrush.Color != newBrush.Color || oldBrush.Opacity != newBrush.Opacity
            : !Equals(_foreground, foreground);
        if (!Equals(_typeface, typeface) || Math.Abs(_fontSize - fontSize) > 0.001 || brushChanged)
        {
            _lineCache.Clear();
            _charCache.Clear();
        }

        _lines = lines;
        _typeface = typeface;
        _fontSize = fontSize;
        _lineHeight = lineHeight;
        _textHeight = textHeight > 0 ? Math.Min(textHeight, lineHeight) : lineHeight;
        _letterSpacing = letterSpacing;
        _foreground = foreground;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (_lines.Count == 0)
        {
            return;
        }

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var pitch = _lineHeight;
        var slack = AvailableHeight - BlockHeight(pitch);

        // 摊空隙的条件：确实有内容被页面高度挤到了下一页（这时余量必然小于一个行盒），
        // 而且至少两行好摊。整章最后一页通常剩得多，那就不摊——末页就是末页的样子。
        if (_lines.Count > 1 && slack > 0.5 && slack < pitch)
        {
            pitch += slack / (_lines.Count - 1);
        }

        var y = TopOffset;

        foreach (var line in _lines)
        {
            if (line.Text.Length > 0)
            {
                if (Math.Abs(_letterSpacing) < 0.01)
                {
                    drawingContext.DrawText(LineFormat(line.Text, pixelsPerDip), new Point(0, y));
                }
                else
                {
                    DrawWithLetterSpacing(drawingContext, line.Text, y, pixelsPerDip);
                }
            }

            y += pitch;
            if (line.EndsParagraph)
            {
                y += ParagraphSpacing;
            }
        }
    }

    /// <summary>正文可用高度：控件高度减掉让给章节名的那一截。</summary>
    private double AvailableHeight => Math.Max(0, ActualHeight - TopOffset);

    /// <summary>
    /// 按给定行距排下来，这些行一共占多高：最后一行只要字高，不要行盒。
    /// 页尾多出来的段间距不算——它在页面之外。
    /// </summary>
    private double BlockHeight(double pitch)
    {
        if (_lines.Count == 0)
        {
            return 0;
        }

        var height = (_lines.Count - 1) * pitch + _textHeight;
        for (var i = 0; i < _lines.Count - 1; i++)
        {
            if (_lines[i].EndsParagraph)
            {
                height += ParagraphSpacing;
            }
        }

        return height;
    }

    private void DrawWithLetterSpacing(DrawingContext drawingContext, string line, double y, double pixelsPerDip)
    {
        var x = 0.0;
        for (var i = 0; i < line.Length; i++)
        {
            var formatted = CharFormat(line[i], pixelsPerDip);
            drawingContext.DrawText(formatted, new Point(x, y));
            x += formatted.WidthIncludingTrailingWhitespace;

            // 末字之后不再加间距：度量端用的是 length - 1，两端必须同一个约定。
            if (i < line.Length - 1)
            {
                x += _letterSpacing;
            }
        }
    }

    private FormattedText LineFormat(string text, double pixelsPerDip)
    {
        var key = (text, pixelsPerDip);
        if (!_lineCache.TryGetValue(key, out var formatted))
        {
            formatted = Format(text, pixelsPerDip);
            _lineCache[key] = formatted;
        }

        return formatted;
    }

    private FormattedText CharFormat(char c, double pixelsPerDip)
    {
        var key = (c, pixelsPerDip);
        if (!_charCache.TryGetValue(key, out var formatted))
        {
            formatted = Format(c.ToString(), pixelsPerDip);
            _charCache[key] = formatted;
        }

        return formatted;
    }

    private FormattedText Format(string text, double pixelsPerDip) => new(
        text,
        CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        _typeface,
        _fontSize,
        _foreground,
        pixelsPerDip);
}
