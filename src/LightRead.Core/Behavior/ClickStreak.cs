namespace LightRead.Core.Behavior;

/// <summary>
/// 连击计数。只数数：时间由调用方传进来，间隔与半径也是——判据本身不碰鼠标、不碰窗口，
/// 所以整张表都能在本机验证。
///
/// 判据照抄 Windows 的双击：与上一击的间隔不超过双击间隔，与<b>串首那一下</b>的距离不超过双击半径。
/// 距离对串首算，不是对上一击：0、+4、+8 这样一路挪过去，每步都在上一击的半径内，可手已经移了
/// 八像素——Windows 会把这种当成新的一串，这里也一样。
/// </summary>
public sealed class ClickStreak
{
    private int _count;
    private long _lastTicks;
    private int _anchorX;
    private int _anchorY;

    /// <summary>当前数到第几下。0 表示还没有一串在进行中。</summary>
    public int Count => _count;

    /// <summary>把账清掉。下一次 Record 从 1 数起。</summary>
    public void Reset() => _count = 0;

    /// <summary>
    /// 记下一次按下，返回它属于第几击。<paramref name="nowTicks"/> 与 <paramref name="lastTicks"/>
    /// 是同一把毫秒表的读数（<see cref="Environment.TickCount64"/>）。
    /// </summary>
    public int Record(long nowTicks, int x, int y, int intervalMs, int radiusX, int radiusY)
    {
        var continues = _count > 0 &&
                        nowTicks - _lastTicks <= intervalMs &&
                        Math.Abs(x - _anchorX) <= radiusX &&
                        Math.Abs(y - _anchorY) <= radiusY;

        if (continues)
        {
            _count++;
        }
        else
        {
            _count = 1;
            _anchorX = x;
            _anchorY = y;
        }

        _lastTicks = nowTicks;
        return _count;
    }
}
