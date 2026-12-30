using System.Runtime.InteropServices;

namespace LightRead.App.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct Point32
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Rect32
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

/// <summary>
/// 让两个窗口"四不出现"以及处理全局输入所需的全部原生调用。
/// 这一层刻意保持薄——它是适配器，不是被测接缝。
/// </summary>
internal static class NativeMethods
{
    public const int GwlStyle = -16;
    public const int GwlExStyle = -20;
    public const int WsExToolWindow = 0x00000080;
    public const int WsMaximizeBox = 0x00010000;
    public const int WsMinimizeBox = 0x00020000;

    public const uint WdaNone = 0x00000000;
    public const uint WdaExcludeFromCapture = 0x00000011;

    public const int WmMove = 0x0003;
    public const int WmSize = 0x0005;
    public const int WmNcCalcSize = 0x0083;
    public const int WmNcPaint = 0x0085;
    public const int WmNcActivate = 0x0086;
    public const int WmNcHitTest = 0x0084;
    public const int WmHotkey = 0x0312;
    public const int WmMouseMove = 0x0200;
    public const int WmLButtonDown = 0x0201;
    public const int WmLButtonUp = 0x0202;
    public const int WmRButtonDown = 0x0204;
    public const int WmMouseWheel = 0x020A;

    /// <summary>系统的双击判定半径（像素），横纵各自一个。SM_CXDOUBLECLK = 36，SM_CYDOUBLECLK = 37。</summary>
    public const int SmCxDoubleClk = 36;
    public const int SmCyDoubleClk = 37;
    public const int VkControl = 0x11;

    /// <summary>GetAncestor 的 GA_ROOT：从命中到的子窗口往回到顶层窗口。</summary>
    public const uint GaRoot = 2;

    public const int HtClient = 1;
    public const int HtCaption = 2;
    public const int HtLeft = 10;
    public const int HtRight = 11;
    public const int HtTop = 12;
    public const int HtTopLeft = 13;
    public const int HtTopRight = 14;
    public const int HtBottom = 15;
    public const int HtBottomLeft = 16;
    public const int HtBottomRight = 17;

    public const int WhMouseLl = 14;

    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    public static readonly IntPtr HwndMessage = new(-3);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out Point32 point);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);

    /// <summary>屏幕坐标上压着的是哪个窗口。判断"鼠标真的在阅读页上"要用它，不能只看矩形。</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(Point32 point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    /// <summary>修饰键的当前状态。高位为 1 表示按着。</summary>
    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern uint GetPixel(IntPtr hdc, int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc callback, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    /// <summary>系统的双击判定间隔（毫秒）。连击该按它来判，而不是自己写一个常数。</summary>
    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    /// <summary>系统的双击判定半径（像素），横纵各自一个。SM_CXDOUBLECLK = 36，SM_CYDOUBLECLK = 37。</summary>
    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);


    public delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    /// <summary>把窗口标记成工具窗口：不进任务栏，也不进 Alt+Tab 的切换列表。</summary>
    public static void HideFromTaskbarAndAltTab(IntPtr handle)
    {
        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExToolWindow));


    }

    /// <summary>
    /// 去掉最小化与最大化按钮。只有阅读窗需要：它不在任务栏，一旦最小化就再也找不回来；
    /// 而它客户区铺满整窗，最大化会盖住任务栏。管理窗要正常的最小化按钮，所以不能把这件事
    /// 混进 HideFromTaskbarAndAltTab 里。
    /// </summary>
    public static void RemoveMinimizeAndMaximizeBox(IntPtr handle)
    {
        var style = GetWindowLongPtr(handle, GwlStyle).ToInt64();
        SetWindowLongPtr(handle, GwlStyle, new IntPtr(style & ~(WsMaximizeBox | WsMinimizeBox)));
    }


    /// <summary>把窗口从屏幕截图、录屏与屏幕共享里排除掉。</summary>
    // ---- 整块抓屏：一次 BitBlt + 一次 GetDIBits，代替逐点 GetPixel ----
    // 逐点取色每帧要和图形子系统打上百次交道，UI 线程会被占满；
    // 而全局鼠标钩子正装在 UI 线程上，钩子得不到响应，整台机器的鼠标就会卡。

    public const uint Srccopy = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint rop);

    [DllImport("gdi32.dll")]
    public static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);

    // ---- 无边框窗口最大化时把范围收回显示器工作区 ----
    // 非客户区已被 WM_NCCALCSIZE 抹平，系统不再替我们让开任务栏，
    // 所以要在 WM_GETMINMAXINFO 里按工作区手动指定最大化范围。

    public const int WmGetMinMaxInfo = 0x0024;
    public const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct MinMaxInfo
    {
        public Point32 Reserved;
        public Point32 MaxSize;
        public Point32 MaxPosition;
        public Point32 MinTrackSize;
        public Point32 MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    public static bool ExcludeFromCapture(IntPtr handle) =>
        SetWindowDisplayAffinity(handle, WdaExcludeFromCapture);

    public static bool TryGetCursorPosition(out int x, out int y)
    {
        if (GetCursorPos(out var point))
        {
            x = point.X;
            y = point.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>
    /// 只摘掉最小化框。管理窗不在任务栏，一旦最小化就没有直观的入口叫回来
    /// （Alt+Space 的系统菜单里也会跟着消失），所以干脆让它不可能被最小化。
    /// 最大化保留：双击标题栏仍可最大化/还原。
    /// </summary>
    public static void RemoveMinimizeBox(IntPtr handle)
    {
        var style = GetWindowLongPtr(handle, GwlStyle).ToInt64();
        SetWindowLongPtr(handle, GwlStyle, new IntPtr(style & ~WsMinimizeBox));
    }

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaColorNone = unchecked((int)0xFFFFFFFE);
    private const int DoNotRound = 1;
    private const int DwmwaCornerRound = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);


    /// <summary>
    /// 无边框窗口真正无边框的最后一步。只去掉 WS_CAPTION 是不够的：只要窗口还带 WS_THICKFRAME
    /// （为了能缩放），Windows 就会用系统边框色在非客户区画一圈边框——实测是在顶部画了六个像素的
    /// 浅灰白条，正好毁掉伪装。这里让 DWM 不画边框、不圆角，并把可能存在的标题栏也染成背景色。
    /// </summary>
    public static void ApplyFramelessChrome(IntPtr handle, int backgroundRef, bool rounded = false)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        // rounded=true 走系统圆角。阅读窗必须传 false：它是伪装面，
        // 圆角会让它看起来"是个窗口"而不是屏幕的一块。
        SetAttribute(handle, DwmwaWindowCornerPreference, rounded ? DwmwaCornerRound : DoNotRound);
        SetAttribute(handle, DwmwaBorderColor, DwmwaColorNone);
        SetAttribute(handle, DwmwaCaptionColor, backgroundRef);
    }

    private static void SetAttribute(IntPtr handle, int attribute, int value)
    {
        try
        {
            DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }
        catch (DllNotFoundException)
        {
            // 没有 dwmapi（很老的系统）就算了，窗口照样能用，只是可能带一圈边框。
        }
        catch (EntryPointNotFoundException)
        {
            // 老系统不认这几个属性，忽略。
        }
    }
}
