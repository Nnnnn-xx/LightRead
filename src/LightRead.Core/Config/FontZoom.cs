namespace LightRead.Core.Config;

/// <summary>
/// Ctrl + 滚轮改字号那一步算术。
///
/// 单独放一份，是因为这里有三条规则不该埋在窗口的滚轮事件里：一格滚轮改一磅、字号夹在
/// 设置页那个输入框允许的 6–200、触控板给出的零碎增量要攒够一格才算一次——否则在触控板上
/// 轻轻一滑，字号就甩出去十几磅，排版跟着重排十几次。
/// </summary>
public static class FontZoom
{
    /// <summary>与设置页「字号」那一行的范围一致。</summary>
    public const double Min = 6;

    public const double Max = 200;

    /// <summary>一格滚轮在 WPF 里是 Delta 120；触控板会给更小的值。</summary>
    public const double NotchDelta = 120;

    public static double Clamp(double fontSize) => Math.Clamp(fontSize, Min, Max);

    /// <summary>
    /// 把滚轮增量攒进 <paramref name="accumulated"/>，够一格就吐出这一格的级数（一格 = ±1）。
    /// 余数留在 <paramref name="accumulated"/> 里给下一次，所以慢慢滑也能一格一格走。
    /// </summary>
    public static int NotchStep(ref double accumulated, double delta)
    {
        // NaN / 无穷只会来自伪造的事件参数；当成"这一下没有滚动"处理。
        if (double.IsNaN(delta) || double.IsInfinity(delta))
        {
            return 0;
        }

        accumulated += delta;
        var steps = (int)(accumulated / NotchDelta);
        if (steps == 0)
        {
            return 0;
        }

        accumulated -= steps * NotchDelta;
        return steps;
    }
}
