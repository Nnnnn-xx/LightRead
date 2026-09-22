using LightRead.Core.Legado;
using LightRead.Core.Sources;

namespace LightRead.Core.Progress;

/// <summary>
/// 打开一本书该落在哪个锚点上。这是一条实打实的取舍规则，所以留在 Core 里能自动验——
/// 塞在界面层就只能靠手点：启动一次、看它停在哪儿。
///
/// <b>web 书听「写得晚」的那一份</b>：服务端书架项里的 durChapterTime 与本机 PositionTimes 里
/// 那条比大小，谁新听谁的。服务端那份的章内位置在它自己的下标空间里（见 <see cref="LegadoPosition"/>），
/// 所以选中它时要交出换算函数；本机记的本来就是原始下标。
///
/// 两边都有「时间未知」这一档，规则就得说清楚：
/// <list type="bullet">
/// <item>本机没有时间（旧 config.json 里留下的位置、或从没落过盘）——算 0，输给服务端那份有时间的；</item>
/// <item>服务端没有时间（0：老客户端没带这个字段、或字段缺失）——本机有时间就听本机；</item>
/// <item>两边都未知、或时间相等——听服务端的。</item>
/// </list>
///
/// 已知的代价，写在这儿免得下次当成 bug：durChapterTime 是「保存那一刻」，而且是保存那台设备的钟。
/// 别的客户端提交自己早先读到的地方时，时间戳照样是现在，于是它会赢——位置可能因此后退
/// （真机上就这样后退过 7 章）。本机这一侧不再有这个问题：时间戳只在锚点变化时刷新
/// （见 <see cref="ReadingPositionStamp"/>），挂机与显示/隐藏窗口都不会让它变新。
/// 语义本身不变：谁最近动过，谁说了算。
///
/// 本地书没有服务端可问，进度只在本机配置里。
/// </summary>
public static class ReadingPositionRestore
{
    /// <summary>
    /// 该落在哪、章内位置要不要换算，以及这个位置的来源时间。
    /// </summary>
    /// <param name="savedPositions">本机存的阅读位置，按书籍地址索引。</param>
    /// <param name="savedTimes">
    /// 本机每个位置是什么时候读到的（Unix 毫秒），与 <paramref name="savedPositions"/> 同一个键；
    /// 没有就是「时间未知」。
    /// </param>
    /// <returns>
    /// 锚点；换算函数（本机那份为 null）；来源时间——采纳服务端那份时是服务端记的达到时间，
    /// 采用本机那份或服务端未记时为 0（本机那份的时间本来就在记录里，不需要搬）。
    /// </returns>
    public static (ReadingAnchor Anchor, Func<string, int, int>? PosMapper, long OriginTime) For(
        ShelfEntry entry,
        IReadOnlyDictionary<string, ReadingAnchor> savedPositions,
        IReadOnlyDictionary<string, long> savedTimes)
    {
        if (entry.Kind == BookSourceKind.Web)
        {
            // 位置与时间都齐，才谈得上「本机这份更新」。
            if (savedTimes.TryGetValue(entry.Book.BookUrl, out var localTime) &&
                localTime > entry.Book.DurChapterTime &&
                savedPositions.TryGetValue(entry.Book.BookUrl, out var local))
            {
                return (local, null, 0);
            }

            return FromServer(entry);
        }

        // 本地书的书架项不带自己的进度（本地书源填的是 0/0），所以没有缓存就是从头开始。
        return (
            savedPositions.TryGetValue(entry.Book.BookUrl, out var saved) ? saved : ReadingAnchor.Start,
            null,
            0);
    }

    /// <summary>
    /// 服务端那一份，<b>原样，不与本机比较</b>。手动「拉取进度」用它：那是一个显式动作，
    /// 要的就是服务端停在哪——哪怕它比本机旧（本机时间戳更新时 <see cref="For"/> 会选本机那份，
    /// 那样拉取就成了空动作）。
    /// </summary>
    /// <returns>锚点、换算函数，以及服务端记的达到时间（0 表示服务端没记）。</returns>
    public static (ReadingAnchor Anchor, Func<string, int, int>? PosMapper, long OriginTime) FromServer(ShelfEntry entry) =>
        (new ReadingAnchor(entry.Book.DurChapterIndex, entry.Book.DurChapterPos),
         // 服务端那个数的尺子是写它的那台设备的：图片整段占一个字符、章标题排在正文之前，
         // 而标题长度要用写它时那个——写的人把它一并存进了 durChapterTitle。
         (raw, pos) => LegadoPosition.ToRaw(raw, entry.Book.DurChapterTitle, pos),
         entry.Book.DurChapterTime);
}
