namespace LightRead.Core.Progress;

/// <summary>
/// 位置的时间：它属于<b>进度本身</b>，而不是「什么时候落过盘」。
///
/// <list type="bullet">
/// <item>锚点未变化——沿用达到它的那个时间。同一页放着不动、或把窗口显示/隐藏几次，都不会让它变新；</item>
/// <item>锚点变了，且是从服务端采纳来的——带上服务端记的达到时间；</item>
/// <item>锚点变了，且是本机自己走到的（翻页、跳章、换目录规则后迁移）——取当前时间。</item>
/// </list>
///
/// 时间混同于落盘时刻会带来一个已知误判：挂机之后本机那份看起来比谁都新，于是在「取较晚的一份」里
/// 赢过真正读得更晚的另一台，把对方的位置拽回来。
///
/// 配套的约定有两处：<see cref="ReadingProgress.PositionTimes"/> 是随位置一起写下的凭据，
/// <see cref="ReadingPositionRestore"/> 用这个时间判断两端的先后。
/// </summary>
public static class ReadingPositionStamp
{
    /// <summary>没有可用的来源时间：本机自己走到的位置，或对方没有记（见 <paramref name="originTime"/>）。</summary>
    public const long NoOrigin = 0;

    /// <param name="anchor">本次要写入的锚点。</param>
    /// <param name="previous">本机已存的锚点；不存在为 null。</param>
    /// <param name="previousTime">本机已存的时间；不存在为 null。</param>
    /// <param name="originTime">来源时间（Unix 毫秒）；<see cref="NoOrigin"/> 表示没有。</param>
    /// <param name="now">当前时间（Unix 毫秒）。</param>
    public static long Resolve(
        ReadingAnchor anchor,
        ReadingAnchor? previous,
        long? previousTime,
        long originTime,
        long now)
    {
        // 位置没变：它是什么时候读到的，就还是那个时间——哪怕这次是别的时机触发的落盘。
        if (previous == anchor && previousTime is { } recorded)
        {
            return recorded;
        }

        // 位置变了：采纳来的位置带它自己的时间，本机走到的用当前时间。
        // 来源时间为 0 表示对方没有记（老客户端），此时退回当前时间——把 0 写进记录会被当成
        // 「有凭据」发给服务端，反而抹掉对方的时间戳（见 WriteProgressAsync）。
        return originTime > NoOrigin ? originTime : now;
    }
}
