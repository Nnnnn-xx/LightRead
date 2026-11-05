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
    /// <summary>相邻两行起点的距离（行盒 pitch）。</summary>
    double LineHeight { get; }

    /// <summary>
    /// 一行字真正占的高度——字体自然行高（WPF 侧就是 FormattedText.Height），
    /// 恒 ≤ <see cref="LineHeight"/>，差额是行距（lead）。
    ///
    /// 分页必须用它算「最后一行的下沿」：一页 n 行只占 (n-1)×LineHeight + TextHeight，
    /// 不是 n×LineHeight。按行盒整行收钱的话，盒高除以行盒的余数里只要放得下一行字，
    /// 那行就被白扔了——行距调到 2.0 时有三分之一的窗口高度会这样，页底看上去空着一块。
    /// </summary>
    double TextHeight { get; }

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

    /// <param name="firstPageReservedHeight">
    /// 第一页顶部被别的元素占掉的高度（例如章节名）。按像素算、不按整行取整——
    /// 标题比一整行矮时，差出来的那点高度还能还给正文。
    /// 只影响第一页；余量算成 0 时至少仍装一行，否则翻页会死循环。
    /// </param>
    /// <param name="paragraphSpacing">段间距，与行高同单位。0 表示段落之间不留额外空隙。</param>
    public IReadOnlyList<TextPage> Paginate(
        string text,
        PageBox box,
        double firstPageReservedHeight = 0,
        double paragraphSpacing = 0) =>
        Paginate(BreakIntoLinesCore(text, box.Width), text, box, firstPageReservedHeight, paragraphSpacing);

    /// <summary>
    /// 按<b>已经断好的行</b>切页。
    /// 断行是这一步的全部成本（逐行二分 + 每次探测一次字体度量），而调用方往往已经算过一次，
    /// 所以这里收现成的行——同一份文本、同一个宽度不该被断两遍。
    /// </summary>
    public IReadOnlyList<TextPage> Paginate(
        IReadOnlyList<TextPage> lines,
        string text,
        PageBox box,
        double firstPageReservedHeight = 0,
        double paragraphSpacing = 0)
    {
        // 预算按像素算，而且第一行只按「一行字实际占多高」收钱：
        // 一页 n 行占 (n-1)×LineHeight + TextHeight（段间距另加）。
        // 行盒里比字高出来的那截是行距，本来就不该算进"这一行占了多少"。
        var height = _measurer.LineHeight <= 0 || double.IsNaN(box.Height) || box.Height <= 0
            ? 0
            : box.Height;
        var textHeight = Math.Min(Math.Max(0, _measurer.TextHeight), height);
        var reserved = double.IsNaN(firstPageReservedHeight)
            ? 0
            : Math.Clamp(firstPageReservedHeight, 0, Math.Max(0, height - textHeight));

        var pages = new List<TextPage>();
        var start = 0;
        var inset = reserved;

        // 段间距按高度累加，而不是"每页几行"——因为每行的高度不再相同：
        // 段落末尾那一行后面要多留一段空隙，于是每页装几行取决于这一页里
        // 落进了几个段尾。这正是当初把除法换成循环的原因。
        var spacing = Math.Max(0, paragraphSpacing);
        while (start < lines.Count)
        {
            var used = inset;
            var end = start;

            while (end < lines.Count)
            {
                var first = end == start;

                // 页首不留段间距：那一段空隙在页与页之间是浪费，
                // 而且会让每页都少装一行。
                var gap = first || !EndOfParagraph(text, lines[end - 1]) ? 0 : spacing;
                var advance = first ? textHeight : _measurer.LineHeight;

                // 第一行无条件上页（盒子再矮也得有内容），否则翻页会停住。
                if (!first && used + gap + advance > height)
                {
                    break;
                }

                used += gap + advance;
                end++;
            }

            if (end == start)
            {
                end = start + 1;   // 一行都装不下也要前进，否则死循环
            }

            // 整页都是空白就不成页：正文刚好占满最后一页时，源站尾巴上成批的换行
            // （以及被剥掉的 <img>/<br> 留下的空行）会另起一页——那一页什么都画不出来。
            if (!IsBlank(text, lines[start].Start, lines[end - 1].End))
            {
                pages.Add(new TextPage(lines[start].Start, lines[end - 1].End));
                inset = 0;   // 章节名的预留只发生在第一页
            }

            start = end;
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

    /// <summary>
    /// 这个区间里是不是只剩空白。空行本身不产生内容，但一整页空行会正经占掉一页——
    /// 分页不看这一层，用户看到的就是“最后一页是空白的”。
    /// </summary>
    private static bool IsBlank(string text, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }

        return true;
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
        // 先用指数探测把区间压到"一行量级"，再在窄区间里二分。
        //
        // 不能直接对 [1, limit] 二分：limit 是"到下一个换行符"，遇到不带换行的
        // 超长整段时它就等于剩余全文——于是每行都在几千字的区间里二分、每次都量一个长串，
        // 整章退化成 O(n²)（实测 14k 字不分段要 5 秒）。指数探测让区间长度只跟
        // "一行能装多少字符"有关，与 limit 无关。
        var best = 0;
        var probe = 1;
        while (probe <= limit && _measurer.MeasureWidth(text, start, probe) <= width)
        {
            best = probe;
            if (probe == limit)
            {
                return limit;   // 整段都装得下
            }

            probe = (int)Math.Min(limit, (long)probe * 2);
        }

        if (best == 0)
        {
            return 1;           // 一个字符都装不下也必须返回 1，否则排版会原地踏步
        }

        // 只剩 (best, probe) 这一段没验过。
        var low = best + 1;
        var high = probe - 1;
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
