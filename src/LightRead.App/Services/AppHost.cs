using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LightRead.App.Interop;
using LightRead.App.Views;
using LightRead.Core.Behavior;
using LightRead.Core.Config;
using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Text;

namespace LightRead.App.Services;

/// <summary>
/// 组装根：把配置、Legado 客户端、阅读会话、全局输入和两个窗口接在一起。
/// 所有跨模块的取舍都在这里，窗口本身尽量只负责显示。
/// </summary>
internal sealed class AppHost : IDisposable
{
    private static readonly TimeSpan ProgressThrottle = TimeSpan.FromSeconds(10);

    private readonly ConfigStore _store;
    private readonly DispatcherTimer _progressTimer;

    private AppConfig _config;
    private HttpClient _http;
    private LegadoClient _client;
    private ReaderSession _session;

    private HotkeyManager? _hotkeys;
    private MouseHook? _mouse;
    private ColorPickOverlay? _pickOverlay;
    private Point32 _pickPoint;
    private bool _pickPointValid;

    /// <summary>
    /// 放大镜的刷新节拍。绝不能挂在鼠标钩子里直接画：WH_MOUSE_LL 是同步的，
    /// 回调里做重活（取上百个像素、重排可视化树）会把整台机器的鼠标输入拖死。
    /// 钩子只负责记坐标，绘制在这里按固定节拍做。
    /// </summary>
    private readonly System.Windows.Threading.DispatcherTimer _pickTimer =
        new() { Interval = TimeSpan.FromMilliseconds(33) };
    private AutoHideStateMachine _visibility = new();

    private ReadingWindow? _reading;
    private ManageWindow? _manage;

    private Rect32 _summonRect;
    private bool _cursorInside;
    private bool _swallowNextUp;
    private long _lastClickTicks;
    private Point32 _lastClickPoint;
    private DateTime _lastProgressWrite = DateTime.MinValue;
    private string? _lastError;
    private Func<Task>? _lastFailedAction;

    public AppHost()
    {
        _store = new ConfigStore(ConfigStore.DefaultPath(Environment.ProcessPath ?? "LightRead.exe"));
        _config = _store.Load();
        _http = BuildHttpClient(_config.Behavior.ServerAddress);
        _client = new LegadoClient(_http);
        _session = new ReaderSession(_client, CreateMeasurer());
        _session.MeasureHeadingLines = title => _reading?.MeasureHeadingLines(title) ?? 0;
        _session.ParagraphSpacingSource = () => Math.Max(0, Profile.ParagraphSpacing);

        // 服务端不稳是已知条件，所以位置定期兜底回传一次，而不是只在关键节点上。
        _progressTimer = new DispatcherTimer { Interval = ProgressThrottle };
        _progressTimer.Tick += (_, _) => RequestProgressWrite(force: true);
    }

    public AppConfig Config => _config;

    public AppearanceProfile Profile => _config.CurrentProfile;

    public BehaviorConfig Behavior => _config.Behavior;

    public ReaderSession Session => _session;

    public HotkeyManager? Hotkeys => _hotkeys;

    public string? LastError => _lastError;

    public string ConfigPath => _store.FilePath;

