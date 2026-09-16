namespace LightRead.Core.Text;

/// <summary>一页能用的盒子，单位与文本度量一致。</summary>
public readonly record struct PageBox(double Width, double Height);

/// <summary>显示文本上的半开区间 [Start, End)。</summary>
public readonly record struct TextPage(int Start, int End)
{
    public int Length => End - Start;
}

/// <summary>
/// 文本度量。真实实现走字体度量（对超长串用二分找折行点），测试用按字符数计算的假实现。
/// 这是分页算法唯一的不可确定性来源，把它抽掉之后分页就可以纯逻辑验证。
/// </summary>
/// <summary>一页里的一行：文字，以及它是不是段落结尾。</summary>
public readonly record struct RenderedLine(string Text, bool EndsParagraph);

public interface ITextMeasurer
{
    double LineHeight { get; }

    double MeasureWidth(string text, int start, int length);
}

/// <summary>
/// 把一段显示文本按页面盒切成页。页码永远是从排版结果算出来的展示值，不落盘也不作为输入；
/// 反查用 <see cref="PageIndexForOffset"/>，喂给它的是阅读锚点换算出来的显示下标。
/// </summary>
public sealed class Paginator
{
    private readonly ITextMeasurer _measurer;

    public Paginator(ITextMeasurer measurer)
    {
        _measurer = measurer;
    }

    /// <summary>
    /// 断行结果。渲染层必须用同一套断行，否则窗口上的换行位置会和分页算出来的不一致。
    /// </summary>
    public IReadOnlyList<TextPage> BreakIntoLines(string text, double width) => BreakIntoLinesCore(text, width);

    /// <param name="firstPageReservedLines">
    /// 第一页要留出的行数（例如顶部显示章节名，占掉正文一行的高度）。
    /// 只影响第一页；总容量算成 0 时至少仍装一行，否则翻页会死循环。
    /// </param>
    /// <param name="paragraphSpacing">段间距，与行高同单位。0 表示段落之间不留额外空隙。</param>
    public IReadOnlyList<TextPage> Paginate(
        string text,
        PageBox box,
        int firstPageReservedLines = 0,
        double paragraphSpacing = 0)
    {
        var lines = BreakIntoLinesCore(text, box.Width);

        var linesPerPage = Math.Max(1, LinesPerPage(box.Height));
        var firstPageLines = Math.Max(1, linesPerPage - Math.Max(0, firstPageReservedLines));

        var pages = new List<TextPage>();
        var start = 0;
        var capacity = firstPageLines;

        // 段间距按高度累加，而不是"每页几行"——因为每行的高度不再相同：
        // 段落末尾那一行后面要多留一段空隙，于是每页装几行取决于这一页里
        // 落进了几个段尾。这正是当初把除法换成循环的原因。
        var spacing = Math.Max(0, paragraphSpacing);
        while (start < lines.Count)
        {
            var used = 0.0;
            var end = start;

            while (end < lines.Count)
            {
                // 页首不留段间距：那一段空隙在页与页之间是浪费，
                // 而且会让每页都少装一行。
                var gap = end > start && EndOfParagraph(text, lines[end - 1]) ? spacing : 0;
                if (used + gap + _measurer.LineHeight > capacity * _measurer.LineHeight)
                {
                    break;
                }

                used += gap + _measurer.LineHeight;
                end++;
            }

            if (end == start)
            {
                end = start + 1;   // 一行都装不下也要前进，否则死循环
            }

            pages.Add(new TextPage(lines[start].Start, lines[end - 1].End));
            start = end;
            capacity = linesPerPage;
        }

        if (pages.Count == 0)
        {
            pages.Add(new TextPage(0, 0));
        }

        return pages;
    }

    public static int PageIndexForOffset(IReadOnlyList<TextPage> pages, int offset)
    {
        if (pages.Count == 0)
        {
            return 0;
        }

        var found = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Start <= offset)
            {
                found = i;
            }
            else
            {
                break;
            }
        }

        return found;
    }

    /// <summary>
    /// 这一行的末尾是不是段落结尾（段间距只补在段尾之后）。
    /// 分页与渲染共用这一份判定——两边各写一遍迟早会不一致。
    /// </summary>
    public static bool EndOfParagraph(string text, TextPage line) =>
        line.End > 0 && line.End <= text.Length && (text[line.End - 1] == '\n' || text[line.End - 1] == '\r');

    private int LinesPerPage(double height)
    {
        if (_measurer.LineHeight <= 0 || double.IsNaN(height) || height <= 0)
        {
            return 1;
        }

        var count = (int)Math.Floor(height / _measurer.LineHeight);
        return Math.Max(1, count);
    }

    private List<TextPage> BreakIntoLinesCore(string text, double width)
    {
        var lines = new List<TextPage>();
        var position = 0;

        while (position < text.Length)
        {
            var newline = text.IndexOf('\n', position);
            var contentLimit = newline < 0 ? text.Length - position : newline - position;

            int length;
            if (contentLimit == 0)
            {
                // 空行：换行符自己占掉一行。
                length = 1;
            }
            else
            {
                length = LongestFittingLength(text, position, contentLimit, width);
                if (newline >= 0 && length == contentLimit)
                {
                    // 换行前的全部内容都放得下，把换行符也吃掉。
                    length++;
                }
            }

            lines.Add(new TextPage(position, position + length));
            position += length;
        }

        return lines;
    }

    /// <summary>
    /// 二分找出能塞进一行盒子的最长前缀。宽度随长度单调不减，所以二分成立。
    /// 一个字符都塞不下时也必须返回 1，否则排版会原地踏步。
    /// </summary>
    private int LongestFittingLength(string text, int start, int limit, double width)
    {
        var low = 1;
        var high = limit;
        var best = 1;

        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            if (_measurer.MeasureWidth(text, start, middle) <= width)
            {
                best = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return best;
    }
}
