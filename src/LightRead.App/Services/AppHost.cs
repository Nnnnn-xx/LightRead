using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using LightRead.App.Interop;
using LightRead.App.Views;
using LightRead.Core.Behavior;
using LightRead.Core.Config;
using LightRead.Core.Library;
using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Sources;
using LightRead.Core.Text;

namespace LightRead.App.Services;

/// <summary>
/// 组装根：把配置、书源、阅读会话、全局输入和两个窗口接在一起。
/// 所有跨模块的取舍都在这里，窗口本身尽量只负责显示。
/// </summary>
internal sealed class AppHost : IDisposable
{
    private static readonly TimeSpan ProgressThrottle = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 退出（或换服务地址）前最多等进度回传多久。等的是界面线程，但写回那条链不回到界面线程，
    /// 所以不会自己卡自己；1 秒是上限，通了通常就是个位数毫秒。
    /// </summary>
    private static readonly TimeSpan ProgressFlushWait = TimeSpan.FromSeconds(1);

    private readonly ConfigStore _store;

    private AppConfig _config;
    private HttpClient _http;
    private LegadoClient _client;
    private IBookSource _webSource;
    private LocalBookSource _localSource;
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
        _webSource = new LegadoBookSource(_client);
        _localSource = new LocalBookSource(
            DefaultLibraryRoot(),
            _config.Behavior.TocRuleChoices,
            _config.Behavior.TocRuleEnableOverrides,
            _config.Behavior.FallbackChunkChars);
        _session = new ReaderSession(_webSource, CreateMeasurer());
        _session.MeasureHeadingLines = title => _reading?.MeasureHeadingLines(title) ?? 0;
        _session.ParagraphSpacingSource = () => Math.Max(0, Profile.ParagraphSpacing);

