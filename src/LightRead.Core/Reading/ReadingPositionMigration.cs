using LightRead.Core.Library;
using LightRead.Core.Progress;

namespace LightRead.Core.Reading;

/// <summary>
/// 换目录规则之后，把阅读位置挪到新的章节表上。
///
/// 依据的是所有切分方式共有的那个不变量：<b>新旧章节表切的是同一个字符串</b>。
/// 所以「章节号 + 章内偏移」先换算成全书绝对偏移，再用新表反查——精确，
/// 不需要去猜「标题像不像」。（参考实现那套按章节名相似度加章节号匹配的启发式，
/// 是给「同一本书换书源」用的；那种场景标题和内容来源都会变，只能靠猜。）
/// </summary>
public static class ReadingPositionMigration
{
    /// <summary>
    /// 迁不过去时返回 null——调用方据此回到开头并告诉用户，而不是假装保住了位置。
    /// </summary>
    public static ReadingAnchor? Migrate(
        IReadOnlyList<LocalChapter> oldChapters,
        IReadOnlyList<LocalChapter> newChapters,
        ReadingAnchor anchor)
    {
        if (oldChapters.Count == 0 || newChapters.Count == 0)
        {
            return null;
        }

        if (anchor.ChapterIndex < 0 || anchor.ChapterIndex >= oldChapters.Count)
        {
            return null;
        }

        var oldChapter = oldChapters[anchor.ChapterIndex];
        var absolute = oldChapter.Start + Math.Max(0, anchor.ChapterPos);

        // 末章一直铺到全文末尾，所以它的 End 就是全文长度。
        if (absolute > newChapters[^1].End)
        {
            // 越过了新表的末尾——多半是书库里的文件被换过了，位置无从谈起。
            return null;
        }

        var index = Locate(newChapters, absolute);
        var chapter = newChapters[index];

        if (absolute <= chapter.End)
        {
            // 夹一下下界：没有前言时第一节的正文从标题之后才开始，
            // [0, Start) 那段是标题行，落在那里等于落在本章开头。
            return new ReadingAnchor(index, Math.Max(0, absolute - chapter.Start));
        }

        // 落在章与章之间的空隙里——那是下一章的标题行，等同于「下一章开头」。
        return index + 1 < newChapters.Count
            ? new ReadingAnchor(index + 1, 0)
            : new ReadingAnchor(index, chapter.End - chapter.Start);
    }

    /// <summary>最后一个 Start 不超过 offset 的章节。二分找，章节表可能上万条。</summary>
    private static int Locate(IReadOnlyList<LocalChapter> chapters, int offset)
    {
        var low = 0;
        var high = chapters.Count - 1;

        while (low < high)
        {
            var middle = low + ((high - low + 1) / 2);
            if (chapters[middle].Start <= offset)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }
}
