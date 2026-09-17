namespace LightRead.Core.Sources;

/// <summary>
/// 书架该列出什么：先按来源标签筛，再在结果里按关键字搜。
///
/// 抽成纯函数是因为它是一条实打实的取舍规则（「搜索只作用于当前标签」「只有一类书源时
/// 不给标签」），留在界面里就只能靠手点验证。
/// </summary>
public static class ShelfQuery
{
    /// <summary>
    /// 两类书源都在，才值得给过滤标签——只有一类时那个标签没有任何可筛的东西，白占一行。
    /// </summary>
    public static bool HasBothKinds(IReadOnlyList<ShelfEntry> entries) =>
        entries.Any(e => e.Kind == BookSourceKind.Web) &&
        entries.Any(e => e.Kind == BookSourceKind.Local);

    /// <summary>
    /// 先按来源筛，再按关键字搜。关键字匹配书名或作者，忽略大小写；两侧空白不算。
    /// <paramref name="kind"/> 为 null 表示不过滤来源。
    /// </summary>
    public static IReadOnlyList<ShelfEntry> Apply(
        IReadOnlyList<ShelfEntry> entries,
        BookSourceKind? kind,
        string keyword)
    {
        var scoped = kind is { } wanted
            ? entries.Where(e => e.Kind == wanted)
            : entries.AsEnumerable();

        var trimmed = keyword.Trim();
        if (trimmed.Length == 0)
        {
            return scoped.ToList();
        }

        return scoped
            .Where(e =>
                e.Book.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                e.Book.Author.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>
    /// 一行书都没有时该说什么。空着也分三种「空」：书架本来就没书、当前标签里没书、搜了没命中。
    /// 它们混成一句就会误导——书架本来就没书时还说「没有匹配的书」，用户会以为是自己搜错了，
    /// 或者以为书被过滤掉了。
    ///
    /// 书架本来就没书那种返回空串：为什么没书，状态行已经讲过了（没填地址 / 书架是空的 /
    /// 导入失败），这里再说一遍只是噪音。
    /// </summary>
    /// <param name="entries">书架上全部的书（不是筛过的那份）——这句该说什么，取决于架子上到底有没有书。</param>
    public static string EmptyMessage(IReadOnlyList<ShelfEntry> entries, string keyword)
    {
        if (entries.Count == 0)
        {
            return string.Empty;
        }

        var trimmed = keyword.Trim();
        return trimmed.Length == 0 ? "这一栏里还没有书" : $"没有匹配「{trimmed}」的书";
    }
}