        // 回传的时机就三个：翻页（受 10 秒节流）、窗口隐藏（强制）、退出或换地址（强制，退出还等它落地）。
        // 以前这里还挂着一个 10 秒定时器兜底，但它跟节流窗口一样长、又是强制的，等于把翻页那一枪
        // 全吃掉了——真正在发的一直是那个心跳。去掉之后节拍由翻页决定：位置变了才发，最多晚 10 秒。
    }

    public AppConfig Config => _config;

    public AppearanceProfile Profile => _config.CurrentProfile;

    public BehaviorConfig Behavior => _config.Behavior;

    public ReaderSession Session => _session;

    public HotkeyManager? Hotkeys => _hotkeys;

    public string? LastError => _lastError;

    public string ConfigPath => _store.FilePath;

    /// <summary>
    /// 书库层面的一句话告知（目前只有「索引坏了、已经按文件重建」）。空串表示没什么要说的。
    /// </summary>
    public string LibraryNote => _localSource.LibraryNote;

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

        if (_config.Behavior.LastBookUrl is null)
        {
            // 还没读过书：开管理窗到书架页。没有服务端地址也走这里——
            // 本地书是另一条路，地址空着不该把人挡在设置页外面。
            // 书架的空状态会把「导入本地书」和「设置服务端地址」两条路一起摆出来。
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

        // 换地址就等于把这台服务扔掉：先把手上的位置发给它（这一枪走的是旧连接）。
        // 但这里不能等——旧地址多半正是刚发现不对的那个，在装着全局鼠标钩子的界面线程上等它，
        // 等的是全机器的鼠标。所以让它打完再释放旧连接：不等，也不提前把请求掐掉。
        var previous = _http;
        _ = FlushProgressAsync().ContinueWith(_ => previous.Dispose(), TaskScheduler.Default);
        _http = BuildHttpClient(normalized);
        _client = new LegadoClient(_http);
        _webSource = new LegadoBookSource(_client);

        // 会话不重建：重建会把正在读的书关掉，而本地书根本不走 HTTP，
        // 换个服务端地址不该影响它。只有正在读 web 书时才把会话接到新客户端上。
        if (!IsLocalBook(_session.CurrentBook))
        {
            _session.UseSource(_webSource);
        }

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

        // 状态说隐藏、窗口却还在屏幕上：那是两者脱节了（曾经有过——一次多余的 Resume 把
        // 状态改成隐藏却没同步窗口），这种窗口对鼠标毫无反应。在这里顺手收掉，让它自愈。
        if (_visibility.Visibility == ReadingVisibility.Hidden)
        {
            if (_reading?.IsVisible == true)
            {
                SyncVisibility();
            }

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
        // 应用已经在退出时不要再 Show()。这道守卫只盖得住「退出已经走到置位那一步之后」——
        // 关窗口那一段它拦不住：Application.Shutdown() 是先逐个关窗口、再置这个标志的。
        if (Application.Current?.Dispatcher.HasShutdownStarted == true)
        {
            return;
        }

        var shouldBeVisible = _visibility.Visibility != ReadingVisibility.Hidden;

        try
        {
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
        }
        catch (InvalidOperationException)
        {
            // 阅读窗已经关掉了，也就是正在退出——这时候没有可见性可同步。
            // 关键是不能放它逃出去：退出路径上的未处理异常会打断 DoShutdown，于是 OnExit
            // 不跑、_host.Dispose() 不跑，那把**全局低级鼠标钩子**就一直挂着，
            // 而本进程已经不再泵消息，全机器的鼠标都会卡在钩子的超时上。
            // 2026-09-17 的 crash.log 就是这个：ManageWindow.OnClosing → CloseManage
            // → 对着已经被 DoShutdown 关掉的阅读窗 Show()。
            return;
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

        var shelf = await FetchShelfAsync();
        if (!shelf.IsSuccess || shelf.Value is null)
        {
            _lastError = shelf.ErrorMessage;
            _reading?.ShowMessage(_lastError);
            return;
        }

        var entry = shelf.Value.FirstOrDefault(e => e.Book.BookUrl == target);
        if (entry is null)
        {
            _lastError = "上次读的那本书已经不在书架上了";
            OpenManage(ManagePage.Bookshelf);
            return;
        }

        await OpenBookAsync(entry);
    }

    public async Task OpenBookAsync(ShelfEntry entry)
    {
        // 本机存的位置本来就是「原始正文下标」；服务端存的那个在它自己的下标空间里（图片标签不占位置），
        // 所以只有它需要换算——而正文要等读进来才有，换算这一步只能交给会话在读到正文之后做。
        if (_config.Behavior.Positions.TryGetValue(entry.Book.BookUrl, out var saved))
        {
            await OpenBookAsync(entry, saved, anchorPosMapper: null);
            return;
        }

        Func<string, int, int>? fromServerSpace =
            entry.Kind == BookSourceKind.Web ? LegadoPosition.ToRaw : null;

        await OpenBookAsync(
            entry,
            new ReadingAnchor(entry.Book.DurChapterIndex, entry.Book.DurChapterPos),
            fromServerSpace);
    }

    /// <summary>打开这本书并落在指定的锚点上——换目录规则之后用它落到迁移后的位置。</summary>
    public async Task OpenBookAsync(ShelfEntry entry, ReadingAnchor anchor) =>
        await OpenBookAsync(entry, anchor, anchorPosMapper: null);

    /// <param name="anchorPosMapper">
    /// 锚点是从服务端那个下标空间拿来的时候，用它换成本项目正文里的原始下标（见 <see cref="LegadoPosition"/>）。
    /// </param>
    private async Task OpenBookAsync(
        ShelfEntry entry,
        ReadingAnchor anchor,
        Func<string, int, int>? anchorPosMapper)
    {
        var book = entry.Book;

        // 本地书与 web 书各由一个书源提供，打开前先切过去。
        _session.UseSource(entry.Kind == BookSourceKind.Local ? _localSource : _webSource);

        // 先按当前窗口尺寸排一次，再把阅读窗叫出来。
        var outcome = await _session.OpenAsync(
            book,
            anchor,
            CurrentPageBox(),
            CurrentSanitizerOptions(),
            anchorPosMapper);
        if (!outcome.IsSuccess)
        {
            _lastError = outcome.ErrorMessage;
            _lastFailedAction = () => OpenBookAsync(entry);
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

    /// <summary>
    /// 换这本书的目录规则。按全书绝对偏移把阅读位置迁到新章节表上——
    /// 迁不动就回到第 1 章并说明，不假装保住了位置。
    /// </summary>
    public async Task<bool> ChangeTocRuleAsync(ShelfEntry entry, long? ruleId)
    {
        var book = entry.Book;
        var before = _localSource.Chapters(book.BookUrl);
        _localSource.SetTocRule(book.BookUrl, ruleId);

        // 规则指定要落盘：不落盘的话用户手挑的规则一重启就没了。
        UpdateBehavior(_config.Behavior with
        {
            TocRuleChoices = new Dictionary<string, long>(_localSource.TocRuleChoices, StringComparer.Ordinal),
        });

        var after = _localSource.Chapters(book.BookUrl);
        return await ReopenAtMigratedAsync(
            book,
            before,
            after,
            "换了目录规则之后原来的位置找不回来了，已经从第 1 章开始");
    }

    /// <summary>
    /// 换兜底切分长度（本地 txt 专用）。改了要落盘，并让正在读的那本立刻按新长度重切一次——
    /// 不重切的话用户会以为设置没生效。
    /// </summary>
    public async Task SetFallbackChunkCharsAsync(int chars)
    {
        // 先把旧的章节表取出来：换长度会把所有解析结果作废，之后就取不到了。
        var reading = _session.CurrentBook is { } current && _localSource.SupportsTocRules(current.BookUrl)
            ? current
            : null;
        var before = reading is null ? null : _localSource.Chapters(reading.BookUrl);

        if (!_localSource.SetFallbackChunkChars(chars))
        {
            return;
        }

        // 落盘的是夹取之后的实际值：设置页可能给了个越界的数。
        UpdateBehavior(_config.Behavior with { FallbackChunkChars = _localSource.FallbackChunkChars });

        if (reading is null || before is null)
        {
            return;
        }

        var after = _localSource.Chapters(reading.BookUrl);
        await ReopenAtMigratedAsync(
            reading,
            before,
            after,
            "换了兜底切分长度之后原来的位置找不回来了，已经从第 1 章开始");
    }

    /// <summary>
    /// 按新的章节表把阅读位置迁过去，并重新打开这本书。迁不动就回到第 1 章并说明，
    /// 不假装保住了位置。返回 false 表示位置没能迁移。
    /// </summary>
    private async Task<bool> ReopenAtMigratedAsync(
        Book book,
        IReadOnlyList<LocalChapter> before,
        IReadOnlyList<LocalChapter> after,
        string migrationFailedMessage)
    {
        var anchor = _config.Behavior.Positions.TryGetValue(book.BookUrl, out var saved)
            ? saved
            : _session.Anchor;
        var migrated = ReadingPositionMigration.Migrate(before, after, anchor);

        await OpenBookAsync(new ShelfEntry(book, BookSourceKind.Local), migrated ?? ReadingAnchor.Start);

        if (migrated is null)
        {
            _lastError = migrationFailedMessage;
            _reading?.ShowMessage(_lastError);
            return false;
        }

        return true;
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

    /// <summary>翻页与隐藏都从这儿过一道；非强制时受节流限制，强制时立刻发。</summary>
    public void RequestProgressWrite(bool force)
    {
        if (_session.CurrentBook is null)
        {
            return;
        }

        if (!force && DateTime.UtcNow - _lastProgressWrite < ProgressThrottle)
        {
            return;
        }

        _ = FlushProgressAsync();
    }

    /// <summary>
    /// 临走再回传一次，并且等它落地（最多等 <see cref="ProgressFlushWait"/>）。等的是界面线程，
    /// 但这条链从头到尾都不回到界面线程（写回那一步是 ConfigureAwait(false)），两边不会互相卡住；
    /// 而且调用它的地方全局鼠标钩子已经先摘掉了，等这一会儿不会拖住别的程序。
    /// </summary>
    public void FlushProgressAndWait() => FlushProgressAsync().Wait(ProgressFlushWait);

    /// <summary>把当前位置立刻回传一次，并把这一枪交给调用方。</summary>
    private Task FlushProgressAsync()
    {
        if (_session.CurrentBook is null)
        {
            return Task.CompletedTask;
        }

        _lastProgressWrite = DateTime.UtcNow;
        return WriteProgressAsync(_session.Anchor, _session.ChapterTitle, _session.RawChapterText);
    }

    /// <summary>
    /// 把当前位置回传给服务端。章内偏移要先换到服务端自己的下标空间去——它那边的图片标签不占位置，
    /// 我们这边一个字都不少（见 <see cref="LegadoPosition"/>）。正文拿不到就按原样发：
    /// 宁可差一张图，也不要因为某一次取正文失败就整段不回传。
    /// </summary>
    private async Task WriteProgressAsync(ReadingAnchor anchor, string chapterTitle, string? rawChapterText)
    {
        var book = _session.CurrentBook;
        if (book is null)
        {
            return;
        }

        // 本地书源没有回传能力（ProgressSink 是 null），所以这里不是「判断一下再跳过」，
        // 而是根本没有东西可调——这条不变量是结构上的，不靠谁记得加 if。
        if (SourceFor(book.BookUrl).ProgressSink is not { } sink)
        {
            return;
        }

        try
        {
            // 服务端按书名加作者匹配书籍；同名同作者会写串，这里只记日志不打扰用户。
            await sink.SaveProgressAsync(new BookProgress(
                book.Name,
                book.Author,
                anchor.ChapterIndex,
                rawChapterText is null ? anchor.ChapterPos : LegadoPosition.ToServer(rawChapterText, anchor.ChapterPos),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                chapterTitle)).ConfigureAwait(false);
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

    /// <summary>
    /// 书架：web 书架与本地书合并。web 那边读不到不算失败——本地书还在，只是服务端
    /// 暂时没开；两边都空而 web 又报错时，才把错误交给界面。
    /// </summary>
    public async Task<LegadoResult<IReadOnlyList<ShelfEntry>>> FetchShelfAsync()
    {
        var entries = new List<ShelfEntry>();
        string? webError = null;

        var local = await _localSource.GetBookshelfAsync();
        if (local.IsSuccess && local.Value is not null)
        {
            foreach (var book in local.Value)
            {
                entries.Add(new ShelfEntry(await WithLocalProgressAsync(book), BookSourceKind.Local));
            }
        }

        if (!string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
        {
            var web = await _webSource.GetBookshelfAsync();
            if (web.IsSuccess && web.Value is not null)
            {
                entries.AddRange(web.Value.Select(b => new ShelfEntry(b, BookSourceKind.Web)));
            }
            else
            {
                webError = web.ErrorMessage;
            }
        }

        if (entries.Count == 0 && webError is not null)
        {
            return LegadoResult<IReadOnlyList<ShelfEntry>>.Fail(webError);
        }

        return LegadoResult<IReadOnlyList<ShelfEntry>>.Ok(entries);
    }

    /// <summary>
    /// 本地书的进度存在本机配置里，不在书籍模型上。书架那行要显示「读到第几章」，
    /// 所以打开书架时把它填回去。
    /// </summary>
    private async Task<Book> WithLocalProgressAsync(Book book)
    {
        if (!_config.Behavior.Positions.TryGetValue(book.BookUrl, out var anchor))
        {
            return book;
        }

        var title = string.Empty;
        var chapters = await _localSource.GetChapterListAsync(book.BookUrl);
        if (chapters.IsSuccess && chapters.Value is { } list &&
            anchor.ChapterIndex >= 0 && anchor.ChapterIndex < list.Count)
        {
            title = list[anchor.ChapterIndex].Title;
        }

        return book with
        {
            DurChapterIndex = anchor.ChapterIndex,
            DurChapterPos = anchor.ChapterPos,
            DurChapterTitle = title,
        };
    }

    public Task<LegadoResult<byte[]>> FetchCoverAsync(string coverUrl) =>
        SourceFor(coverUrl).GetCoverAsync(coverUrl);

    /// <summary>
    /// 按书籍地址挑书源。这条路现在只服务封面：本地书库认得的地址归本地，其余归 web，
    /// 免得把书库里那本拿去问服务端。（目录不走这里——那一趟是 ReaderSession 直接问书源。）
    /// </summary>
    private IBookSource SourceFor(string bookUrl) =>
        _localSource.Contains(bookUrl) ? _localSource : _webSource;

    /// <summary>导入本地书。逐条给结果，界面照着报成功与失败。</summary>
    public Task<ImportOutcome> ImportLocalBooksAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default) =>
        _localSource.ImportAsync(paths, cancellationToken);

    /// <summary>移除一本本地书。只删书库里那份拷贝——源文件从来没被程序写过。</summary>
    /// <summary>
    /// 移除一本本地书：删掉书库里那份拷贝与记录，并清掉它的阅读位置与规则指定。
    /// 原始文件从头到尾没被程序写过，所以它不受影响。
    /// </summary>
    public bool RemoveLocalBook(string key)
    {
        if (!_localSource.Remove(key))
        {
            return false;
        }

        // 位置与规则指定都按书籍地址记，书没了就该一起清掉——留着就是指向空书的孤儿记录。
        var positions = new Dictionary<string, ReadingAnchor>(_config.Behavior.Positions, StringComparer.Ordinal);
        positions.Remove(key);

        var choices = new Dictionary<string, long>(_config.Behavior.TocRuleChoices, StringComparer.Ordinal);
        choices.Remove(key);

        UpdateBehavior(_config.Behavior with
        {
            Positions = positions,
            TocRuleChoices = choices,
            LastBookUrl = _config.Behavior.LastBookUrl == key ? null : _config.Behavior.LastBookUrl,
        });

        if (_session.CurrentBook?.BookUrl == key)
        {
            // 正在读的就是这本：会话放掉、阅读窗收起、回到书架。
            _session.Close();
            _visibility.ForceHide();
            SyncVisibility();
            OpenManage(ManagePage.Bookshelf);
        }

        return true;
    }

    /// <summary>
    /// 当前这本书能不能换目录规则。只有书库里的 txt 可以——
    /// epub 的目录来自它自己的 nav，web 书根本没有「规则」这回事。
    /// </summary>
    public bool CanChangeTocRule =>
        _session.CurrentBook is { } book && _localSource.SupportsTocRules(book.BookUrl);

    /// <summary>当前生效的目录规则名；空串表示退回了固定长度切分。</summary>
    public string CurrentTocRuleName =>
        _session.CurrentBook is { } book ? _localSource.TocRuleName(book.BookUrl) : string.Empty;

    /// <summary>手挑的规则号；null 表示交回自动挑选。</summary>
    public long? CurrentTocRuleChoice =>
        _session.CurrentBook is { } book ? _localSource.TocRuleChoice(book.BookUrl) : null;

    /// <summary>换当前这本书的目录规则。返回 false 表示位置没能迁移（已经回到第 1 章）。</summary>
    public Task<bool> ChangeCurrentTocRuleAsync(long? ruleId) =>
        _session.CurrentBook is { } book
            ? ChangeTocRuleAsync(new ShelfEntry(book, BookSourceKind.Local), ruleId)
            : Task.FromResult(false);

    /// <summary>这条规则当前启用没有（出厂状态叠上用户改过的那些）。</summary>
    public bool IsTocRuleEnabled(long ruleId) => _localSource.IsTocRuleEnabled(ruleId);

    /// <summary>
    /// 启用/停用一条内置目录规则。停用的规则不再参与自动挑选（手动指定不受影响）。
    /// 正在读的本地 txt 会立刻按新的候选池重挑一次，不让改动等到下次打开才生效。
    /// </summary>
    public async Task SetTocRuleEnabledAsync(long ruleId, bool enable)
    {
        if (!_localSource.SetTocRuleEnable(ruleId, enable))
        {
            return;
        }

        UpdateBehavior(_config.Behavior with
        {
            TocRuleEnableOverrides = new Dictionary<long, bool>(_localSource.TocRuleEnableOverrides),
        });

        if (CanChangeTocRule && _session.CurrentBook is { } book)
        {
            await ChangeTocRuleAsync(new ShelfEntry(book, BookSourceKind.Local), CurrentTocRuleChoice);
        }
    }

    /// <summary>书库与 config.json 同处一个目录，整个程序才能拷着走。</summary>
    private static string DefaultLibraryRoot() =>
        Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? "LightRead.exe") ?? ".", "library");

    /// <summary>手里这本书是不是书库里的。是的话换服务端地址不该动它。</summary>
    private bool IsLocalBook(Book? book) => book is not null && _localSource.Contains(book.BookUrl);

    public async Task<string> TestConnectionAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
        {
            return LegadoClient.MissingAddress;
        }

        var result = await _webSource.GetBookshelfAsync();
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
        // 地址是可选配置：空着不叫「连不上」，也没什么可探的——本地书不需要它。
        if (string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
        {
            return;
        }

        var message = await TestConnectionAsync();
        if (message.StartsWith("连不上", StringComparison.Ordinal))
        {
            _manage?.MarkServerUnreachable(message);
        }
    }

    public void RequestExit()
    {
        // 先把全局鼠标钩子摘掉。它是整个伪装面里唯一会影响**别的程序**的东西：只要它还挂着
        // 而本进程又不再泵消息，全机器的鼠标就都会卡在它的超时上。退出这一路万一再出别的问题，
        // 至少不会把别人的鼠标拖住。（Dispose 里还会再摘一次，它是幂等的。）
        _mouse?.Dispose();

        PersistAnchor();
        FlushProgressAndWait();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        _mouse?.Dispose();
        _hotkeys?.Dispose();
        _http.Dispose();
        _manage?.Close();
        _reading?.Close();
    }
}