    public void Start()
    {
        _reading = new ReadingWindow(this);
        _manage = new ManageWindow(this);

        ApplyGeometry();
        ApplyAppearance();

        _hotkeys = new HotkeyManager { Pressed = OnHotkeyPressed };
        _hotkeys.Apply(_config.Behavior);

        _mouse = new MouseHook
        {
            Moved = OnMouseMoved,
            LeftButtonDown = OnLeftButtonDown,
            LeftButtonUp = OnLeftButtonUp,
            RightButtonDown = OnRightButtonDown,
        };
        _mouse.Install();

        _pickTimer.Tick += (_, _) =>
        {
            if (_pickPointValid)
            {
                _pickOverlay?.Follow(_pickPoint.X, _pickPoint.Y);
            }
        };

        _visibility = new AutoHideStateMachine();

        if (string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
        {
            // 还没填 web 地址：先开设置页让人把地址填上。阅读窗不出现。
            _visibility.ForceHide();
            SyncVisibility();
            OpenManage(ManagePage.Settings);
        }
        else if (_config.Behavior.LastBookUrl is null)
        {
            // 第一次运行：只开管理窗到书架页，阅读窗不出现。
            _visibility.ForceHide();
            SyncVisibility();
            OpenManage(ManagePage.Bookshelf);
        }
        else
        {
            _visibility.Started();
            SyncVisibility();
            _ = ResumeLastBookAsync();
        }

        SyncKeepVisible();

        _progressTimer.Start();
        _ = ProbeServerAsync();
    }

    // ---- 外观与几何 ----

    public void ApplyAppearance()
    {
        // 顺序是这件事的关键，不能换回去。
        //
        // 第 0 步：先换度量。字号、行距、字距、字体全在度量里，而分页只用度量算行高与断行。
        // 漏掉这一步的表现就是你看到的那个：渲染层按【新】字号画，分页却还用【旧】行高——
        // "字号调小了，行数还是那么几行，底下明明还能放一行"。
        //
        // 为什么必须在这里换：设置页改字号走的是 MutateProfile → AddOrReplaceProfile，
        // 切方案走 SelectProfile，两者都只落到 ApplyAppearance；UpdateMeasurer 全项目
        // 只有这里调得到（UpdateProfile 里曾经也换一次，已删：两条路各换一次只会白重排两遍）。
        _session.UpdateMeasurer(CreateMeasurer());

        // 套用外观改的正是 _pageHost / _footer 的边距与字体，而它内部会渲染一次。
        // 先分页后套用的话：分页按【旧】边距的尺寸算，画面却按【新】边距画，
        // 而且改完之后没有任何人再分页、再重画——永远差一步。表现就是
        // "把边距改回去了，还是一大堆边距"。
        //
        // 正确次序：先换度量 → 再套用外观（改尺寸）→ 分页（UpdateLayout 保证读到的是新尺寸）
        // → 再画一次（把新分页结果画出来；ReadingWindow 内部那次画的是旧结果）。
        _reading?.ApplyAppearance();
        _manage?.ApplyAppearance();

        _session.Relayout(CurrentPageBox(), CurrentSanitizerOptions());
        _reading?.RenderPage();
    }

    public void Relayout()
    {
        if (_reading is null)
        {
            return;
        }

        // 页面盒变了就重排；阅读锚点保持不变，所以位置不会漂。
        _session.Relayout(CurrentPageBox(), CurrentSanitizerOptions());
        _reading.RenderPage();
    }

    public PageBox CurrentPageBox()
    {
        // 取尺寸之前先把布局跑完。
        //
        // PageArea 用的是渲染器的 ActualWidth/ActualHeight，那是【上一次】布局
        // 的结果。改完边距立刻分页的话，拿到的是旧高度，分页按旧高度算、
        // 随后布局按新边距画——两边差一次改动，表现就是"改回去以后边距还留着"。
        // UpdateLayout 只在有脏标记时才真正做事，这里改边距/字号本来就该重排。
        _reading?.UpdateLayout();

        var area = _reading?.PageArea ?? new Size(400, 260);
        return new PageBox(Math.Max(40, area.Width), Math.Max(20, area.Height));
    }

    public SanitizerOptions CurrentSanitizerOptions() =>
        new() { StripParagraphIndent = _config.Behavior.StripParagraphIndent };

    private void ApplyGeometry()
    {
        if (_reading is not null)
        {
            var geometry = _config.Behavior.ReadingWindow;
            _reading.Width = Math.Max(200, geometry.Width);
            _reading.Height = Math.Max(150, geometry.Height);
            if (geometry.Left is { } left && geometry.Top is { } top)
            {
                _reading.Left = left;
                _reading.Top = top;
            }
            else
            {
                _reading.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        if (_manage is not null)
        {
            var geometry = _config.Behavior.ManageWindow;
            _manage.Width = Math.Max(600, geometry.Width);
            _manage.Height = Math.Max(400, geometry.Height);
            _manage.WindowStartupLocation = geometry.Left is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.Manual;
            if (geometry.Left is { } left && geometry.Top is { } top)
            {
                _manage.Left = left;
                _manage.Top = top;
            }
        }
    }

    public void RememberGeometry()
    {
        var reading = _config.Behavior.ReadingWindow;
        var manage = _config.Behavior.ManageWindow;

        if (_reading is not null && _reading.IsVisible)
        {
            reading = new WindowGeometry(_reading.Width, _reading.Height, _reading.Left, _reading.Top);
        }

        if (_manage is not null && _manage.IsVisible)
        {
            manage = new WindowGeometry(_manage.Width, _manage.Height, _manage.Left, _manage.Top);
        }

        UpdateBehavior(_config.Behavior with { ReadingWindow = reading, ManageWindow = manage });
    }

    private ITextMeasurer CreateMeasurer()
    {
        var profile = _config.CurrentProfile;
        var pixelsPerDip = VisualTreeHelper.GetDpi(new DrawingVisual()).PixelsPerDip;
        return new WpfTextMeasurer(
            new Typeface(new FontFamily(profile.FontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            Math.Clamp(profile.FontSize, 6, 200),
            Math.Max(1, profile.FontSize) * Math.Max(1, profile.LineSpacing),
            profile.LetterSpacing,
            pixelsPerDip);
    }

    // ---- 配置写入 ----

    /// <summary>配置写不进去（例如程序放在只读目录）时要让人看见，而不是以为存上了。</summary>
    public bool LastSaveFailed { get; private set; }

    public string? LastSaveError { get; private set; }

    private void Persist()
    {
        LastSaveFailed = !_store.Save(_config);
        LastSaveError = LastSaveFailed ? _store.LastError : null;
    }

    public void UpdateBehavior(BehaviorConfig behavior)
    {
        _config = _config.WithBehavior(behavior);
        Persist();
    }

    public void UpdateProfile(AppearanceProfile profile)
    {
        // 换配色或字号不能把正在读的书关掉：重排即可，阅读锚点原样保留。
        // 度量不在这里换——ApplyAppearance 会换（放一处，别让两条路各换一次）。
        _config = _config.WithCurrentProfile(profile);
        Persist();
        _lastError = null;
        ApplyAppearance();
    }

    /// <summary>录入快捷键期间把全局热键摘掉，录完再按当前可见性装回去。</summary>
    public void SetHotkeysSuspended(bool suspended)
    {
        if (suspended)
        {
            _hotkeys?.Suspend();
            return;
        }

        _hotkeys?.Resume();
        _hotkeys?.SetNavigationEnabled(_visibility.Visibility != ReadingVisibility.Hidden);
    }

    public void SetManageTheme(ManageThemeMode mode)
    {
        UpdateBehavior(_config.Behavior with { ManageTheme = mode });
        _manage?.ApplyTheme();
    }

    public void SelectProfile(string name)
    {
        _config = _config with { CurrentProfileName = name };
        Persist();
        ApplyAppearance();
    }

    public void AddOrReplaceProfile(AppearanceProfile profile, bool makeCurrent)
    {
        _config = _config.WithCurrentProfile(profile);
        if (makeCurrent)
        {
            _config = _config with { CurrentProfileName = profile.Name };
        }

        Persist();
        ApplyAppearance();
    }

    public void RemoveProfile(string name)
    {
        if (_config.Profiles.Count <= 1)
        {
            return;
        }

        var profiles = _config.Profiles.Where(p => p.Name != name).ToList();
        _config = _config with
        {
            Profiles = profiles,
            CurrentProfileName = _config.CurrentProfileName == name ? profiles[0].Name : _config.CurrentProfileName,
        };
        Persist();
        ApplyAppearance();
    }

    public void ApplyServerAddress(string address)
    {
        var normalized = address.Trim();
        _config = _config.WithBehavior(_config.Behavior with { ServerAddress = normalized });
        Persist();

        _http.Dispose();
        _http = BuildHttpClient(normalized);
        _client = new LegadoClient(_http);
        _session = new ReaderSession(_client, CreateMeasurer());

        // 换了地址就等于换了一个书库：书架要重读，上次那本也要重新接上。
        _ = _manage?.RefreshBookshelfAsync();

        if (_config.Behavior.LastBookUrl is not null)
        {
            _ = ResumeLastBookAsync();
        }
    }

    private static HttpClient BuildHttpClient(string address)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        if (Uri.TryCreate(address, UriKind.Absolute, out var baseAddress))
        {
            client.BaseAddress = baseAddress;
        }

        return client;
    }

    // ---- 全局输入 ----

    private void OnHotkeyPressed(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.MasterSwitch:
                _visibility.SetMasterSwitch(!_visibility.MasterSwitchOn);
                SyncVisibility();
                break;
            case HotkeyAction.ManageWindow:
                SummonManageWindow();
                break;
            case HotkeyAction.PreviousPage:
                _ = PreviousPageAsync();
                break;
            case HotkeyAction.NextPage:
                _ = NextPageAsync();
                break;
            case HotkeyAction.PreviousChapter:
                _ = PreviousChapterAsync();
                break;
            case HotkeyAction.NextChapter:
                _ = NextChapterAsync();
                break;

            case HotkeyAction.CancelPick:
                TryCancelColorPick();
                break;
        }
    }

    private void OnMouseMoved(int x, int y)
    {
        // 取色进行中：只记下最新坐标，绘制交给 _pickTimer。
        // 这里多花一毫秒，全机器的鼠标就跟着顿一下。
        if (_colorPickCallback is not null)
        {
            _pickPoint = new Point32 { X = x, Y = y };
            _pickPointValid = true;
            return;
        }

        if (_visibility.Visibility == ReadingVisibility.Hidden)
        {
            return;
        }

        var inside = IsCursorInsideReadingWindow();
        if (inside == _cursorInside)
        {
            return;
        }

        _cursorInside = inside;
        if (inside)
        {
            _visibility.MouseEntered();
        }
        else
        {
            _visibility.MouseLeft();
        }

        SyncVisibility();
    }

    private Action<Color>? _colorPickCallback;

    /// <summary>
    /// 取色模式：两个窗口一起让开，好吸到它们原本压住的那块屏幕；下一次点击取色并被吞掉。
    /// </summary>
    public void BeginColorPick(Action<Color> completed)
    {
        _colorPickCallback = completed;
        _visibility.ForceHide();
        SyncVisibility();
        _manage?.Hide();

        // 放大镜：让"已经进入取色模式"这件事看得见，顺便显示当前吸到的颜色。
        _pickOverlay ??= new ColorPickOverlay();
        if (NativeMethods.TryGetCursorPosition(out var pickX, out var pickY))
        {
            _pickPoint = new Point32 { X = pickX, Y = pickY };
            _pickPointValid = true;
            _pickOverlay.Follow(pickX, pickY);
        }

        _pickTimer.Start();

        // Esc 只在取色期间占用；收尾时一定会被释放，见 EndColorPick。
        _hotkeys?.RegisterCancelKey();
    }

    /// <summary>取色收尾（取到或取消都走这里）：收掉放大镜与计时器，并把 Esc 还回去。</summary>
    private void EndColorPick()
    {
        _colorPickCallback = null;
        _pickTimer.Stop();
        _pickPointValid = false;
        _pickOverlay?.Hide();
        _hotkeys?.ReleaseCancelKey();
    }

    /// <summary>把管理窗放回来。取到与取消都要做。</summary>
    private void RestoreManageAfterPick()
    {
        if (_manage is not null && !_manage.IsVisible && _visibility.IsSuspended)
        {
            _manage.Show();
            _manage.Activate();
        }
    }

    /// <summary>取消取色：不回调，颜色保持原样。</summary>
    private bool TryCancelColorPick()
    {
        if (_colorPickCallback is null)
        {
            return false;
        }

        EndColorPick();
        RestoreManageAfterPick();
        _visibility.Summoned();
        SyncVisibility();
        return true;
    }

    private bool TryCompleteColorPick()
    {
        if (_colorPickCallback is not { } callback)
        {
            return false;
        }

        EndColorPick();
        var color = ScreenColor.PickAtCursor();
        RestoreManageAfterPick();
        _visibility.Summoned();
        SyncVisibility();
        callback(color);
        return true;
    }

    /// <summary>
    /// 唤起用的那次双击：吞掉第二次按下（以及配对的抬起），所以下层不会触发双击语义。
    /// 第一次按下早已送达下层，这是全局钩子能做到的极限。
    /// </summary>
    /// <summary>取色期间右键 = 放弃这次取色。吞掉这次点击，下层不会弹出右键菜单。</summary>
    private bool OnRightButtonDown(int x, int y) => TryCancelColorPick();

    private bool OnLeftButtonDown(int x, int y)
    {
        if (TryCompleteColorPick())
        {
            // 取色的那一次点击不传给下层。
            return true;
        }

        var now = Environment.TickCount64;
        var isDoubleClick = _lastClickTicks != 0 &&
                            now - _lastClickTicks <= 500 &&
                            Math.Abs(x - _lastClickPoint.X) <= 4 &&
                            Math.Abs(y - _lastClickPoint.Y) <= 4;

        _lastClickTicks = now;
        _lastClickPoint = new Point32 { X = x, Y = y };

        if (!isDoubleClick || _visibility.Visibility != ReadingVisibility.Hidden)
        {
            return false;
        }

        if (!IsInsideSummonRect(x, y))
        {
            return false;
        }

        _lastClickTicks = 0;
        Summon(alsoReading: true);
        _swallowNextUp = true;
        return true;
    }

    private bool OnLeftButtonUp(int x, int y)
    {
        if (!_swallowNextUp)
        {
            return false;
        }

        _swallowNextUp = false;
        return true;
    }

    // ---- 显隐 ----

    /// <param name="alsoReading">
    /// 双击召唤时为真：语义是"我要看阅读页"。管理窗开着时默认是把阅读窗让开的，
    /// 但双击属于明确要求，所以除了把管理窗提到前面，也把阅读窗显示出来。
    /// 单实例信号为假——那一次只是想找回丢失的管理窗，不该顺带把阅读窗翻出来。
    /// </param>
    public void Summon(bool alsoReading = false)
    {
        // 管理窗不在任务栏，去掉置顶之后它可能被别的程序盖住，也可能被最小化之后无处可寻。
        // 再启动一次 exe（单实例会把信号转到这里）就能把它叫回来。
        if (_manage is { IsVisible: true })
        {
            if (_manage.WindowState == WindowState.Minimized)
            {
                _manage.WindowState = WindowState.Normal;
            }

            _manage.Activate();

            if (alsoReading)
            {
                // 明确要看阅读页，就不再受"管理窗开着"那条挂起约束——
                // 那条挂起是为常显（调色）场景准备的：别让阅读页在调色时自己溜走。
                // 这里是双击叫出来的，鼠标移开就该照常隐藏。
                // 顺序要紧：先解除挂起再唤起，否则 Summoned 之后仍被挂起压着。
                _visibility.Resume(HideSuspendReason.ManageWindowOpen, IsCursorInsideReadingWindow());

                // 管理窗开着时它会被压在下面，所以要重新置顶再显示。
                _reading?.SetTopmost(true);
                _visibility.Summoned();
                SyncVisibility();
                _reading?.Activate();
            }

            return;
        }

        if (_visibility.MasterSwitchOn && _visibility.Visibility == ReadingVisibility.Hidden && _config.Behavior.LastBookUrl is null)
        {
            // 还没选过书，唤起就开书架。
            OpenManage(ManagePage.Bookshelf);
            return;
        }

        _visibility.Summoned();
        SyncVisibility();
        _reading?.Activate();
    }

    /// <summary>
    /// 全局快捷键开/关管理窗。总开关关着时不生效——那一档的语义是"除总开关以外全部失效"。
    ///
    /// 它顶替的是"再启动一次 exe 把管理窗找回来"那条路：管理窗不进任务栏、也不进 Alt+Tab，
    /// 被最小化或被别的窗口盖住之后就很难找。页码传 null，表示停在上次那一页——
    /// 这个入口的语义是"把管理窗还给我"，不该顺手把书架/设置换掉。
    /// </summary>
    private void SummonManageWindow()
    {
        // 取色期间不理会：那时两个窗口是特意让开的，弹回来正好盖住要吸的那块屏幕。
        if (!_visibility.MasterSwitchOn || _colorPickCallback is not null)
        {
            return;
        }

        // 已经开着、而且就在前面：再按一次是收起来。走 CloseManage 而不是 Hide——
        // 它顺手解除"管理窗开着"这个挂起，并让阅读窗按鼠标实际位置决定要不要回来，
        // 跟管理窗自己的关闭按钮是同一条路径。
        if (_manage is { IsVisible: true, IsActive: true })
        {
            CloseManage();
            return;
        }

        // 其余都归"把它弄到前面来"：从没开过、被别的窗口盖住、被最小化。
        OpenManage();
    }

    public void NotifyReadingDragOrResizeStarted()
    {
        _visibility.Suspend(HideSuspendReason.DraggingOrResizing);
    }

    public void NotifyReadingDragOrResizeFinished()
    {
        _visibility.Resume(HideSuspendReason.DraggingOrResizing, IsCursorInsideReadingWindow());
        SyncVisibility();
        RememberGeometry();
        Relayout();
    }



    private void SyncVisibility()
    {
        if (_reading is null || _hotkeys is null)
        {
            return;
        }
        // 应用正在退出时不要 Show()：WPF 已经在逐个关窗口，此时 Show 会抛
        // InvalidOperationException（"关闭窗口后，无法设置可见性…"），
        // 把一次正常退出变成一条崩溃日志。退出流程不需要再同步可见性。
        if (Application.Current?.Dispatcher.HasShutdownStarted == true)
        {
            return;
        }





        var shouldBeVisible = _visibility.Visibility != ReadingVisibility.Hidden;

        if (shouldBeVisible)
        {
            if (!_reading.IsVisible)
            {
                _reading.Show();
            }
        }
        else if (_reading.IsVisible)
        {
            CaptureSummonRect();
            PersistAnchor();
            RequestProgressWrite(force: true);
            _reading.Hide();
        }

        _hotkeys.SetNavigationEnabled(shouldBeVisible);
    }

    private void CaptureSummonRect()
    {
        var handle = _reading?.Handle;
        if (handle is { } value && value != IntPtr.Zero &&
            NativeMethods.GetWindowRect(value, out var rect))
        {
            _summonRect = rect;
        }
    }

    private bool IsInsideSummonRect(int x, int y) =>
        _summonRect.Width > 0 &&
        x >= _summonRect.Left && x < _summonRect.Right &&
        y >= _summonRect.Top && y < _summonRect.Bottom;

    public bool IsCursorInsideReadingWindow()
    {
        if (_reading is null || !_reading.IsVisible)
        {
            return false;
        }

        var handle = _reading.Handle;
        if (handle == IntPtr.Zero ||
            !NativeMethods.GetWindowRect(handle, out var rect) ||
            !NativeMethods.TryGetCursorPosition(out var x, out var y))
        {
            return false;
        }

        return x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    // ---- 管理窗 ----

    /// <param name="page">
    /// 落到哪一页。不给（null）就停在上次那一页：全局快捷键那条路是"把管理窗还给我"，
    /// 不该顺手把正在看的那页换掉。
    /// </param>
    public void OpenManage(ManagePage? page = null)
    {
        if (_manage is null)
        {
            return;
        }

        // 不给页码就停在上次那一页——"把管理窗还给我"不该顺手把正在看的那页换掉。
        var target = page ?? _manage.CurrentPage;

        if (target == ManagePage.Bookshelf)
        {
            _ = _manage.RefreshBookshelfAsync();
        }

        // 管理窗自己不再置顶；阅读窗临时退出置顶层，管理窗激活后就在它上面。
        _reading?.SetTopmost(false);

        _visibility.Suspend(HideSuspendReason.ManageWindowOpen);

        // 默认把阅读窗让开：两个窗口叠着容易看错、也挡着设置。
        // 但"常显阅读页"打开时保留它——调外观需要一边改一边看效果。
        // 收起来就不再自动还原：阅读窗只认两种出现时机——刚启动时显示、
        // 以及双击唤醒。它是伪装面，自己冒出来反而会打扰你正在做的事。
        if (!_config.Behavior.KeepReadingVisible && _visibility.Visibility != ReadingVisibility.Hidden)
        {
            _visibility.ForceHide();
        }

        SyncVisibility();

        _manage.ShowPage(target);

        // 它不在任务栏，一旦被最小化就没有别的入口能叫回来，所以唤起时先还原。
        if (_manage.WindowState == WindowState.Minimized)
        {
            _manage.WindowState = WindowState.Normal;
        }

        if (!_manage.IsVisible)
        {
            // 唤起时居中。已经开着就不要跳，免得正在看的时候窗口忽然挪位置。
            _manage.CenterOnScreen();
            _manage.Show();
        }

        _manage.Activate();
    }

    public void CloseManage()
    {
        _manage?.Hide();
        _reading?.SetTopmost(true);
        _visibility.Resume(HideSuspendReason.ManageWindowOpen, IsCursorInsideReadingWindow());
        SyncVisibility();
    }

    /// <summary>
    /// 调外观时用：打开就让阅读窗显示出来（管理窗开着也显示），关掉就照旧让开。
    /// 立刻生效，不用关掉管理窗再开一次。
    /// </summary>
    /// <summary>
    /// 常显与"暂停自动隐藏"同步：开着常显就一直挂起，鼠标移开也不会隐藏。
    /// 关掉时按鼠标实际位置判定——鼠标已在窗口外就顺势隐藏，不留一个赖着不走的窗口。
    /// </summary>
    private void SyncKeepVisible()
    {
        if (_config.Behavior.KeepReadingVisible)
        {
            _visibility.Suspend(HideSuspendReason.KeepVisible);
        }
        else
        {
            _visibility.Resume(HideSuspendReason.KeepVisible, IsCursorInsideReadingWindow());
        }
    }

    public void SetAlwaysOnTop(bool value)
    {
        UpdateBehavior(_config.Behavior with { AlwaysOnTop = value });
        _reading?.RefreshTopmost();
    }

    public void SetKeepReadingVisible(bool value)
    {
        UpdateBehavior(_config.Behavior with { KeepReadingVisible = value });
        SyncKeepVisible();

        if (_manage?.IsVisible != true)
        {
            return;
        }

        if (value)
        {
            _visibility.Summoned();
        }
        else if (_visibility.Visibility != ReadingVisibility.Hidden)
        {
            _visibility.ForceHide();
        }

        SyncVisibility();
    }

    public ManageWindow? Manage => _manage;

    // ---- 阅读 ----

    public async Task ResumeLastBookAsync()
    {
        var target = _config.Behavior.LastBookUrl;
        if (target is null)
        {
            return;
        }

        var shelf = await _client.GetBookshelfAsync();
        if (!shelf.IsSuccess || shelf.Value is null)
        {
            _lastError = shelf.ErrorMessage;
            _reading?.ShowMessage(_lastError);
            return;
        }

        var book = shelf.Value.FirstOrDefault(b => b.BookUrl == target);
        if (book is null)
        {
            _lastError = "上次读的那本书已经不在书架上了";
            OpenManage(ManagePage.Bookshelf);
            return;
        }

        await OpenBookAsync(book);
    }

    public async Task OpenBookAsync(Book book)
    {
        var anchor = _config.Behavior.Positions.TryGetValue(book.BookUrl, out var saved)
            ? saved
            : new ReadingAnchor(book.DurChapterIndex, book.DurChapterPos);

        // 先按当前窗口尺寸排一次，再把阅读窗叫出来。
        var outcome = await _session.OpenAsync(book, anchor, CurrentPageBox(), CurrentSanitizerOptions());
        if (!outcome.IsSuccess)
        {
            _lastError = outcome.ErrorMessage;
            _lastFailedAction = () => OpenBookAsync(book);
            _reading?.ShowMessage(_lastError);
            return;
        }

        _lastError = null;
        UpdateBehavior(_config.Behavior with { LastBookUrl = book.BookUrl });
        PersistAnchor();

        CloseManage();
        _visibility.Summoned();
        SyncVisibility();
        _reading?.RenderPage();
        _reading?.MaybeShowOnboarding();
    }

    public Task NextPageAsync() => NavigateAsync(() => _session.NextPageAsync());

    public Task PreviousPageAsync() => NavigateAsync(() => _session.PreviousPageAsync());

    public Task NextChapterAsync() => NavigateAsync(() => _session.NextChapterAsync());

    public Task PreviousChapterAsync() => NavigateAsync(() => _session.PreviousChapterAsync());

    public async Task GoToChapterAsync(int chapterIndex)
    {
        await NavigateAsync(() => _session.GoToChapterAsync(chapterIndex, 0));
        CloseManage();
        SyncVisibility();
    }

    private async Task NavigateAsync(Func<Task<OpenOutcome>> navigation)
    {
        var outcome = await navigation();
        if (!outcome.IsSuccess)
        {
            _lastError = outcome.ErrorMessage;
            _lastFailedAction = () => NavigateAsync(navigation);
            _reading?.ShowMessage(_lastError);
            return;
        }

        _lastError = null;
        _reading?.RenderPage();
        PersistAnchor();
        RequestProgressWrite(force: false);
    }

    public void RefreshReadingPage()
    {
        _reading?.RenderPage();
        _reading?.MaybeShowOnboarding();
    }

    // ---- 进度 ----

    public void PersistAnchor()
    {
        var book = _session.CurrentBook;
        if (book is null)
        {
            return;
        }

        var positions = new Dictionary<string, ReadingAnchor>(_config.Behavior.Positions, StringComparer.Ordinal)
        {
            [book.BookUrl] = _session.Anchor,
        };

        UpdateBehavior(_config.Behavior with { Positions = positions, LastBookUrl = book.BookUrl });
    }

    public void RequestProgressWrite(bool force)
    {
        var book = _session.CurrentBook;
        if (book is null)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (!force && now - _lastProgressWrite < ProgressThrottle)
        {
            return;
        }

        _lastProgressWrite = now;
        _ = WriteProgressAsync(_session.Anchor, _session.ChapterTitle);
    }

    public void FlushProgress() => RequestProgressWrite(force: true);

    private async Task WriteProgressAsync(ReadingAnchor anchor, string chapterTitle)
    {
        var book = _session.CurrentBook;
        if (book is null)
        {
            return;
        }

        try
        {
            // 服务端按书名加作者匹配书籍；同名同作者会写串，这里只记日志不打扰用户。
            await _client.SaveProgressAsync(new BookProgress(
                book.Name,
                book.Author,
                anchor.ChapterIndex,
                anchor.ChapterPos,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                chapterTitle));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    public void MarkOnboardingSeen()
    {
        if (_config.Behavior.HasSeenOnboarding)
        {
            return;
        }

        UpdateBehavior(_config.Behavior with { HasSeenOnboarding = true });
    }

    public void ReplayOnboarding() => _reading?.ShowOnboarding();

    // ---- 给管理窗用的取数口子 ----

    public Task<LegadoResult<IReadOnlyList<Book>>> FetchBookshelfAsync() => _client.GetBookshelfAsync();

    public Task<LegadoResult<byte[]>> FetchCoverAsync(string coverUrl) => _client.GetCoverAsync(coverUrl);

    public Task<LegadoResult<IReadOnlyList<Chapter>>> FetchChaptersAsync(string bookUrl) =>
        _client.GetChapterListAsync(bookUrl);

    public async Task<string> TestConnectionAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
        {
            return LegadoClient.MissingAddress;
        }

        var result = await _client.GetBookshelfAsync();
        return result.IsSuccess
            ? $"连上了，书架上有 {result.Value?.Count ?? 0} 本书"
            : $"连不上：{result.ErrorMessage}";
    }

    /// <summary>重来一次刚才失败的请求，而不是让用户自己去猜哪里可以点。</summary>
    public async Task RetryAsync()
    {
        var action = _lastFailedAction;
        _lastFailedAction = null;
        _reading?.ShowMessage(null);

        if (action is not null)
        {
            await action();
            return;
        }

        await ResumeLastBookAsync();
    }

    private async Task ProbeServerAsync()
    {
        var message = await TestConnectionAsync();
        if (message.StartsWith("连不上", StringComparison.Ordinal) ||
            message.Contains(LegadoClient.MissingAddress, StringComparison.Ordinal))
        {
            _manage?.MarkServerUnreachable(message);
        }
    }

    public void RequestExit()
    {
        PersistAnchor();
        FlushProgress();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        _progressTimer.Stop();
        _mouse?.Dispose();
        _hotkeys?.Dispose();
        _http.Dispose();
        _manage?.Close();
        _reading?.Close();
    }
}
