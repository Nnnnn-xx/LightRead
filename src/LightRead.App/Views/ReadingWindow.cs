using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Threading;
using LightRead.App.Interop;
using LightRead.App.Services;
using LightRead.Core.Config;

namespace LightRead.App.Views;

/// <summary>
/// 阅读窗：无边框、不进任务栏、不进 Alt+Tab、不被录屏捕获。
/// 鼠标：四周六像素交给系统原生缩放；其余区域（页脚那一行也算）按下即准备拖动，
/// 位移超过阈值才算拖，否则抬起时翻页——左键下一页、右键上一页，左右键同按唤出菜单。
/// </summary>
internal sealed class ReadingWindow : Window
{
    private const double ResizeBorder = 6;
    /// <summary>
    /// 判定"这是拖动还是单击"的位移阈值（像素）。
    /// 原来靠长按 400ms 区分，手感很差；改用位移：动超过几个像素才算拖。
    /// 这样按下到开始拖之间没有任何等待，而且"按下不移动"仍然是单击翻页。
    /// </summary>
    private const double DragThreshold = 4;

    /// <summary>
    /// 阅读页内提示停留多久。手动「拉取进度」「上传进度」只要一句「成了没有」，
    /// 在伪装面上多停一会儿都是破绽。
    /// </summary>
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(1.5);

    private readonly AppHost _host;
    private readonly Grid _root = new();
    private readonly Grid _pageHost = new();

    /// <summary>章节首页顶部的章节名。</summary>
    private readonly TextBlock _chapterHeading = new();

    /// <summary>菜单叠加层的按钮。换配色时要跟着变，所以留一份引用。</summary>
    private readonly List<Button> _hubButtons = [];
    private readonly PageRenderer _renderer = new();
    private readonly TextBlock _footer = new();
    private readonly Grid _hubOverlay = new();
    private readonly TextBlock _hubTitle = new();
    private readonly Grid _onboarding = new();
    private readonly ChapterListOverlay _chapters;
    private readonly Border _message = new();
    private readonly Button _retry = new();
    private readonly Button _openShelf = new();
    private readonly TextBlock _messageText = new();

