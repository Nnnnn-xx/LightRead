using System.Runtime.InteropServices;

namespace LightRead.App.Interop;

/// <summary>
/// 全局低级鼠标钩子。它同时承担两件事：按屏幕矩形判断鼠标进没进阅读窗，
/// 以及在唤起区内识别连击、并把叫出窗口的那一击吞掉不让它漏给下面的程序。
///
/// 代价说明：吞掉只能吞最后那一击——前面的点击早已送达下层窗口。
/// 下层拿前两下凑成什么（一次双击、或者干脆自己数一套三击）是它的事，钩子既不参与也不阻止；
/// 只有真叫出了窗口，吞掉才是干净的——叫不出窗口还照吞（总开关关着时就是这样），
/// 下层那一击就白丢了。
/// 吞不吞由回调的返回值决定，见 AppHost.OnLeftButtonDown 里总开关那一段。
/// 回调在装钩子的线程（UI 线程）上执行，处理器里可以直接碰控件，但必须快。
/// </summary>
internal sealed class MouseHook : IDisposable
{
    private readonly NativeMethods.LowLevelMouseProc _callback;
    private IntPtr _handle;

    public MouseHook()
    {
        _callback = OnMouse;
    }

    /// <summary>鼠标移动。参数是物理像素的屏幕坐标。</summary>
    public Action<int, int>? Moved { get; set; }

    /// <summary>左键按下。返回 true 表示吞掉这次按下。</summary>
    public Func<int, int, bool>? LeftButtonDown { get; set; }

    /// <summary>左键抬起。返回 true 表示吞掉这次抬起。</summary>
    public Func<int, int, bool>? LeftButtonUp { get; set; }

    /// <summary>右键按下。取色时用它取消；返回 true 表示吞掉这次点击。</summary>
    public Func<int, int, bool>? RightButtonDown { get; set; }

    /// <summary>
    /// 滚轮。参数是物理像素的屏幕坐标与增量（一格 ±120）；返回 true 表示吞掉这一格。
    /// 走钩子而不是窗口的 MouseWheel，是因为系统把滚轮送给**有焦点的窗口**——
    /// 焦点在设置页、鼠标却在阅读页上时，窗口收不到这一格。
    /// </summary>
    public Func<int, int, int, bool>? Wheel { get; set; }

    public void Install()
    {
        if (_handle != IntPtr.Zero)
        {
            return;
        }

        _handle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WhMouseLl,
            _callback,
            NativeMethods.GetModuleHandle(null),
            0);
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.UnhookWindowsHookEx(_handle);
        _handle = IntPtr.Zero;
    }

    private IntPtr OnMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return NativeMethods.CallNextHookEx(_handle, nCode, wParam, lParam);
        }

        var data = Marshal.PtrToStructure<LowLevelMouseData>(lParam);
        var message = (int)wParam;

        switch (message)
        {
            case NativeMethods.WmMouseMove:
                Moved?.Invoke(data.Point.X, data.Point.Y);
                break;

            case NativeMethods.WmLButtonDown:
                if (LeftButtonDown?.Invoke(data.Point.X, data.Point.Y) == true)
                {
                    return 1;
                }

                break;

            case NativeMethods.WmLButtonUp:
                if (LeftButtonUp?.Invoke(data.Point.X, data.Point.Y) == true)
                {
                    return 1;
                }

                break;

            case NativeMethods.WmMouseWheel:
                // 增量在 MouseData 的高字里，带符号。
                if (Wheel?.Invoke(data.Point.X, data.Point.Y, (short)(data.MouseData >> 16)) == true)
                {
                    return 1;
                }

                break;

            case NativeMethods.WmRButtonDown:
                if (RightButtonDown?.Invoke(data.Point.X, data.Point.Y) == true)
                {
                    return 1;
                }

                break;
        }

        return NativeMethods.CallNextHookEx(_handle, nCode, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LowLevelMouseData
    {
        public Point32 Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }
}
