using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LightRead.App.Interop;

namespace LightRead.App.Views;

/// <summary>
/// 取色时的放大镜：跟着光标显示放大后的屏幕、光标那一点的颜色与色值。
///
/// 已经进入取色模式这件事必须看得见——之前的表现是"两个窗口突然消失、
/// 然后什么都没有"，你既不知道在取色，也不知道该看哪里。
///
/// 性能上有两个必须守住的点：
/// 1. 读屏幕这一步很贵。实测即使只抓 11x11 也要约 6.9ms——成本在"从屏幕读回来"
///    这个动作本身（GPU 回读），跟抓多大区域基本无关。所以它不能放在 UI 线程上，
///    更不能放进鼠标钩子回调（WH_MOUSE_LL 是同步的，回调慢一点全机器的鼠标都跟着顿）。
/// 2. 一次只允许一个采样在飞。否则采样比刷新慢时请求会堆积，越堆越卡。
/// </summary>
internal sealed class ColorPickOverlay : Window
{
    /// <summary>取样边长。取奇数，正中间那一格才是光标底下那一点。</summary>
    private const int SampleSize = 11;

    /// <summary>每一格放大成多少像素。配 NearestNeighbor 才是硬边方块。</summary>
    private const int Zoom = 11;

    private readonly Image _magnified = new();
    private readonly Border _swatch = new();
    private readonly TextBlock _hex = new();
    private readonly WriteableBitmap _bitmap =
        new(SampleSize, SampleSize, 96, 96, PixelFormats.Bgra32, null);

    /// <summary>后台采样线程写这一份。</summary>
    private readonly byte[] _sampleBuffer = new byte[SampleSize * SampleSize * 4];

    /// <summary>UI 线程渲染用这一份。双缓冲，免得边采边画。</summary>
    private readonly byte[] _renderBuffer = new byte[SampleSize * SampleSize * 4];

    private bool _sampling;
    private bool _measured;

    public ColorPickOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        // 它自己绝不能挡住光标底下那一点。
        IsHitTestVisible = false;

        _magnified.Source = _bitmap;
        _magnified.Width = SampleSize * Zoom;
        _magnified.Height = SampleSize * Zoom;
        _magnified.Stretch = Stretch.Fill;
        RenderOptions.SetBitmapScalingMode(_magnified, BitmapScalingMode.NearestNeighbor);

        var size = SampleSize * Zoom;
        var half = SampleSize / 2;

        // 格子线：一个 Zoom x Zoom 的平铺画刷一次铺满整块，
        // 比画上百条线省事，也不用跟着尺寸算坐标。
        var gridLayer = new Rectangle
        {
            Width = size,
            Height = size,
            IsHitTestVisible = false,
            Fill = new DrawingBrush
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, Zoom, Zoom),
                ViewportUnits = BrushMappingMode.Absolute,
                Drawing = new GeometryDrawing(
                    null,
                    new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)), 1),
                    new RectangleGeometry(new Rect(0, 0, Zoom, Zoom))),
            },
        };

        // 中间那一行、那一列铺半透明浅蓝，形成十字线；
        // 每条都断在中间那一格外面——中心留空，它自己就是最显眼的那个点，
        // 而且不会被蓝色污染，看到的才是要吸的真实颜色。
        var cross = new Canvas { Width = size, Height = size, IsHitTestVisible = false };
        var blue = new SolidColorBrush(Color.FromArgb(0x59, 0x7F, 0xB6, 0xFF));

        void Band(double left, double top, double width, double height)
        {
            var band = new Rectangle { Width = width, Height = height, Fill = blue };
            Canvas.SetLeft(band, left);
            Canvas.SetTop(band, top);
            cross.Children.Add(band);
        }

        Band(0, half * Zoom, half * Zoom, Zoom);
        Band((half + 1) * Zoom, half * Zoom, size - ((half + 1) * Zoom), Zoom);
        Band(half * Zoom, 0, Zoom, half * Zoom);
        Band(half * Zoom, (half + 1) * Zoom, Zoom, size - ((half + 1) * Zoom));

        var loupe = new Grid();
        loupe.Children.Add(_magnified);
        loupe.Children.Add(gridLayer);
        loupe.Children.Add(cross);

        _swatch.Width = 34;
        _swatch.Height = 18;
        _swatch.CornerRadius = new CornerRadius(4);
        _swatch.BorderThickness = new Thickness(1);
        _swatch.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        _swatch.VerticalAlignment = VerticalAlignment.Center;

        _hex.FontSize = 13;
        _hex.FontWeight = FontWeights.SemiBold;
        _hex.Margin = new Thickness(8, 0, 0, 0);
        _hex.VerticalAlignment = VerticalAlignment.Center;
        _hex.Foreground = Brushes.White;

        var readout = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        readout.Children.Add(_swatch);
        readout.Children.Add(_hex);

        var content = new StackPanel();
        content.Children.Add(loupe);
        content.Children.Add(readout);

        // 固定深色面板，不走外观配置：屏幕内容什么颜色都可能，
        // 只有固定底色才能保证放大图和色值在任何背景上都读得清。
        Content = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(240, 18, 18, 18)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Child = content,
        };
    }

    /// <summary>
    /// 请求刷新到光标位置。必须从 UI 线程调用。
    /// 采样走后台线程，UI 线程只负责画——这样帧数拉高也不会把鼠标拖住。
    /// </summary>
    public void Follow(int cursorX, int cursorY)
    {
        // 一次只放一个采样出去：采样比刷新慢时请求会堆积，越堆越卡。
        if (_sampling)
        {
            return;
        }

        _sampling = true;
        var left = cursorX - (SampleSize / 2);
        var top = cursorY - (SampleSize / 2);
        _ = Task.Run(() =>
        {
            ScreenColor.Sample(left, top, SampleSize, SampleSize, _sampleBuffer);
        }).ContinueWith(
            _ => Dispatcher.InvokeAsync(() =>
            {
                _sampling = false;
                Array.Copy(_sampleBuffer, _renderBuffer, _renderBuffer.Length);
                Render(cursorX, cursorY);
            }),
            TaskScheduler.Default);
    }

    private void Render(int cursorX, int cursorY)
    {
        var half = SampleSize / 2;
        _bitmap.WritePixels(new Int32Rect(0, 0, SampleSize, SampleSize), _renderBuffer, SampleSize * 4, 0);

        var center = ((half * SampleSize) + half) * 4;
        var color = Color.FromRgb(
            _renderBuffer[center + 2],
            _renderBuffer[center + 1],
            _renderBuffer[center]);
        _swatch.Background = new SolidColorBrush(color);
        _hex.Text = ScreenColor.ToHex(color);

        // 往右下让开 18px，绝不能盖住正在采样的那一点。
        // 尺寸只量一次：内容尺寸固定，每帧跑 UpdateLayout 等于每帧重排一遍可视化树。
        if (!_measured)
        {
            UpdateLayout();
            _measured = true;
        }

        var width = ActualWidth > 0 ? ActualWidth : 200;
        var height = ActualHeight > 0 ? ActualHeight : 240;
        var right = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
        var bottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;

        Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(cursorX + 18, right - width - 4));
        Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(cursorY + 18, bottom - height - 4));

        if (!IsVisible)
        {
            Show();
        }
    }
}