    /// <summary>
    /// 阅读页内的临时提示。跟 <see cref="_message"/> 那条常驻带子分开：这条不吃点击、
    /// 到点自己消失，所以不必挤进带子那套「重试/书架」的按钮排布里。
    /// </summary>
    private readonly Border _toast = new();
    private readonly TextBlock _toastText = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = ToastDuration };
    private Point _dragOrigin;

    private bool _dragArmed;
    private bool _dragFired;
    private bool _hubOpen;
    private bool _onboardingOpen;
    private bool _overlayConsumedClick;
    private bool _chaptersOpen;

    /// <summary>左右键同按这一轮「和弦」是否已经处理过。</summary>
    private bool _chordActive;

    public ReadingWindow(AppHost host)
    {
        _host = host;
        _chapters = new ChapterListOverlay(host, CloseChapterList) { Visibility = Visibility.Collapsed };

        WindowStyle = WindowStyle.None;
        // CanResize 会带上 WS_THICKFRAME，缩放靠它；它那圈非客户区由 WM_NCCALCSIZE 抹掉（见 WndProc）。
        ResizeMode = ResizeMode.CanResize;

        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Black;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        BuildLayout();

        _root.MouseMove += OnRootMouseMove;
        _root.MouseLeftButtonDown += OnRootMouseDown;
        _root.MouseLeftButtonUp += OnRootMouseUp;
        _root.MouseRightButtonDown += OnRootMouseRightButtonDown;
        _root.MouseWheel += OnRootMouseWheel;
        _root.MouseRightButtonUp += OnRootMouseRightButtonUp;
        _root.SizeChanged += (_, _) => _host.Relayout();

        SourceInitialized += OnSourceInitialized;
        Closing += (_, _) => _host.RememberGeometry();
        KeyDown += OnReadingKeyDown;
    }

    /// <summary>
    /// 临时取消/恢复置顶。打开管理窗时会临时取消：管理窗自己不再置顶了，
    /// 如果阅读窗还压在上面，设置界面会被盖住一块。
    /// </summary>
    /// <summary>
    /// 临时置顶/取消置顶（唤起时置顶、管理窗打开时让位）。
    ///
    /// 是否置顶由设置决定，所以这里要再与设置相与：设置关掉时，
    /// 任何临时置顶都不生效——否则"关掉置顶"会在唤起后自己变回置顶。
    /// </summary>
    public void SetTopmost(bool value) => Topmost = value && _host.Behavior.AlwaysOnTop;

    /// <summary>设置改变后重新套用置顶。</summary>
    public void RefreshTopmost() => Topmost = _host.Behavior.AlwaysOnTop;

    /// <summary>窗口句柄。原生钩子、显隐同步和唤起区都要用。</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>正文可用区域，就是分页用的页面盒。</summary>
    public Size PageArea => new(_renderer.ActualWidth, _renderer.ActualHeight);

    public void ApplyAppearance()
    {
        var profile = _host.Profile;
        var background = ScreenColor.FromHex(profile.Background, Colors.Black);

        Background = new SolidColorBrush(background);
        NativeMethods.ApplyFramelessChrome(Handle, ColorRef(background));
        var pageMargin = profile.Margins;
        _pageHost.Margin = new Thickness(
            Math.Max(0, pageMargin.Left),
            Math.Max(0, pageMargin.Top),
            Math.Max(0, pageMargin.Right),
            Math.Max(0, pageMargin.Bottom));

        // 页脚自己的四边距。它紧贴窗口下沿，与正文区那组互不影响。
        var footerMargin = profile.FooterMargins;
        _footer.Margin = new Thickness(
            Math.Max(0, footerMargin.Left),
            Math.Max(0, footerMargin.Top),
            Math.Max(0, footerMargin.Right),
            Math.Max(0, footerMargin.Bottom));
        _footer.Foreground = new SolidColorBrush(
            ScreenColor.FromHex(profile.Foreground, Colors.Gainsboro) is var color
                ? Color.FromArgb(140, color.R, color.G, color.B)
                : Colors.Gainsboro);

        // 叠加层跟阅读页同色，不再压一层灰黑半透明：菜单一出现就"换了个界面"，
        // 在伪装场景里太唐突。同背景色 + 同文字颜色，它看起来就是这一页的一部分。
        var foregroundColor = ScreenColor.FromHex(profile.Foreground, Colors.Gainsboro);
        _hubOverlay.Background = new SolidColorBrush(background);
        _hubTitle.Foreground = new SolidColorBrush(foregroundColor);

        // 菜单与标题跟着外观配置：字体、颜色取自当前方案。
        var fontFamily = new FontFamily(profile.FontFamily);
        var fontSize = Math.Clamp(profile.FontSize, 6, 200);
        // 章节名：独立的标题字号，字重稍重，颜色与正文一致。
        _chapterHeading.FontFamily = fontFamily;
        _chapterHeading.FontSize = Math.Clamp(profile.HeadingFontSize, 6, 200);
        _chapterHeading.FontWeight = profile.HeadingBold ? FontWeights.SemiBold : FontWeights.Normal;

        // 对齐不影响换行：标题横跨整个页面宽度（水平方向默认拉伸），
        // 居中只是把已有的文字左右摆，MeasureHeadingLines 量出来的行数依然准。
        _chapterHeading.TextAlignment = profile.HeadingAlignment == HeadingAlignmentMode.Center
            ? TextAlignment.Center
            : TextAlignment.Left;
        _chapterHeading.Foreground = new SolidColorBrush(foregroundColor);

        _hubTitle.FontFamily = fontFamily;
        _hubTitle.FontSize = fontSize;

        // 按钮字号就是设置里那个值，不乘系数、不限幅——
        // 要的就是"菜单和正文同一个字号"，多一层折算反而说不清它到底是多少。
        var buttonFontSize = fontSize;

        // 圆角模板：颜色注入后重建（模板里的画刷会被冻结、之后改不动）。
        var buttonTemplate = (ControlTemplate)XamlReader.Parse(
            HubButtonSource
                // 静止状态就用阅读背景色本身，不衬灰底：菜单要更低调，
                // "是个按钮"由描边交代，填充只在悬停/按下时出现。
                .Replace("__INPUT__", ScreenColor.ToHex(background))
                .Replace("__DIM__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.34)))
                .Replace("__HOVER__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.22)))
                .Replace("__PRESS__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.34))));

        foreach (var button in _hubButtons)
        {
            button.Template = buttonTemplate;
            button.Foreground = new SolidColorBrush(foregroundColor);
            button.FontFamily = fontFamily;
            button.FontSize = buttonFontSize;
        }

        // 置顶也跟着设置走：直接在构造里写死 true 的话，关掉设置也会是置顶。
        Topmost = _host.Behavior.AlwaysOnTop;

        _chapters.ApplyAppearance(profile);
        RenderPage();
    }

    /// <summary>
    /// 量出标题在页面宽度下会占几行正文。用真正要渲染的那个 TextBlock 去量，
    /// 所以分页让出的空间和实际排版必然一致。
    /// </summary>
    public int MeasureHeadingLines(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return 0;
        }

        var lineHeight = Math.Max(1, _host.Profile.FontSize) * Math.Max(1, _host.Profile.LineSpacing);
        if (lineHeight <= 0)
        {
            return 0;
        }

        var width = Math.Max(40, PageArea.Width);

        // 量之前必须临时置为 Visible。
        //
        // 不在第 0 页时这个控件是 Collapsed，而 WPF 对 Collapsed 元素不做测量、
        // DesiredSize 一律为 0——预留就会算成 0，第 0 页平白多装一行。
        // 这就是"同一章的首页，有时 9 行有时 10 行"的来源：取决于量的时候
        // 标题控件恰好是显示还是隐藏。量完还原，中间没有渲染，不会闪。
        var visibility = _chapterHeading.Visibility;
        _chapterHeading.Visibility = Visibility.Visible;
        try
        {
            _chapterHeading.MaxWidth = width;
            _chapterHeading.Text = title;
            _chapterHeading.Measure(new Size(width, double.PositiveInfinity));
            return Math.Max(0, (int)Math.Ceiling(_chapterHeading.DesiredSize.Height / lineHeight));
        }
        finally
        {
            _chapterHeading.Visibility = visibility;
        }
    }
    public void RenderPage()
    {
        var session = _host.Session;
        var profile = _host.Profile;
        var foreground = new SolidColorBrush(ScreenColor.FromHex(profile.Foreground, Colors.Gainsboro));

        // 行高在这里算一次，Update 与段间距共用——两处各写一遍迟早不一致。
        var lineHeight = Math.Max(1, profile.FontSize) * Math.Max(1, profile.LineSpacing);

        _renderer.Update(
            session.LinesForPage(session.PageIndex),
            new Typeface(
                new FontFamily(profile.FontFamily),
                FontStyles.Normal,
                FontWeights.Normal,
                FontStretches.Normal),
            Math.Clamp(profile.FontSize, 6, 200),
            lineHeight,
            profile.LetterSpacing,
            foreground);

        // 章节首页顶部显示章节名：它占多少行，分页已经让出了多少行。
        var headingText = session.PageIndex == 0 ? session.ChapterTitle : string.Empty;
        var showHeading = !string.IsNullOrWhiteSpace(headingText);
        _chapterHeading.Text = headingText;
        _chapterHeading.Visibility = showHeading ? Visibility.Visible : Visibility.Collapsed;
        // 必须在这里重新量一次：上面刚把 Visibility 从 Collapsed 改成 Visible，
        // 这会让测量失效、DesiredSize 归零——直接读它会把偏移算成 0，
        // 正文第一行就画到标题那一行上去了。
        if (showHeading)
        {
            _chapterHeading.Measure(new Size(_chapterHeading.MaxWidth, double.PositiveInfinity));
            _renderer.TopOffset = _chapterHeading.DesiredSize.Height;
        }
        else
        {
            _renderer.TopOffset = 0;
        }

        // 段间距与分页用的是同一个值：分页按它算每页装几行，渲染按它下移，
        // 两边一旦不同源，段落间距就会把正文挤出页面底部。
        // 与分页用同一个式子：配置里是倍行高，这里换算成高度。
        // 两边一旦不同源，段间距就会把正文挤出页面底部。
        _renderer.ParagraphSpacing = Math.Max(0, profile.ParagraphSpacing) * lineHeight;

        _footer.Text = BuildFooterText();
        var footerVisible = !string.IsNullOrEmpty(_footer.Text);
        var want = footerVisible ? Visibility.Visible : Visibility.Collapsed;
        if (_footer.Visibility != want)
        {
            // 页脚出现或消失会改变正文可用高度（PageArea 就是渲染器的实际尺寸），
            // 而分页是按旧高度算的——不重算的话，最后一行会压进页脚那一带，
            // 或者反过来在底部空出一条。两个方向都是同一个原因。
            //
            // 重算会再次走到这里，但那一次可见性已经相等，不会递归。
            _footer.Visibility = want;
            _host.Relayout();
        }
        _hubTitle.Text = string.IsNullOrEmpty(session.ChapterTitle) ? session.BookName : session.ChapterTitle;
    }

    public void ShowMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _message.Visibility = Visibility.Collapsed;
            return;
        }

        _messageText.Text = text;
        _message.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 阅读页内的临时提示：<see cref="ToastDuration"/> 之后自己收掉；中途再来一条就换掉它、重新计时。
    /// 传 null 或空白等于立刻收掉。它与 <see cref="ShowMessage"/> 那条常驻带子互不干扰——
    /// 手动「拉取进度」「上传进度」的结果走这里，不占页面顶部。
    /// </summary>
    public void ShowToast(string? text)
    {
        _toastTimer.Stop();

        if (string.IsNullOrWhiteSpace(text))
        {
            _toast.Visibility = Visibility.Collapsed;
            return;
        }

        _toastText.Text = text;
        _toast.Visibility = Visibility.Visible;
        _toastTimer.Start();
    }

    public void MaybeShowOnboarding()
    {
        if (!_host.Behavior.HasSeenOnboarding && _host.Session.HasBook)
        {
            ShowOnboarding();
        }
    }

    public void ShowOnboarding()
    {
        _onboardingOpen = true;
        _onboarding.Visibility = Visibility.Visible;
    }

    private string BuildFooterText()
    {
        var session = _host.Session;
        if (!session.HasBook)
        {
            return string.Empty;
        }

        var options = _host.Profile.Footer;
        var parts = new List<string>();

        if (options.ShowChapterProgress)
        {
            parts.Add(options.ChapterProgressAsPercent
                ? $"本章 {session.ChapterFraction * 100:0}%"
                : $"本章 {session.PageIndex + 1}/{Math.Max(1, session.PageCount)} 页");
        }

        if (options.ShowBookProgress)
        {
            parts.Add($"全书 {session.BookFraction * 100:0.0}%");
        }

        return string.Join("    ", parts);
    }

    private void BuildLayout()
    {
        _root.Background = Brushes.Transparent;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // 章节名浮在页面顶端，正文整体下移它的高度，两者不重叠。
        _chapterHeading.VerticalAlignment = VerticalAlignment.Top;
        _chapterHeading.TextWrapping = TextWrapping.Wrap;
        _chapterHeading.Visibility = Visibility.Collapsed;
        _pageHost.Children.Add(_chapterHeading);

        _pageHost.Children.Add(_renderer);
        Grid.SetRow(_pageHost, 0);
        grid.Children.Add(_pageHost);

        _footer.FontSize = 11;
        _footer.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(_footer, 1);
        grid.Children.Add(_footer);

        _root.Children.Add(grid);

        _messageText.Foreground = Brushes.Gainsboro;
        _messageText.FontSize = 12;
        _messageText.TextWrapping = TextWrapping.Wrap;
        _messageText.Margin = new Thickness(10);
        _retry.Content = "重试";
        _retry.Padding = new Thickness(10, 3, 10, 3);
        _retry.Background = new SolidColorBrush(Color.FromArgb(255, 48, 48, 48));
        _retry.Foreground = Brushes.Gainsboro;
        _retry.BorderThickness = new Thickness(0);
        _retry.Click += (_, _) => _ = _host.RetryAsync();

        // 「书架」和「重试」并排：失败之后人只有两条路——再试一次，或者换一本书。
        // 以前只有「重试」，想换书得先把管理窗叫回来，而它不在任务栏，那并不容易。
        _openShelf.Content = "书架";
        _openShelf.Margin = new Thickness(6, 0, 0, 0);
        _openShelf.Padding = new Thickness(10, 3, 10, 3);
        _openShelf.Background = new SolidColorBrush(Color.FromArgb(255, 48, 48, 48));
        _openShelf.Foreground = Brushes.Gainsboro;
        _openShelf.BorderThickness = new Thickness(0);
        _openShelf.Click += (_, _) => _host.OpenManage(ManagePage.Bookshelf);

        // 外边距与左对齐搬到这一行上：两个按钮靠它对齐，各自不必再管。
        var messageActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(10, 0, 10, 10),
        };
        messageActions.Children.Add(_retry);
        messageActions.Children.Add(_openShelf);

        var messagePanel = new StackPanel();
        messagePanel.Children.Add(_messageText);
        messagePanel.Children.Add(messageActions);

        _message.Background = new SolidColorBrush(Color.FromArgb(220, 40, 40, 40));
        _message.Child = messagePanel;
        _message.VerticalAlignment = VerticalAlignment.Top;
        _message.Visibility = Visibility.Collapsed;
        _root.Children.Add(_message);

        // 阅读页内的临时提示：不吃点击、到点自己消失。放在页脚上方居中——
        // 不压正在读的那几行，也不跟页脚抢位置。
        _toastText.Foreground = Brushes.Gainsboro;
        _toastText.FontSize = 12;
        _toastText.TextWrapping = TextWrapping.Wrap;
        _toastText.TextAlignment = TextAlignment.Center;
        _toast.Background = new SolidColorBrush(Color.FromArgb(220, 40, 40, 40));
        _toast.CornerRadius = new CornerRadius(4);
        _toast.Padding = new Thickness(12, 6, 12, 6);
        _toast.Child = _toastText;
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(0, 0, 0, 28);
        // 这一页上左键翻下一页、右键翻上一页、双击还管显隐——提示不能把点击吃掉。
        _toast.IsHitTestVisible = false;
        _toast.Visibility = Visibility.Collapsed;
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _toast.Visibility = Visibility.Collapsed;
        };
        _root.Children.Add(_toast);

        _root.Children.Add(BuildHubMenu());
        _root.Children.Add(BuildOnboarding());
        _root.Children.Add(_chapters);

        Content = _root;
    }

    private UIElement BuildHubMenu()
    {
        // 首帧的颜色交给 ApplyAppearance，这里不预设深色，免得闪一下。
        _hubOverlay.Visibility = Visibility.Collapsed;
        _hubOverlay.MouseLeftButtonDown += (_, e) =>
        {
            // 菜单开着时的这一下只用来关菜单。已经关掉了，所以紧接着冒泡上来的抬起事件
            // 必须被记住并吞掉——否则一次点击会既关菜单又翻一页。
            e.Handled = true;
            _overlayConsumedClick = true;
            CloseHubMenu();
        };

        _hubOverlay.MouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            _overlayConsumedClick = true;
            CloseHubMenu();
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _hubTitle.TextWrapping = TextWrapping.Wrap;
        _hubTitle.TextAlignment = TextAlignment.Center;
        _hubTitle.Margin = new Thickness(12, 0, 12, 14);
        stack.Children.Add(_hubTitle);

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(HubButton("书架", () => _host.OpenManage(ManagePage.Bookshelf)));
        buttons.Children.Add(HubButton("目录", OpenChapterList));
        buttons.Children.Add(HubButton("设置", () => _host.OpenManage(ManagePage.Settings)));
        buttons.Children.Add(HubButton("退出程序", () => _host.RequestExit()));
        stack.Children.Add(buttons);

        // 进度同步另起一行：上面那四个是「去哪儿」，这两个是「跟服务端对一下进度」。
        // 结果都走 ShowMessage 那一行——阅读页只有那一个说话的地方。
        var progressButtons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };
        progressButtons.Children.Add(HubButton("拉取进度", () => _ = _host.PullProgressAsync()));
        progressButtons.Children.Add(HubButton("上传进度", () => _ = _host.PushProgressAsync()));
        stack.Children.Add(progressButtons);

        _hubOverlay.Children.Add(stack);
        return _hubOverlay;
    }

    private Button HubButton(string text, Action action)
    {
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(4),
            Padding = new Thickness(10, 4, 10, 4),
            Background = new SolidColorBrush(Color.FromArgb(255, 48, 48, 48)),
            Foreground = Brushes.Gainsboro,
            BorderThickness = new Thickness(0),
        };

        button.Click += (_, e) =>
        {
            e.Handled = true;

            // 这里不能记「这一下点击要吞掉抬起」那笔账：ButtonBase 把 MouseLeftButtonDown
            // 与 MouseLeftButtonUp 都标成 handled，而且按下时就 CaptureMouse，两个事件都
            // 到不了 _root——账记了也没人核销，留下的那个 true 会把【下一次】点击的抬起吃掉。
            // （背景区域那两处要记，因为那个 Grid 没有捕获：抬起时会落到 _root 上。）
            CloseHubMenu();
            action();
        };

        _hubButtons.Add(button);
        return button;
    }

    private UIElement BuildOnboarding()
    {
        _onboarding.Background = new SolidColorBrush(Color.FromArgb(236, 16, 16, 16));
        _onboarding.Visibility = Visibility.Collapsed;
        _onboarding.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _overlayConsumedClick = true;
            _onboardingOpen = false;
            _onboarding.Visibility = Visibility.Collapsed;
            _host.MarkOnboardingSeen();
        };

        _onboarding.MouseRightButtonDown += (_, e) => e.Handled = true;

        var text = new TextBlock
        {
            Foreground = Brushes.Gainsboro,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14),
            LineHeight = 20,
            Text = """
                   操作说明（点击任意处关闭）

                   翻页　左键下一页、右键上一页，到章边界自动跨章；滚轮同样翻页。
                   菜单　左右键同时按下打开（书架 / 目录 / 设置 / 退出程序，另起一行是拉取/上传进度）；菜单开启时首次单击仅关闭菜单。
                   目录　目录层覆盖整个阅读窗，支持搜索；右下角按钮回到当前章。
                   移动　任意位置按住并拖动即移动窗口。
                   缩放　拖动窗口边缘为系统原生缩放，支持贴边吸附。

                   自动隐藏　鼠标移出窗口即隐藏；在消失位置双击可重新唤出。
                   快捷键　总开关关闭时其余快捷键全部失效；翻页翻章只在阅读页显示着时生效。
                   其余配置　配色、字号、行距、字距、页边距与全部快捷键均在设置页。
                   """,
        };

        _onboarding.Children.Add(text);
        return _onboarding;
    }

    /// <summary>窗口背景色转成 COLORREF（0x00BBGGRR），DWM 的接口要这个格式。</summary>
    /// <summary>按比例混合两个颜色，amount 是 foreground 的占比。</summary>
    private static Color Blend(Color background, Color foreground, double amount) => Color.FromRgb(
        (byte)Math.Round((background.R * (1 - amount)) + (foreground.R * amount)),
        (byte)Math.Round((background.G * (1 - amount)) + (foreground.G * amount)),
        (byte)Math.Round((background.B * (1 - amount)) + (foreground.B * amount)));

    /// <summary>
    /// 菜单按钮的模板。圆角 + 描边，颜色用占位符注入：
    /// 模板里的画刷会被 WPF 冻结、之后改不动，所以每次换配色都重建一份。
    /// </summary>
    private const string HubButtonSource = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         TargetType="Button">
          <Border x:Name="Bd" CornerRadius="6"
                  Background="__INPUT__" BorderBrush="__DIM__" BorderThickness="1">
            <ContentPresenter Margin="{TemplateBinding Padding}"
                              HorizontalAlignment="Center"
                              VerticalAlignment="Center" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Bd" Property="Background" Value="__HOVER__" />
            </Trigger>
            <Trigger Property="IsPressed" Value="True">
              <Setter TargetName="Bd" Property="Background" Value="__PRESS__" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """;

    private static int ColorRef(Color color) => (color.B << 16) | (color.G << 8) | color.R;

    // ---- 命中测试 ----

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        NativeMethods.HideFromTaskbarAndAltTab(handle);
        NativeMethods.RemoveMinimizeAndMaximizeBox(handle);
        NativeMethods.ExcludeFromCapture(handle);
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case NativeMethods.WmNcActivate:
                // 激活状态变化时系统会重绘非客户区——那正是"先点窗口外、再点回窗口内
                // 就沿窗口边缘出现一圈框"的来源。返回 1 表示已处理，别走默认绘制。
                handled = true;
                return new IntPtr(1);

            case NativeMethods.WmNcPaint:
                // 客户区已经铺满整窗，系统不需要再画非客户区。
                handled = true;
                return IntPtr.Zero;

            case NativeMethods.WmNcCalcSize:
                // 把客户区扩到整个窗口矩形。WS_THICKFRAME 留下的那圈六像素非客户区没人绘制，
                // 会直接透出背后的桌面——浅色背景下就是一条白边，伪装当场失效。
                // 这里只是让客户区变大，样式里的 WS_THICKFRAME 还在，所以原生缩放照旧成立。
                handled = true;
                return IntPtr.Zero;

            case NativeMethods.WmNcHitTest:
            {
                // 四周交给系统原生缩放：这样自带系统手感、贴边吸附和标准光标。
                var screenX = unchecked((short)(long)lParam);
                var screenY = unchecked((short)((long)lParam >> 16));
                var border = (int)Math.Round(ResizeBorder * VisualTreeHelper.GetDpi(this).DpiScaleX);
                var local = PointFromScreen(new Point(screenX, screenY));

                var left = local.X < border;
                var right = local.X > ActualWidth - border;
                var top = local.Y < border;
                var bottom = local.Y > ActualHeight - border;

                handled = true;
                if (top && left)
                {
                    return new IntPtr(NativeMethods.HtTopLeft);
                }

                if (top && right)
                {
                    return new IntPtr(NativeMethods.HtTopRight);
                }

                if (bottom && left)
                {
                    return new IntPtr(NativeMethods.HtBottomLeft);
                }

                if (bottom && right)
                {
                    return new IntPtr(NativeMethods.HtBottomRight);
                }

                if (left)
                {
                    return new IntPtr(NativeMethods.HtLeft);
                }

                if (right)
                {
                    return new IntPtr(NativeMethods.HtRight);
                }

                if (top)
                {
                    return new IntPtr(NativeMethods.HtTop);
                }

                if (bottom)
                {
                    return new IntPtr(NativeMethods.HtBottom);
                }

                handled = false;
                return IntPtr.Zero;
            }

            case 0x0231: // WM_ENTERSIZEMOVE：拖动或缩放开始，期间不能自动隐藏
                _host.NotifyReadingDragOrResizeStarted();
                break;

            case 0x0232: // WM_EXITSIZEMOVE
                _host.NotifyReadingDragOrResizeFinished();
                break;
        }

        return IntPtr.Zero;
    }

    // ---- 鼠标手势 ----


    private void OnRootMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button)
        {
            return;
        }

        // 和弦要在「按下」这一刻判定：等抬起，一次和弦和两次独立单击就分不出来了。
        // 判据用事件里的真实按键状态，而不是自己记的「谁按下过」——菜单叠层会吞掉
        // 按下事件，自己记的那份状态在那种时候会失真。
        if (TryFireChord(e))
        {
            return;
        }

        _dragFired = false;

        // 任意位置按下都能拖，不再限定顶部 20%，也不再等 400ms。
        if (!_hubOpen && !_onboardingOpen && !_chaptersOpen)
        {
            _dragArmed = true;
            _dragOrigin = e.GetPosition(_root);
        }
    }

    private void OnRootMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button)
        {
            return;
        }

        if (TryFireChord(e))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 左右键同时按住 = 菜单，先左后右和先右后左都算。
    /// </summary>
    private bool TryFireChord(MouseButtonEventArgs e)
    {
        if (_chordActive ||
            e.LeftButton != MouseButtonState.Pressed ||
            e.RightButton != MouseButtonState.Pressed)
        {
            return false;
        }

        _chordActive = true;
        _dragArmed = false;

        // 和弦之前可能已经有一半点击落在菜单叠层上（它吃掉那次按下并记了一笔账）。
        // 那笔账在这里核销：这一轮的动作是「开合菜单」，不是「关掉菜单再翻一页」。
        _overlayConsumedClick = false;
        ToggleHubMenu();
        return true;
    }

    /// <summary>
    /// 和弦那两个键抬起来时不该再履行各自的单击语义。返回 true 表示这次抬起已被吃掉。
    /// </summary>
    private bool SwallowChordRelease(MouseButtonEventArgs e)
    {
        if (!_chordActive)
        {
            return false;
        }

        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released)
        {
            // 两个都松开了，这一轮和弦结束；下一次左右同按才算新的一次。
            _chordActive = false;
        }

        return true;
    }

    private void OnRootMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var point = e.GetPosition(_root);
        if (Math.Abs(point.X - _dragOrigin.X) < DragThreshold &&
            Math.Abs(point.Y - _dragOrigin.Y) < DragThreshold)
        {
            // 还在阈值内：可能只是一次手抖的单击，继续等。
            return;
        }

        _dragArmed = false;
        _dragFired = true;
        Cursor = Cursors.SizeAll;
        try
        {
            // DragMove 自己会跑一个模态循环直到松开鼠标；期间 Windows 发
            // WM_ENTERSIZEMOVE，自动隐藏因此被挂起（见 WndProc）。
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 鼠标已经松开，忽略。
        }
        finally
        {
            Cursor = Cursors.Arrow;
        }
    }


    private void OnRootMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragArmed = false;

        if (SwallowChordRelease(e))
        {
            return;
        }

        if (_dragFired)
        {
            // 这一次是拖动，不是单击。
            _dragFired = false;
            return;
        }

        if (_overlayConsumedClick)
        {
            // 这一下用来关菜单或关引导，不翻页。
            _overlayConsumedClick = false;
            return;
        }

        if (_hubOpen || _onboardingOpen || _chaptersOpen)
        {
            return;
        }

        // 左键单击 = 下一页。不再按左右半区区分：判据越简单，越不会在窗口正中那条缝上
        // 出错，命中面积也不再随窗口宽度变化。
        _ = _host.NextPageAsync();
    }

    private void OnRootMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (SwallowChordRelease(e))
        {
            e.Handled = true;
            return;
        }

        if (_overlayConsumedClick)
        {
            _overlayConsumedClick = false;
            return;
        }

        if (_hubOpen || _onboardingOpen || _chaptersOpen)
        {
            return;
        }

        // 右键单击 = 上一页。菜单改由左右键同按唤出（见 TryFireChord）。
        _ = _host.PreviousPageAsync();
        e.Handled = true;
    }

    private void OnRootMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_chaptersOpen || !_host.Behavior.WheelTurnsPages)
        {
            return;
        }

        // 固定为"向下滚 = 下一页"，不再做成设置项。
        // 注意 WPF 里 Delta > 0 是滚轮【向上】——原来的写法
        // （Delta > 0 == WheelDownIsNextPage）与字段名"向下是下一页"是反的：
        // 默认 true 时实际是"向上=下一页"。
        var forward = e.Delta < 0;
        _ = forward ? _host.NextPageAsync() : _host.PreviousPageAsync();
        e.Handled = true;
    }

    private void OpenChapterList()
    {
        CloseHubMenu();
        _chapters.ApplyAppearance(_host.Profile);
        _chapters.Refresh();
        _chaptersOpen = true;
        _chapters.Visibility = Visibility.Visible;
    }

    private void CloseChapterList()
    {
        if (!_chaptersOpen)
        {
            return;
        }

        _chaptersOpen = false;
        _chapters.Visibility = Visibility.Collapsed;
    }

    private void OnReadingKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (_chaptersOpen)
        {
            CloseChapterList();
        }
        else if (_hubOpen)
        {
            CloseHubMenu();
        }
    }

    private void ToggleHubMenu()
    {
        if (_hubOpen)
        {
            CloseHubMenu();
            return;
        }

        _hubOpen = true;
        RenderPage();
        _hubOverlay.Visibility = Visibility.Visible;
    }

    private void CloseHubMenu()
    {
        if (!_hubOpen)
        {
            return;
        }

        _hubOpen = false;
        _hubOverlay.Visibility = Visibility.Collapsed;
    }
}
