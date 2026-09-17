using LightRead.Core.Library;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：换目录规则之后把阅读位置挪到新章节表上。
///
/// 章节表是手写的，不依赖任何切分实现——测的是迁移本身，不是切分。
/// </summary>
public class ReadingPositionMigrationTests
{
    private static readonly LocalChapter[] Even =
    [
        new(0, "第 1 节", 0, 100),
        new(1, "第 2 节", 100, 200),
        new(2, "第 3 节", 200, 300),
    ];

    [Fact]
    public void 同一份章节表里位置原样不变()
    {
        var anchor = ReadingPositionMigration.Migrate(Even, Even, new ReadingAnchor(1, 30));

        Assert.Equal(new ReadingAnchor(1, 30), anchor);
    }

    [Fact]
    public void 换成另一份章节表之后按全书绝对偏移重新定位()
    {
        // 旧表三节各 100 字；新表改成两节，切口在 150。
        LocalChapter[] coarser = [new(0, "第 1 章", 0, 150), new(1, "第 2 章", 150, 300)];

        // 旧表第 2 节第 30 字 = 全书第 130 字 → 新表第 1 章第 130 字。
        var anchor = ReadingPositionMigration.Migrate(Even, coarser, new ReadingAnchor(1, 30));

        Assert.Equal(new ReadingAnchor(0, 130), anchor);
    }

    [Fact]
    public void 偏移落在标题行的空隙里就跳到下一章开头()
    {
        // 规则切分的章与章之间有空隙（下一章的标题行），旧表末章到 50 为止。
        LocalChapter[] old = [new(0, "第 1 章", 0, 50)];
        LocalChapter[] spaced = [new(0, "第 1 章", 0, 50), new(1, "第 2 章", 60, 150)];

        // 全书第 55 字落在 [50, 60) 这段空隙里——那是「第 2 章」的标题行。
        var anchor = ReadingPositionMigration.Migrate(old, spaced, new ReadingAnchor(0, 55));

        Assert.Equal(new ReadingAnchor(1, 0), anchor);
    }

    [Fact]
    public void 偏移越过新表末尾就迁不动()
    {
        // 新表短了一大截：多半是书库里的文件被换过了，位置无从谈起。
        LocalChapter[] shorter = [new(0, "第 1 章", 0, 20)];

        Assert.Null(ReadingPositionMigration.Migrate(Even, shorter, new ReadingAnchor(2, 50)));
    }

    [Fact]
    public void 旧章节号越界就迁不动()
    {
        Assert.Null(ReadingPositionMigration.Migrate(Even, Even, new ReadingAnchor(9, 0)));
        Assert.Null(ReadingPositionMigration.Migrate(Even, Even, new ReadingAnchor(-1, 0)));
    }

    [Fact]
    public void 任何一边章节表为空都迁不动()
    {
        Assert.Null(ReadingPositionMigration.Migrate([], Even, ReadingAnchor.Start));
        Assert.Null(ReadingPositionMigration.Migrate(Even, [], ReadingAnchor.Start));
    }

    [Fact]
    public void 偏移落在第一个标题之前不会给出负的章内偏移()
    {
        // 没有前言时，第一节的正文从标题之后才开始，[0, Start) 那段是标题行。
        LocalChapter[] spaced = [new(0, "第 1 章", 7, 100)];

        var anchor = ReadingPositionMigration.Migrate(Even, spaced, ReadingAnchor.Start);

        Assert.Equal(new ReadingAnchor(0, 0), anchor);
    }
}
