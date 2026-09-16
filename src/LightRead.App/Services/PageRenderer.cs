using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LightRead.Core.Text;

namespace LightRead.App.Services;

/// <summary>
/// 把分页器算出来的行原样画出来——渲染层不再自己断行，所以窗口上看到的分页永远和
/// 分页算法算出来的一致（这也正是"页码会随窗口大小变、但阅读锚点不变"能成立的前提）。
///
/// 字距为零时整行一次成型；有字距时逐字推进，因为 WPF 的文本控件不支持字符间距。
/// </summary>
internal sealed class PageRenderer : FrameworkElement
{
    private IReadOnlyList<RenderedLine> _lines = [];
    private Typeface _typeface = new("Microsoft YaHei UI");
    private double _fontSize = 16;
    private double _lineHeight = 27;

    /// <summary>正文整体下移多少（章节首页要把第一行让给章节名）。</summary>
    public double TopOffset { get; set; }

    /// <summary>段间距（与字号同单位）。与分页用的是同一个值，否则装不下的内容会被画出去。</summary>
    public double ParagraphSpacing { get; set; }
    private double _letterSpacing;
    private Brush _foreground = Brushes.Gainsboro;

    public void Update(
        IReadOnlyList<RenderedLine> lines,
        Typeface typeface,
        double fontSize,
        double lineHeight,
        double letterSpacing,
        Brush foreground)
    {
        _lines = lines;
        _typeface = typeface;
        _fontSize = fontSize;
        _lineHeight = lineHeight;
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
        var y = TopOffset;

        foreach (var line in _lines)
        {
            if (line.Text.Length > 0)
            {
                if (Math.Abs(_letterSpacing) < 0.01)
                {
                    drawingContext.DrawText(Format(line.Text, pixelsPerDip), new Point(0, y));
                }
                else
                {
                    DrawWithLetterSpacing(drawingContext, line.Text, y, pixelsPerDip);
                }
            }

            y += _lineHeight;
            if (line.EndsParagraph)
            {
                y += ParagraphSpacing;
            }
        }
    }

    private void DrawWithLetterSpacing(DrawingContext drawingContext, string line, double y, double pixelsPerDip)
    {
        var x = 0.0;
        for (var i = 0; i < line.Length; i++)
        {
            var formatted = Format(line[i].ToString(), pixelsPerDip);
            drawingContext.DrawText(formatted, new Point(x, y));
            x += formatted.WidthIncludingTrailingWhitespace;

            // 末字之后不再加间距：度量端用的是 length - 1，两端必须同一个约定。
            if (i < line.Length - 1)
            {
                x += _letterSpacing;
            }
        }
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
