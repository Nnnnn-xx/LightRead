using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IconGen;

/// <summary>
/// 把图标形状（深色圆角底 + 逐行变淡的正文行）渲染成多尺寸 .ico。
///
/// 不用 SVG：WPF 不支持它，而引入一个渲染库只为生成一个图标不划算。
/// 形状在这里用 WPF 的绘图 API 重画一遍，颜色取值与 assets/lightread.svg 一致。
/// </summary>
internal static class Program
{
    private static readonly int[] Sizes = [16, 24, 32, 48, 64, 128, 256];

    /// <summary>正文行的透明度：越往下越淡，文字一路淡进背景。</summary>
    private static readonly double[] Opacities = [1.0, 0.66, 0.36, 0.14];

    [STAThread]
    private static void Main(string[] args)
    {
        var output = args.Length > 0 ? args[0] : "lightread.ico";
        var frames = new List<(int Size, byte[] Png)>();

        foreach (var size in Sizes)
        {
            var png = Render(size, out var bands);
            frames.Add((size, png));

            // 逐档自检：数中间那一列有几条亮带。小尺寸若糊成一片，这里会先报出来。
            Console.WriteLine($"  {size,3}px  中间列亮带 {bands} 条");
        }

        File.WriteAllBytes(output, Build(frames));
        Console.WriteLine($"已写出 {output}（{frames.Count} 档）");
    }

    private static byte[] Render(int size, out int bands)
    {
        // 小尺寸换一套更少更粗的行：256 画布上 18px 的行，缩到 16px 只有 1.1px，画不出来。
        var spec = size switch
        {
            <= 16 => new Spec(3, 4.0, 8.0, 1.9, 1.3),
            <= 24 => new Spec(3, 6.0, 12.0, 2.6, 1.8),
            <= 32 => new Spec(4, 8.0, 16.0, 3.0, 2.4),
            _ => new Spec(4, 64.0 / 256 * size, 128.0 / 256 * size, 18.0 / 256 * size, 16.0 / 256 * size),
        };

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            // 圆角底：留 6.25% 边距、圆角约为边长的 0.21——和 SVG 里 16/240/54 的比例一致。
            var inset = size * 0.0625;
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C)),
                null,
                new Rect(inset, inset, size - (inset * 2), size - (inset * 2)),
                size * 0.21,
                size * 0.21);

            var total = (spec.Count * spec.BarHeight) + ((spec.Count - 1) * spec.Gap);
            var top = (size - total) / 2;
            for (var i = 0; i < spec.Count; i++)
            {
                var brush = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3))
                {
                    Opacity = Opacities[Math.Min(i, Opacities.Length - 1)],
                };
                var bar = new Rect(
                    spec.Left,
                    top + (i * (spec.BarHeight + spec.Gap)),
                    spec.BarWidth,
                    spec.BarHeight);
                dc.DrawRoundedRectangle(brush, null, bar, spec.BarHeight / 2, spec.BarHeight / 2);
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var stride = size * 4;
        var pixels = new byte[stride * size];
        bitmap.CopyPixels(pixels, stride, 0);

        // 沿中间那一列数亮带。
        // 阈值不能取"够亮"（128）：四行的透明度是 1.0/0.66/0.36/0.14，
        // 亮度约 243/170/105/58，背景 28——后两行不是"暗"，而是"和背景分得开"。
        // 所以判据是"明显高于背景"，取 50。
        const int BackgroundLuminance = 28;
        const int Distinguishable = BackgroundLuminance + 22;

        bands = 0;
        var inside = false;
        for (var y = 0; y < size; y++)
        {
            var at = (y * stride) + ((size / 2) * 4);
            var luminance = (pixels[at] + pixels[at + 1] + pixels[at + 2]) / 3;
            var lit = luminance > Distinguishable;
            if (lit && !inside)
            {
                bands++;
            }

            inside = lit;
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>拼 ICO 容器：目录 + 每档一张 PNG（Vista 以后支持 PNG 帧，不必再拼 BMP）。</summary>
    private static byte[] Build(List<(int Size, byte[] Png)> frames)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Count);

        var offset = 6 + (16 * frames.Count);
        foreach (var (size, png) in frames)
        {
            // 256 在这个字段里写 0（一个字节放不下 256）。
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(png.Length);
            writer.Write(offset);
            offset += png.Length;
        }

        foreach (var (_, png) in frames)
        {
            writer.Write(png);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private readonly record struct Spec(int Count, double Left, double BarWidth, double BarHeight, double Gap);
}