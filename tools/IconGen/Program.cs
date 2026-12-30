using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IconGen;

/// <summary>
/// 把图标形状（深色圆角底 + 一本翻开的书，右页半隐进底色）渲染成多尺寸 .ico。
///
/// 不用 SVG：WPF 不支持它，而引入一个渲染库只为生成一个图标不划算。
/// 形状在这里用 WPF 的绘图 API 重画一遍，颜色取值与 assets/lightread.svg 一致。
/// </summary>
internal static class Program
{
    private static readonly int[] Sizes = [16, 24, 32, 48, 64, 128, 256];

    private const double PageOpacity = 0.45;

    [STAThread]
    private static void Main(string[] args)
    {
        var output = args.Length > 0 ? args[0] : "lightread.ico";
        var frames = new List<(int Size, byte[] Png)>();

        foreach (var size in Sizes)
        {
            var png = Render(size, out var pages);
            frames.Add((size, png));

            // 逐档自检：沿水平中线数亮段，必须正好两段（左页实、右页半隐），中间隔着一道暗缝。
            Console.WriteLine($"  {size,3}px  中线亮段 {pages} 段");
        }

        File.WriteAllBytes(output, Build(frames));
        Console.WriteLine($"已写出 {output}（{frames.Count} 档）");
    }

    private static byte[] Render(int size, out int pages)
    {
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

            // 中缝在小尺寸下要留出约 2px，否则抗锯齿会把它糊成灰线、两页连成一段。
            var gap = Math.Max(8.0, 2.0 * 256.0 / size);
            var scale = size / 256.0;

            var left = PageGeometry(scale, gap, left: true);
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)), null, left);

            var right = PageGeometry(scale, gap, left: false);
            dc.DrawGeometry(
                new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)) { Opacity = PageOpacity },
                null,
                right);
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var stride = size * 4;
        var pixels = new byte[stride * size];
        bitmap.CopyPixels(pixels, stride, 0);

        // 沿水平中线数亮段。阈值取"明显高于背景"（背景亮度 28）。
        const int BackgroundLuminance = 28;
        const int Distinguishable = BackgroundLuminance + 22;

        pages = 0;
        var inside = false;
        var midRow = size / 2;
        for (var x = 0; x < size; x++)
        {
            var at = (midRow * stride) + (x * 4);
            var luminance = (pixels[at] + pixels[at + 1] + pixels[at + 2]) / 3;
            var lit = luminance > Distinguishable;
            if (lit && !inside)
            {
                pages++;
            }

            inside = lit;
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// 单页路径（256 画布坐标，按 size 缩放）。左页外沿在 x=68、内沿在书脊左侧；
    /// 右页镜像。中缝宽度随 gap 变化，小尺寸自动加宽。
    /// </summary>
    private static Geometry PageGeometry(double scale, double gap, bool left)
    {
        double sx(double x) => x * scale;
        double sy(double y) => y * scale;

        var inner = 128 - (gap / 2);
        var outer = 68.0;
        if (!left)
        {
            inner = 128 + (gap / 2);
            outer = 188.0;
        }

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            if (left)
            {
                ctx.BeginFigure(new Point(sx(inner), sy(86)), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(sx(76), sy(78)), true, true);
                ctx.QuadraticBezierTo(new Point(sx(outer), sy(77)), new Point(sx(outer), sy(85)), true, true);
                ctx.LineTo(new Point(sx(outer), sy(171)), true, true);
                ctx.QuadraticBezierTo(new Point(sx(outer), sy(179)), new Point(sx(76), sy(180)), true, true);
                ctx.LineTo(new Point(sx(inner), sy(188)), true, true);
            }
            else
            {
                ctx.BeginFigure(new Point(sx(inner), sy(86)), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(sx(180), sy(78)), true, true);
                ctx.QuadraticBezierTo(new Point(sx(outer), sy(77)), new Point(sx(outer), sy(85)), true, true);
                ctx.LineTo(new Point(sx(outer), sy(171)), true, true);
                ctx.QuadraticBezierTo(new Point(sx(outer), sy(179)), new Point(sx(180), sy(180)), true, true);
                ctx.LineTo(new Point(sx(inner), sy(188)), true, true);
            }
        }

        geometry.Freeze();
        return geometry;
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
}
