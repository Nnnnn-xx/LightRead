namespace LightRead.Core.Progress;

/// <summary>
/// 阅读记录：每本书读到哪、那份位置是什么时候记下的、上次读的是哪本。
///
/// 它单独一个文件（exe 同目录的 progress.json），不并进 config.json。原因是这两份数据是两种东西：
/// config.json 是给人手改的、改一次管很久；这份是机器写的、翻一页就要落一次。混在一个文件里会互相踩：
/// <list type="bullet">
/// <item>程序每个节流窗都要<b>整体重写</b>那个文件——用户手动改完设置，最多十几秒就被盖回去，还没有任何提示；</item>
/// <item>反过来，文件里任何一处 JSON 坏了，读的那一方会把整份退回默认值，设置和进度一起没。</item>
/// </list>
///
/// 分开之后，翻页那条路不再碰 config.json：手改设置不再有被翻页覆盖的窗口。还在写它的只剩用户
/// 自己的动作（改设置、拖动或缩放窗口时记几何），那些本来就是「他刚做的事」。
/// </summary>
public sealed record ReadingProgress
{
    /// <summary>按书籍地址记的阅读锚点。本地书用它的合成标识当键。</summary>
    public Dictionary<string, ReadingAnchor> Positions { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 上面每个锚点是什么时候写的（Unix 毫秒），键与 <see cref="Positions"/> 一致。
    /// 时间未知一律让服务端那份赢（见 ReadingPositionRestore）。
    /// </summary>
    public Dictionary<string, long> PositionTimes { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 上次读的是哪本。跟着这份记录走而不是跟着设置走——它和位置本来就是同一次写入写下去的，
    /// 分成两处只会多出「位置更新了、上次那本没更新」这种中间状态。
    /// </summary>
    public string? LastBookUrl { get; init; }
}
