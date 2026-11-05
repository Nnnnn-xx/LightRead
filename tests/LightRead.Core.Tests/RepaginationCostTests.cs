using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Sources;
using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 重排成本的回归守卫。三条约束，都是"变快但不能变结果"那类改动最容易悄悄破掉的：
///
/// 1. 按已断好的行切页，必须和自带断行的版本逐页一致（去重不能改变结果）；
/// 2. 断行的度量代价必须跟"一行装多少字"同量级，不能跟段落长度同量级
///    （没有换行的超长整段曾让整章退化成 O(n²)，实测 5 秒）；
/// 3. 竖向重排（只改高度）必须复用断行，宽度变了必须重算。
/// </summary>
public class RepaginationCostTests
{
    [Fact]
    public void 按已断好的行切页与自带断行逐页一致()
    {
        var text = string.Join("\n", Enumerable.Repeat("一二三四五", 10));
        var paginator = new Paginator(new FakeMeasurer());
        var box = new PageBox(10, 3);

        var selfContained = paginator.Paginate(text, box, firstPageReservedHeight: 1.0, paragraphSpacing: 0.5);
        var lines = paginator.BreakIntoLines(text, box.Width);
        var reusing = paginator.Paginate(lines, text, box, firstPageReservedHeight: 1.0, paragraphSpacing: 0.5);

        Assert.Equal(selfContained.Count, reusing.Count);
        for (var i = 0; i < selfContained.Count; i++)
        {
            Assert.Equal(selfContained[i], reusing[i]);
        }
    }

    [Fact]
    public void 换行符也算进复用断行的那条路()
    {
        // 断行会把段尾的换行符并进上一行，所以传进来的行序列必须被原样使用，
        // 而不是再按文本重新断一遍。
        const string text = "甲\n乙\n\n丙";

        var paginator = new Paginator(new FakeMeasurer());
        var lines = paginator.BreakIntoLines(text, width: 10);
        var pages = paginator.Paginate(lines, text, new PageBox(10, 10));

        Assert.Equal(text.Length, pages[^1].End);
        Assert.Single(pages);
    }

    [Fact]
    public void 超长整段的断行代价是线性量级而不是平方()
    {
        // 旧实现把二分区间取成"到下一个换行符"，而没有换行时那就是剩余全文：
        // 每行都在几千字的区间里二分、每次都量一个长串，整章 O(n²)。
        // 这里断言"所有度量加起来走过的字符数"是线性的——旧实现约 7000 倍文本长度，
        // 新实现约 8 倍，留一个宽松但足以抓住回归的阈值（旧实现实测 ≈1000 倍）。
        var text = new string('字', 20000);
        var measurer = new CountingMeasurer();
        var paginator = new Paginator(measurer);

        paginator.BreakIntoLines(text, width: 10);

        Assert.True(
            measurer.MeasuredChars < text.Length * 50,
            $"量出去 {measurer.MeasuredChars} 个字符（文本 {text.Length}），断行疑似退化成 O(n²)");
    }

    [Fact]
    public async Task 竖向重排复用断行而宽度变化会重算()
    {
        var measurer = new CountingMeasurer();
        var text = string.Join("\n", Enumerable.Repeat("一二三四五", 20));

        var session = new ReaderSession(new SingleChapterSource(text), measurer);
        var opened = await session.OpenAsync(
            new Book("探针", "作者", "book://1", "toc://1", string.Empty, string.Empty, string.Empty, 0, 0, 1),
            new ReadingAnchor(0, 0),
            new PageBox(10, 3),
            new SanitizerOptions());

        Assert.True(opened.IsSuccess);

        var afterOpen = measurer.MeasureCalls;
        Assert.True(afterOpen > 0);

        // 只改高度：断行只跟宽度有关，必须复用。
        session.Relayout(new PageBox(10, 4), new SanitizerOptions());
        Assert.Equal(afterOpen, measurer.MeasureCalls);

        // 改宽度：必须重算。
        session.Relayout(new PageBox(11, 4), new SanitizerOptions());
        Assert.True(measurer.MeasureCalls > afterOpen);
    }
}

/// <summary>会记账的假度量器：用"量出去多少字符"来暴露复杂度退化。</summary>
internal sealed class CountingMeasurer : ITextMeasurer
{
    private readonly double _charWidth;

    public CountingMeasurer(double charWidth = 1.0, double lineHeight = 1.0)
    {
        _charWidth = charWidth;
        LineHeight = lineHeight;
        TextHeight = lineHeight;
    }

    public double LineHeight { get; }

    public double TextHeight { get; }

    public long MeasureCalls { get; private set; }

    public long MeasuredChars { get; private set; }

    public double MeasureWidth(string text, int start, int length)
    {
        MeasureCalls++;
        MeasuredChars += length;
        return length * _charWidth;
    }
}

/// <summary>
/// 只答一章的工装书源。重排成本跟书源无关，所以这里不拉一台假 HTTP 服务：
/// 会话要的那两问（目录、正文）直接给，其余方法一律炸——免得将来有人以为这个文件测过书源。
/// </summary>
internal sealed class SingleChapterSource : IBookSource
{
    private readonly string _text;

    public SingleChapterSource(string text) => _text = text;

    public Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(
        string bookUrl,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(LegadoResult<IReadOnlyList<Chapter>>.Ok([new Chapter(0, "第一章", "chapter-1", _text.Length)]));

    public Task<LegadoResult<string>> GetBookContentAsync(
        string bookUrl,
        int chapterIndex,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(LegadoResult<string>.Ok(_text));

    public Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public IProgressSink? ProgressSink => null;
}
