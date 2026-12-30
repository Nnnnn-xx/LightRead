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
/// 鼠标：四周六像素交由系统缩放；其余区域按下即准备拖动，位移超过阈值判定为拖动，
/// 否则抬起时翻页（左键下一页、右键上一页）。页脚不再特殊：点它同样翻页。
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
    private readonly Grid _pageHost = new() { ClipToBounds = true };

    /// <summary>章节首页顶部的章节名。</summary>
    private readonly TextBlock _chapterHeading = new();

    /// <summary>菜单叠加层的按钮。换配色时要跟着变，所以留一份引用。</summary>
    private readonly List<Button> _hubButtons = [];
    /// <summary>菜单里那排次要动作（拉取 / 上传进度）：无边框，只在悬停时浮出底色。</summary>
    private readonly List<Button> _hubGhostButtons = [];
    private readonly PageRenderer _renderer = new() { ClipToBounds = true };
    /// <summary>
    /// 页脚：左侧为服务端状态，右侧为章节进度。两端对齐，所以用 Grid 而不是一个文本控件；
    /// 是否显示由外观配置决定，见 <see cref="LightRead.Core.Config.FooterOptions.Show"/>。
    /// </summary>
    private readonly Grid _footer = new();

    private readonly TextBlock _footerServer = new();
    private readonly TextBlock _footerProgress = new();
    private readonly Grid _hubOverlay = new();
    private readonly TextBlock _hubTitle = new();
    private readonly Grid _onboarding = new();
    private readonly SolidColorBrush _onboardingBack = new();
    private readonly SolidColorBrush _onboardingText = new();
    private readonly SolidColorBrush _onboardingDim = new();
    private readonly SolidColorBrush _messageBack = new();
    private readonly SolidColorBrush _messageBorder = new();
    private readonly SolidColorBrush _messageTextBrush = new();
    private readonly SolidColorBrush _toastBack = new();
    private readonly SolidColorBrush _toastBorder = new();
    private readonly SolidColorBrush _toastTextBrush = new();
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

    /// <summary>
    /// 有东西盖在正文上：书架菜单、引导页、章节列表。这些浮层自己吃滚轮，
    /// 全局钩子那条路要知道，否则按住 Ctrl 滚章节列表会变成改字号。
    /// </summary>
    public bool IsOverlayOpen => _hubOpen || _onboardingOpen || _chaptersOpen;

    /// <summary>Ctrl+滚轮改字号攒的增量：触控板一格会给好几次小 Delta（见 FontZoom.NotchStep）。</summary>
    private double _wheelFontAccum;

    /// <summary>
    /// 窗口尺寸变化去抖：拖动边缘时每个尺寸变化都整章重排会把 CPU 拉满，
    /// 停下来（或松开鼠标）再排一次就够。
    /// </summary>
    private readonly DispatcherTimer _resizeRelayout = new() { Interval = TimeSpan.FromMilliseconds(70) };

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
        // 页脚左侧文字随服务端状态变化，与管理窗徽章订阅同一事件。
        _host.ServerStatusChanged += UpdateFooterServerStatus;

        _root.MouseMove += OnRootMouseMove;
        _root.MouseLeftButtonDown += OnRootMouseDown;
        _root.MouseLeftButtonUp += OnRootMouseUp;
        _root.MouseWheel += OnRootMouseWheel;
        _root.MouseRightButtonUp += OnRootMouseRightButtonUp;
        _resizeRelayout.Tick += (_, _) =>
        {
            _resizeRelayout.Stop();
            _host.Relayout();
        };
        _root.SizeChanged += (_, _) =>
        {
            _resizeRelayout.Stop();
            _resizeRelayout.Start();
        };

        // 窗口被拖到另一块缩放比例不同的屏幕上时，字宽会整体变一次。度量里存着 DPI，
        // 所以这里要重来一遍（换度量 → 认尺寸 → 分页 → 重画），否则断行按旧 DPI 算。
        DpiChanged += (_, _) => _host.ApplyAppearance();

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

    public void ApplyAppearance(bool render = true)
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

        // 页脚可以整行关掉：关掉之后它与它占的高度一起退出排版（折叠元素连自己的边距也
        // 不再占位），正文区一直用到窗口下沿——此时正文的下边距对应的就是与窗口的距离。
        // 随后 AppHost.ApplyAppearance 会按新高度重排，所以这一改立刻生效。
        _footer.Visibility = profile.Footer.Show ? Visibility.Visible : Visibility.Collapsed;
        // 两处文字同一配色：略微透明，与正文区分，同时保持低对比度。
        var footerColor = ScreenColor.FromHex(profile.Foreground, Colors.Gainsboro);
        var footerForeground = new SolidColorBrush(Color.FromArgb(140, footerColor.R, footerColor.G, footerColor.B));
        _footerServer.Foreground = footerForeground;
        _footerProgress.Foreground = footerForeground;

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
        // 居中只是把已有的文字左右摆，MeasureHeadingHeight 量出来的高度依然准。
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
                .Replace("__BG__", ScreenColor.ToHex(background))
                .Replace("__BORDER__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.28)))
                .Replace("__HOVER__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.14)))
                .Replace("__PRESS__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.24))));

        var ghostTemplate = (ControlTemplate)XamlReader.Parse(
            HubGhostSource
                .Replace("__BG__", ScreenColor.ToHex(background))
                .Replace("__HOVER__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.12)))
                .Replace("__PRESS__", ScreenColor.ToHex(Blend(background, foregroundColor, 0.20))));

        var foregroundBrush = new SolidColorBrush(foregroundColor);
        var ghostBrush = new SolidColorBrush(Blend(background, foregroundColor, 0.72));

        foreach (var button in _hubButtons)
        {
            button.Template = buttonTemplate;
            button.Foreground = foregroundBrush;
            button.FontFamily = fontFamily;
            button.FontSize = buttonFontSize;
        }

        foreach (var button in _hubGhostButtons)
        {
            button.Template = ghostTemplate;
            button.Foreground = ghostBrush;
            button.FontFamily = fontFamily;
            button.FontSize = buttonFontSize;
        }

        // 提示带与临时提示也跟着阅读配色走，浅色背景下不再是突兀的深灰块。
        _messageBack.Color = Blend(background, foregroundColor, 0.10);
        _messageBorder.Color = Blend(background, foregroundColor, 0.24);
        _messageTextBrush.Color = foregroundColor;
        _toastBack.Color = Blend(background, foregroundColor, 0.12);
        _toastBorder.Color = Blend(background, foregroundColor, 0.22);
        _toastTextBrush.Color = foregroundColor;
        _retry.Template = buttonTemplate;
        _openShelf.Template = buttonTemplate;
        _retry.Foreground = foregroundBrush;
        _openShelf.Foreground = foregroundBrush;

        _onboardingBack.Color = background;
        _onboardingText.Color = foregroundColor;
        _onboardingDim.Color = Blend(background, foregroundColor, 0.62);
        _onboarding.Background = _onboardingBack;

        // 置顶也跟着设置走：直接在构造里写死 true 的话，关掉设置也会是置顶。
        Topmost = _host.Behavior.AlwaysOnTop;

        // 目录层平时是收起的，它的模板/画刷等真正打开目录时再套（OpenChapterList 里已调）；
        // 但它此刻正开着（例如常显阅读页时在设置里换配色），就得当场跟着换。
        if (_chaptersOpen)
        {
            _chapters.ApplyAppearance(profile);
        }

        if (render)
        {
            RenderPage();
        }
    }

    /// <summary>
    /// 量出标题在页面宽度下实际占的高度（像素）。用真正要渲染的那个 TextBlock 去量，
    /// 所以分页让出的空间和实际排版必然一致。按像素给，不按行取整——标题比一整行
    /// 矮的时候，取整成一行会把差值白扔，章节首页就比别的页少装一点。
    /// </summary>
    public double MeasureHeadingHeight(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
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
            return Math.Max(0, _chapterHeading.DesiredSize.Height);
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

        // 行盒高度与字高都从会话里的度量取，绝不在这里按字号重算一遍：
        // 分页用的是度量的数，渲染若自己算一份，两份一旦不同（行距小于自然行高时
        // 度量会抬到自然行高），正文就会越画越靠下、最后几行压到页脚上。
        var lineHeight = session.LineHeight;
        var textHeight = session.TextHeight;

        _renderer.Update(
            session.LinesForPage(session.PageIndex),
            new Typeface(
                new FontFamily(profile.FontFamily),
                FontStyles.Normal,
                FontWeights.Normal,
                FontStretches.Normal),
            Math.Clamp(profile.FontSize, 6, 200),
            lineHeight,
            textHeight,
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

        // 段间距与分页用的是同一个式子：配置里是倍行高，两处都换算成像素。
        // 两边一旦不同源，段间距就会把正文挤出页面底部。
        _renderer.ParagraphSpacing = Math.Max(0, profile.ParagraphSpacing) * lineHeight;

        // 页脚自首帧起即参与排版（是否显示由外观配置决定）：正文区高度不随进度文本的
        // 有无而变化，因此此处无需再触发布局重算。
        _footerProgress.Text = BuildFooterText();
        _footerServer.Text = _host.Server.FooterLabel;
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

        // 页脚：左侧状态、右侧进度，字号相同。
        // 背景透明：页脚不是独立的热区，点它与点正文同义。
        // 高度不设下限：11 号字在 Microsoft YaHei UI 下的行高约 14，撑到 18 会让文字上下
        // 各多出约 2px，看起来像它自带了内边距。让行高自己决定，文字正好占满这一行。
        _footer.Background = Brushes.Transparent;
        _footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        foreach (var line in new[] { _footerServer, _footerProgress })
        {
            line.FontSize = 11;
            line.VerticalAlignment = VerticalAlignment.Center;
        }

        _footerServer.HorizontalAlignment = HorizontalAlignment.Left;
        _footerProgress.HorizontalAlignment = HorizontalAlignment.Right;
        _footer.Children.Add(_footerServer);
        _footer.Children.Add(_footerProgress);
        Grid.SetColumn(_footerProgress, 1);
        Grid.SetRow(_footer, 1);
        grid.Children.Add(_footer);

        _root.Children.Add(grid);

        _messageText.Foreground = _messageTextBrush;
        _messageText.FontSize = 12;
        _messageText.TextWrapping = TextWrapping.Wrap;
        _messageText.Margin = new Thickness(14, 10, 14, 4);
        _retry.Content = "重试";
        _retry.Padding = new Thickness(12, 4, 12, 4);
        _retry.BorderThickness = new Thickness(0);
        _retry.Click += (_, _) => _ = _host.RetryAsync();

        // 「书架」和「重试」并排：失败之后人只有两条路——再试一次，或者换一本书。
        // 以前只有「重试」，想换书得先把管理窗叫回来，而它不在任务栏，那并不容易。
        _openShelf.Content = "书架";
        _openShelf.Margin = new Thickness(6, 0, 0, 0);
        _openShelf.Padding = new Thickness(12, 4, 12, 4);
        _openShelf.BorderThickness = new Thickness(0);
        _openShelf.Click += (_, _) => _host.OpenManage(ManagePage.Bookshelf);

        // 外边距与左对齐搬到这一行上：两个按钮靠它对齐，各自不必再管。
        var messageActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(14, 0, 14, 12),
        };
        messageActions.Children.Add(_retry);
        messageActions.Children.Add(_openShelf);

        var messagePanel = new StackPanel();
        messagePanel.Children.Add(_messageText);
        messagePanel.Children.Add(messageActions);

        _message.Background = _messageBack;
        _message.BorderBrush = _messageBorder;
        _message.BorderThickness = new Thickness(1);
        _message.CornerRadius = new CornerRadius(10);
        _message.Margin = new Thickness(12);
        _message.Child = messagePanel;
        _message.VerticalAlignment = VerticalAlignment.Top;
        _message.Visibility = Visibility.Collapsed;
        _root.Children.Add(_message);

        // 阅读页内的临时提示：不吃点击、到点自己消失。放在页脚上方居中——
        // 不压正在读的那几行，也不跟页脚抢位置。
        _toastText.Foreground = _toastTextBrush;
        _toastText.FontSize = 12;
        _toastText.TextWrapping = TextWrapping.Wrap;
        _toastText.TextAlignment = TextAlignment.Center;
        _toast.Background = _toastBack;
        _toast.BorderBrush = _toastBorder;
        _toast.BorderThickness = new Thickness(1);
        _toast.CornerRadius = new CornerRadius(10);
        _toast.Padding = new Thickness(14, 7, 14, 7);
        _toast.Child = _toastText;
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(0, 0, 0, 32);
        // 这一页上左键翻下一页、右键翻上一页、三击还管显隐——提示不能把点击吃掉。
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
        _hubTitle.FontWeight = FontWeights.SemiBold;
        _hubTitle.Margin = new Thickness(12, 0, 12, 18);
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
            Margin = new Thickness(0, 10, 0, 0),
        };
        progressButtons.Children.Add(HubButton("拉取进度", () => _ = _host.PullProgressAsync(), ghost: true));
        progressButtons.Children.Add(HubButton("上传进度", () => _ = _host.PushProgressAsync(), ghost: true));
        stack.Children.Add(progressButtons);

        _hubOverlay.Children.Add(stack);
        return _hubOverlay;
    }

    private Button HubButton(string text, Action action, bool ghost = false)
    {
        var button = new Button
        {
            Content = text,
            Margin = new Thickness(4),
            Padding = ghost ? new Thickness(14, 6, 14, 6) : new Thickness(16, 7, 16, 7),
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

        if (ghost)
        {
            _hubGhostButtons.Add(button);
        }
        else
        {
            _hubButtons.Add(button);
        }

        return button;
    }

    private UIElement BuildOnboarding()
    {
        _onboarding.Background = _onboardingBack;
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

        var panel = new StackPanel
        {
            MaxWidth = 560,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(24, 20, 24, 24),
        };

        panel.Children.Add(new TextBlock
        {
            Text = "操作说明",
            Foreground = _onboardingText,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 2),
        });
        panel.Children.Add(new TextBlock
        {
            Text = "点击任意处关闭",
            Foreground = _onboardingDim,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 14),
        });
        panel.Children.Add(new Border
        {
            Height = 1,
            Background = _onboardingDim,
            Opacity = 0.35,
            Margin = new Thickness(0, 0, 0, 14),
        });

        void AddRow(string label, string desc)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var name = new TextBlock
            {
                Text = label,
                Foreground = _onboardingDim,
                FontSize = 12,
                LineHeight = 21,
            };
            Grid.SetColumn(name, 0);
            row.Children.Add(name);

            var detail = new TextBlock
            {
                Text = desc,
                Foreground = _onboardingText,
                FontSize = 13,
                LineHeight = 21,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(detail, 1);
            row.Children.Add(detail);
            panel.Children.Add(row);
        }

        AddRow("翻页", "左键下一页、右键上一页，到章边界自动跨章；滚轮同样翻页。");
        AddRow("页脚", "左边显示 web 服务端状态（已连接 / 已断开 / 未配置 / 检测中），右边是本章与全书进度；可在设置页整行关闭。");
        AddRow("菜单", "按 M 开合（书架 / 目录 / 设置 / 退出程序，另起一行是拉取/上传进度）；菜单开启时首次单击仅关闭菜单。");
        AddRow("目录", "目录层覆盖整个阅读窗，支持搜索；右下角按钮回到当前章。");
        AddRow("移动", "任意位置按住并拖动即移动窗口。");
        AddRow("缩放", "拖动窗口边缘为系统原生缩放，支持贴边吸附。");
        AddRow("自动隐藏", "鼠标移出窗口即隐藏；在消失位置三击可重新唤出。");
        AddRow("快捷键", "总开关关闭时其余快捷键全部失效；菜单与翻页翻章只在阅读页显示着时生效。");
        AddRow("其余配置", "配色、字号、行距、字距、页边距与全部快捷键均在设置页。");

        // 默认阅读窗只有 420×320，九行说明放不下——放进可滚动区域，别让下半截直接消失。
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
        };
        scroll.Content = panel;
        _onboarding.Children.Add(scroll);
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
          <Border x:Name="Bd" CornerRadius="8"
                  Background="__BG__" BorderBrush="__BORDER__" BorderThickness="1">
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

    /// <summary>次要动作的模板：无边框，只在悬停/按下时浮出底色。</summary>
    private const string HubGhostSource = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         TargetType="Button">
          <Border x:Name="Bd" CornerRadius="8" Background="__BG__">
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

            case NativeMethods.WmMove:
            case NativeMethods.WmSize:
                // 窗口位置/尺寸变了：刷新缓存的屏幕矩形，鼠标钩子判定进没进窗口时不必每帧 GetWindowRect。
                _host.NotifyReadingBoundsChanged();
                break;

            case 0x0231: // WM_ENTERSIZEMOVE：拖动或缩放开始，期间不能自动隐藏
                _host.NotifyReadingDragOrResizeStarted();
                break;

            case 0x0232: // WM_EXITSIZEMOVE
                // 松手就立刻按最终尺寸重排，不等去抖计时器。
                _resizeRelayout.Stop();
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

        _dragFired = false;

        // 拖动以位移判定：超过阈值算拖动，没超过就算单击（页脚与正文同规则）。
        if (!_hubOpen && !_onboardingOpen && !_chaptersOpen)
        {
            _dragArmed = true;
            _dragOrigin = e.GetPosition(_root);
        }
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
        if (_overlayConsumedClick)
        {
            _overlayConsumedClick = false;
            return;
        }

        if (_hubOpen || _onboardingOpen || _chaptersOpen)
        {
            return;
        }

        // 右键单击 = 上一页。
        _ = _host.PreviousPageAsync();
        e.Handled = true;
    }

    private void OnRootMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // 菜单与引导页盖在正文上时，滚轮不该把背后的书翻页。
        if (_chaptersOpen || _hubOpen || _onboardingOpen)
        {
            return;
        }

        // Ctrl+滚轮改字号：先于翻页判断——按着修饰键就不是想翻页。
        // 开关关着时 Ctrl 不改变滚轮的含义，照旧翻页。
        // 正常这条路走不到：全局钩子（AppHost.OnGlobalWheel）先把它接走了，
        // 而且焦点在别的窗口时只有钩子收得到。这里留着是钩子没装成时的兜底。
        if (_host.Behavior.CtrlWheelAdjustsFontSize && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            var steps = FontZoom.NotchStep(ref _wheelFontAccum, e.Delta);
            if (steps != 0)
            {
                _host.AdjustFontSize(steps);
            }

            e.Handled = true;
            return;
        }

        if (!_host.Behavior.WheelTurnsPages)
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

    /// <summary>
    /// 服务端状态变化时更新页脚左侧的文字。徽章与页脚订阅同一事件、读取同一份快照
    /// （<see cref="AppHost.Server"/>），因此两者不会出现不一致，也无需轮询。
    /// </summary>
    private void UpdateFooterServerStatus() => _footerServer.Text = _host.Server.FooterLabel;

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

    /// <summary>
    /// 开合阅读页菜单。它由「菜单」那条快捷键驱动（默认 M）——那条键只在阅读页显示着的时候
    /// 注册，所以这里不必再判一次可见性。
    /// </summary>
    public void ToggleHubMenu()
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
