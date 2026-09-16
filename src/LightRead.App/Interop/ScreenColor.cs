using System.Runtime.InteropServices;
using System.Windows.Media;

namespace LightRead.App.Interop;

/// <summary>全局取色：直接读屏幕 DC 上的那一个像素。调用之前窗口必须先让开。</summary>
internal static class ScreenColor
{
    public static Color PickAtCursor()
    {
        if (!NativeMethods.TryGetCursorPosition(out var x, out var y))
        {
            return Colors.Transparent;
        }

        var screen = NativeMethods.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
        {
            return Colors.Transparent;
        }

        try
        {
            // GetPixel 返回的是 0x00BBGGRR。
            var value = NativeMethods.GetPixel(screen, x, y);
            if (value == 0xFFFFFFFF)
            {
                return Colors.Transparent;
            }

            return Color.FromRgb(
                (byte)(value & 0xFF),
                (byte)((value >> 8) & 0xFF),
                (byte)((value >> 16) & 0xFF));
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>
    /// 取一块矩形区域铺进 buffer（BGRA，行优先）。
    ///
    /// 整块抓：一次 BitBlt + 一次 GetDIBits。这里<b>绝不能</b>逐点 GetPixel ——
    /// 每帧上百次调用会把 UI 线程占满，而全局鼠标钩子正装在 UI 线程上，
    /// 钩子得不到响应，Windows 就会拖住整台机器的鼠标输入。
    /// </summary>
    public static void Sample(int left, int top, int width, int height, byte[] bgra)
    {
        var screen = NativeMethods.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
        {
            return;
        }

        var memory = NativeMethods.CreateCompatibleDC(screen);
        var bitmap = NativeMethods.CreateCompatibleBitmap(screen, width, height);
        var previous = NativeMethods.SelectObject(memory, bitmap);

        try
        {
            if (!NativeMethods.BitBlt(memory, 0, 0, width, height, screen, left, top, NativeMethods.Srccopy))
            {
                return;
            }

            var info = new NativeMethods.BitmapInfo
            {
                Header = new NativeMethods.BitmapInfoHeader
                {
                    Size = Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
                    Width = width,

                    // 负高度表示自上而下，省得再翻一次行序。
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0,
                },
            };

            NativeMethods.GetDIBits(memory, bitmap, 0, (uint)height, bgra, ref info, 0);
        }
        finally
        {
            NativeMethods.SelectObject(memory, previous);
            NativeMethods.DeleteObject(bitmap);
            NativeMethods.DeleteDC(memory);
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    public static string ToHex(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    public static Color FromHex(string? text, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        try
        {
            return (Color)ColorConverter.ConvertFromString(text);
        }
        catch (FormatException)
        {
            return fallback;
        }
    }
}
