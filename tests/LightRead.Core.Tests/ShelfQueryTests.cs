using LightRead.Core.Legado;
using LightRead.Core.Sources;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>接缝外的纯函数：书架该列出什么。标签与搜索的取舍都在这儿。</summary>
public class ShelfQueryTests
{
    private static readonly ShelfEntry FromWeb = new(
        new Book("web 书", "作者甲", "http://x/1", string.Empty, string.Empty, string.Empty, string.Empty, 0, 0, 3),
        BookSourceKind.Web);

    private static readonly ShelfEntry FromLocal = new(
        new Book("本地书", string.Empty, "local:1", string.Empty, string.Empty, string.Empty, string.Empty, 0, 0, 5),
        BookSourceKind.Local);

    [Fact]
    public void 只有一类书源时不给过滤标签()
    {
        Assert.False(ShelfQuery.HasBothKinds([FromWeb]));
        Assert.False(ShelfQuery.HasBothKinds([FromLocal]));
        Assert.False(ShelfQuery.HasBothKinds([]));
    }

    [Fact]
    public void 两类书源都在时才给过滤标签()
    {
        Assert.True(ShelfQuery.HasBothKinds([FromWeb, FromLocal]));
    }

    [Fact]
    public void 全部标签两类都留()
    {
        var visible = ShelfQuery.Apply([FromWeb, FromLocal], ShelfFilter.All, string.Empty);

        Assert.Equal(2, visible.Count);
    }

    [Fact]
    public void 本地标签只留本地书()
    {
        var visible = ShelfQuery.Apply([FromWeb, FromLocal], ShelfFilter.Local, string.Empty);

        Assert.Equal(FromLocal, Assert.Single(visible));
    }

    [Fact]
    public void web标签只留web书()
    {
        var visible = ShelfQuery.Apply([FromWeb, FromLocal], ShelfFilter.Web, string.Empty);

        Assert.Equal(FromWeb, Assert.Single(visible));
    }

    [Fact]
    public void 同一个关键字在不同标签下命中不同的书()
    {
        // 「书」这个字两类书都带，但各自只看自己那一类。
        var all = ShelfQuery.Apply([FromWeb, FromLocal], ShelfFilter.All, "书");
        var local = ShelfQuery.Apply([FromWeb, FromLocal], ShelfFilter.Local, "书");

        Assert.Equal(2, all.Count);
        Assert.Equal(FromLocal, Assert.Single(local));
    }

    [Fact]
    public void 搜索匹配书名或作者且忽略大小写()
    {
        var entry = new ShelfEntry(
            new Book("Moby Dick", "Herman Melville", "http://x", string.Empty, string.Empty, string.Empty, string.Empty, 0, 0, 1),
            BookSourceKind.Web);

        Assert.Single(ShelfQuery.Apply([entry], ShelfFilter.All, "moby"));
        Assert.Single(ShelfQuery.Apply([entry], ShelfFilter.All, "MELVILLE"));
        Assert.Empty(ShelfQuery.Apply([entry], ShelfFilter.All, "whale"));
    }

    [Fact]
    public void 关键字两侧的空白不算()
    {
        Assert.Single(ShelfQuery.Apply([FromLocal], ShelfFilter.All, "  本地  "));
    }

    [Fact]
    public void 筛完没有命中就给空而不是原样返回()
    {
        Assert.Empty(ShelfQuery.Apply([FromWeb], ShelfFilter.Local, string.Empty));
    }
}
