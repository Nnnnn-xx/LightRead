using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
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

    /// <summary>
    /// 退出前最多等进度同步多久。等的是界面线程，但写回那条链不回到界面线程，
    /// 这十秒对用户来说只是「进程还在」——上限留宽一点，让慢一些的服务端也能把这一次做完。
    /// </summary>
    private static readonly TimeSpan ProgressFlushWait = TimeSpan.FromSeconds(10);

    private readonly ConfigStore _store;

    private readonly ProgressStore _progressStore;

    private AppConfig _config;

    /// <summary>
    /// 阅读记录。与配置分开存、也分开写：翻一页就要落一次的那份数据，
    /// 不该顺手把设置那个文件也整体重写一遍。
    /// </summary>
    private ReadingProgress _progress;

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

    /// <summary>Ctrl+滚轮攒出来的级数。钩子回调里只攒数，重排排到 UI 队列上做（见 <see cref="OnGlobalWheel"/>）。</summary>
    private int _wheelZoomSteps;

    /// <summary>同上，用来把触控板的零碎增量攒成一格（见 <see cref="FontZoom.NotchStep"/>）。</summary>
    private double _wheelFontAccum;

    private bool _wheelZoomQueued;

    /// <summary>钩子回调跑在 UI 线程上，但重排不能在那里做：用这个派发器排到消息循环之后。</summary>
    private readonly System.Windows.Threading.Dispatcher _dispatcher =
        System.Windows.Threading.Dispatcher.CurrentDispatcher;

    private ReadingWindow? _reading;
    private ManageWindow? _manage;

    private Rect32 _summonRect;
    private bool _cursorInside;
    private bool _swallowNextUp;

    /// <summary>唤起用的连击计数。判据在 Core 里，见 <see cref="ClickStreak"/>。</summary>
    private readonly ClickStreak _summonClicks = new();

    /// <summary>
    /// 配置与阅读记录的落盘都交给后台单写者：翻页/改设置只更新内存并排一次写，
    /// 合并连续改动，UI 线程不再等 Flush(true)。
    /// </summary>
    private readonly CoalescingWriter<AppConfig> _configWriter;
    private readonly CoalescingWriter<ReadingProgress> _progressWriter;

    /// <summary>上次用过的度量与它的输入。配色/页脚变化不重建度量，断行缓存才能继续命中。</summary>
    private ITextMeasurer? _cachedMeasurer;
    private (string FontFamily, double FontSize, double LineHeight, double LetterSpacing, double Dip) _measurerKey;

    /// <summary>Ctrl+滚轮改字号的去抖计时器：连续滚动只在停下后重排/落盘一次。</summary>
    private readonly DispatcherTimer _fontZoomTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private double _pendingFontSteps;

    /// <summary>两个文件各自记失败，互不覆盖：任一失败都要显示，不能先后顺序决定结果。</summary>
    private bool _configSaveFailed;
    private bool _progressSaveFailed;
    private string? _configSaveError;
    private string? _progressSaveError;

    /// <summary>阅读窗的屏幕矩形缓存：鼠标钩子每帧都要判断进没进窗口，不能每次都 GetWindowRect。</summary>
    private Rect32 _readingRect;
    private bool _readingRectValid;

    /// <summary>系统的双击判据，装钩子时取一次。用户在鼠标设置里改过它就随下次启动生效。</summary>
    private int _doubleClickMs = 500;
    private int _doubleClickRadiusX = 4;
    private int _doubleClickRadiusY = 4;
    /// <summary>上次与服务端通信的时刻，用于节流窗判定（见 <see cref="SyncSettings.ThrottleSeconds"/>）。</summary>
    private DateTime _lastProgressWrite = DateTime.MinValue;

    /// <summary>
    /// 服务端那一份是哪本书的哪个位置。两个来路：本机成功发送过去的，或刚从服务端采纳过来的
    /// （采纳那一路见 <see cref="PersistAnchor"/> 的 originTime 参数）。两条路都意味着服务端
    /// 已经持有这个位置，所以退出时的兜底回传据此免掉一次同值重写。
    /// </summary>
    private (string BookUrl, ReadingAnchor Anchor)? _serverPosition;

    /// <summary>
    /// 这一次退出从什么时候开始算（<see cref="ExitAfterSyncAsync"/> 落笔，Environment.TickCount64）。
    /// 「退出前等同步」与 OnExit 里那道保险共用这一份预算：两次等待各自跑满上限的话，窗口
    /// 早已消失，进程却还要多留一倍时间，而这段时间里再启动一次会被单实例判成「叫一声、自己退场」。
    /// 0 表示没走过那条路（提权重启、系统注销），那就用整份预算。
    /// </summary>
    private long _exitStartedTicks;

    /// <summary>是否有一次自动同步尚未返回。全部自动触发共用，避免请求叠加。</summary>
    private bool _syncInFlight;

    /// <summary>
    /// 最近一次派发出去的自动同步。退出时它可能还在飞（单飞会挡下退出那一档的新请求），
    /// 那一刻等的就是它——否则「先完成同步再关」在那条路上落空。
    /// </summary>
    private Task? _syncInFlightTask;

    private Func<Task>? _lastFailedAction;

    public AppHost()
    {
        // 两个文件都按 exe 所在目录定位：整个程序拷着走，配置、书库、阅读记录一起走。
        var exePath = Environment.ProcessPath ?? "LightRead.exe";
        _store = new ConfigStore(ConfigStore.DefaultPath(exePath));
        _config = _store.Load();

        _progressStore = new ProgressStore(ProgressStore.DefaultPath(exePath));
        _progress = _progressStore.Load();

        _configWriter = new CoalescingWriter<AppConfig>(WriteConfig, (saved, error) => ReportSaveResult(isConfig: true, saved, error));
        _progressWriter = new CoalescingWriter<ReadingProgress>(WriteProgress, (saved, error) => ReportSaveResult(isConfig: false, saved, error));
        _fontZoomTimer.Tick += (_, _) =>
        {
            _fontZoomTimer.Stop();
            ApplyPendingFontSize();
        };

        _http = BuildHttpClient(_config.Behavior.ServerAddress);
        _client = new LegadoClient(_http);
        _webSource = new LegadoBookSource(_client);
        _localSource = new LocalBookSource(
            DefaultLibraryRoot(),
            _config.Behavior.TocRuleChoices,
            _config.Behavior.TocRuleEnableOverrides,
            _config.Behavior.FallbackChunkChars);
        _session = new ReaderSession(_webSource, CreateMeasurer());
        _session.MeasureHeadingHeight = title => _reading?.MeasureHeadingHeight(title) ?? 0;
        _session.ParagraphSpacingSource = () => Math.Max(0, Profile.ParagraphSpacing);

        // 四个同步时机（唤起、隐藏、翻页、退出）的动作由 SyncSettings 配置，
        // 统一经 RequestSync 过滤（单飞与节流）。
    }

    public AppConfig Config => _config;

    public AppearanceProfile Profile => _config.CurrentProfile;

    public BehaviorConfig Behavior => _config.Behavior;

    public ReaderSession Session => _session;

    public HotkeyManager? Hotkeys => _hotkeys;

    /// <summary>
    /// 往阅读页上写一句话。传 null 表示「没什么要说的了」，把那一行收掉。
    ///
    /// 阅读页只有这一个说话的地方，所以它不是「错误通道」——连接中的提示也走这里。
    /// 以前它旁边还维护一份 _lastError 状态，但那份状态<b>从来没有人读</b>：全项目唯一的
    /// .LastError 读法是 ConfigStore 自己那一份（走 LastSaveError）。留着它只是给
    /// 「字段」和「界面」制造了不一致的机会——成功路径清了字段、忘了清提示，就出过
    /// 「正文已经画好了，上一句报错还盖在上面」那个 bug。现在只剩这一个出口。
    /// </summary>
    private void ShowReadingMessage(string? message) => _reading?.ShowMessage(message);

    /// <summary>
    /// 手动「拉取进度」「上传进度」的结果走这里：阅读页内一句话，1.5 秒后自己消失，
    /// 不占用页面顶部那条常驻带子（那条留给连接状态与打开失败）。
    /// </summary>
    private void ShowReadingToast(string? message) => _reading?.ShowToast(message);

    public string ConfigPath => _store.FilePath;

    /// <summary>阅读记录那个文件的路径。与配置分开，所以设置页把它一起摆出来，免得用户找错文件。</summary>
    public string ProgressPath => _progressStore.FilePath;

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
        // 连击的判据问系统要：用户在鼠标设置里把双击调快/调慢、把判定半径调宽，这里的「三击」
        // 就跟着变，跟他双击一个文件夹的手感是同一套。装钩子时取一次——钩子回调里每次按下都
        // 进一次 user32 太亏，改过设置的人重启程序就会生效。
        _doubleClickMs = (int)NativeMethods.GetDoubleClickTime();
        _doubleClickRadiusX = NativeMethods.GetSystemMetrics(NativeMethods.SmCxDoubleClk);
        _doubleClickRadiusY = NativeMethods.GetSystemMetrics(NativeMethods.SmCyDoubleClk);
        _mouse = new MouseHook
        {
            Moved = OnMouseMoved,
            LeftButtonDown = OnLeftButtonDown,
            LeftButtonUp = OnLeftButtonUp,
            RightButtonDown = OnRightButtonDown,
            Wheel = OnGlobalWheel,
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

        if (_progress.LastBookUrl is null)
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

        _ = ProbeAsync();
    }

    // ---- 外观与几何 ----

    public void ApplyAppearance()
    {
        // 顺序是这件事的关键，不能换回去。
        //
        // 第 0 步：先换度量。字号、行距、字距、字体全在度量里，而分页只用度量算行高与断行。
        // 漏掉这一步的表现就是渲染层按【新】字号画、分页却还用【旧】行高。
        // 只换背景/文字色时 CreateMeasurer 会复用同一个实例，断行缓存继续命中。
        _session.SetMeasurer(CreateMeasurer());

        // 套用外观改的正是 _pageHost / _footer 的边距与字体。先不画：
        // 分页还没按新页面盒算出来，画出来的是旧结果；下面统一排一次、画一次。
        _reading?.ApplyAppearance(render: false);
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
            // 左侧栏固定 216px，太窄设置页的整行控件会被裁掉。
            _manage.Width = Math.Max(960, geometry.Width);
            _manage.Height = Math.Max(520, geometry.Height);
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
        var fontSize = Math.Clamp(profile.FontSize, 6, 200);
        var lineHeight = Math.Max(1, profile.FontSize) * Math.Max(1, profile.LineSpacing);
        var dip = PixelsPerDip();
        var key = (profile.FontFamily, fontSize, lineHeight, profile.LetterSpacing, dip);
        if (_cachedMeasurer is not null && key.Equals(_measurerKey))
        {
            return _cachedMeasurer;
        }

        _cachedMeasurer = new WpfTextMeasurer(
            new Typeface(new FontFamily(profile.FontFamily), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            fontSize,
            lineHeight,
            profile.LetterSpacing,
            dip);
        _measurerKey = key;
        return _cachedMeasurer;
    }

    /// <summary>
    /// 度量用的 DPI 必须和真正画字的那个控件一致。<see cref="FormattedText"/> 按 DIP 换算字宽，
    /// 拿主屏的 DPI 去量副屏上的窗口，断行就按错的字宽算：字会提前折行（一行少装几个字），
    /// 或者一行最后一个字被切到盒子外面。窗口还没和显示器建立连接时才退回主屏。
    /// </summary>
    private double PixelsPerDip()
    {
        if (_reading is { } reading && PresentationSource.FromVisual(reading) is not null)
        {
            return VisualTreeHelper.GetDpi(reading).PixelsPerDip;
        }

        return VisualTreeHelper.GetDpi(new DrawingVisual()).PixelsPerDip;
    }

    // ---- 落盘 ----

    /// <summary>配置或阅读记录写不进去（例如程序放在只读目录）时要让人看见，而不是以为存上了。</summary>
    public bool LastSaveFailed { get; private set; }

    public string? LastSaveError { get; private set; }

    /// <summary>
    /// 配置与阅读记录都只在这里排队，真正的序列化 + Flush(true) 在后台单写者里做。
    /// 连续翻页/连续拖控件会被合并成最多两次写，界面线程不再等磁盘。
    /// </summary>
    private void Persist()
    {
        _configWriter.Schedule(_config);
    }

    private void PersistProgress()
    {
        _progressWriter.Schedule(_progress);
    }

    private (bool Saved, string? Error) WriteConfig(AppConfig config)
    {
        var saved = _store.Save(config);
        return (saved, _store.LastError);
    }

    private (bool Saved, string? Error) WriteProgress(ReadingProgress progress)
    {
        var saved = _progressStore.Save(progress);
        return (saved, _progressStore.LastError);
    }

    /// <summary>后台写者的结论回到界面线程再落到字段上，书架页与设置页读的仍是同一份状态。</summary>
    private void ReportSaveResult(bool isConfig, bool saved, string? error)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess() || dispatcher.HasShutdownStarted)
        {
            NoteSaveResult(isConfig, saved, error);
            return;
        }

        dispatcher.BeginInvoke(() => NoteSaveResult(isConfig, saved, error));
    }

    /// <summary>退出前把排队中的配置与阅读记录同步落完，最多各等两秒。</summary>
    public void FlushPendingWrites()
    {
        _progressWriter.Flush(TimeSpan.FromSeconds(2));
        _configWriter.Flush(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// 合并写：同一时刻只跑一个后台写者，写的时候新来的快照只替换待写值，
    /// 写完再接着写最新的一份。读写都串行在 _writeGate 上，临时文件不会互相覆盖。
    /// </summary>
    private sealed class CoalescingWriter<T> where T : class
    {
        private readonly object _gate = new();
        private readonly object _writeGate = new();
        private readonly Func<T, (bool Saved, string? Error)> _write;
        private readonly Action<bool, string?> _report;
        private T? _pending;
        private bool _hasPending;
        private Task? _worker;

        public CoalescingWriter(Func<T, (bool Saved, string? Error)> write, Action<bool, string?> report)
        {
            _write = write;
            _report = report;
        }

        public void Schedule(T value)
        {
            lock (_gate)
            {
                _pending = value;
                _hasPending = true;
                if (_worker is null || _worker.IsCompleted)
                {
                    _worker = Task.Run(Drain);
                }
            }
        }

        private void Drain()
        {
            while (true)
            {
                T value;
                lock (_gate)
                {
                    if (!_hasPending)
                    {
                        _worker = null;
                        return;
                    }

                    value = _pending!;
                    _pending = null;
                    _hasPending = false;
                }

                WriteAndReport(value);
            }
        }

        private void WriteAndReport(T value)
        {
            (bool Saved, string? Error) result;
            try
            {
                lock (_writeGate)
                {
                    result = _write(value);
                }
            }
            catch (Exception ex)
            {
                result = (false, ex.Message);
            }

            _report(result.Saved, result.Error);
        }

        /// <summary>同步落完最后一次；最多等 timeout，不无限阻塞退出。</summary>
        public void Flush(TimeSpan timeout)
        {
            var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            while (true)
            {
                Task? worker;
                lock (_gate)
                {
                    worker = _worker;
                }

                if (worker is not null && !worker.IsCompleted)
                {
                    var remaining = Math.Max(0, deadline - Environment.TickCount64);
                    try
                    {
                        worker.Wait((int)remaining);
                    }
                    catch (Exception)
                    {
                        // 写者的异常已经在 WriteAndReport 里兜住；这里只负责等它结束。
                    }
                }

                T value;
                bool hasPending;
                lock (_gate)
                {
                    hasPending = _hasPending;
                    value = _pending!;
                    if (hasPending)
                    {
                        _pending = null;
                        _hasPending = false;
                    }
                }

                if (hasPending)
                {
                    WriteAndReport(value);
                    continue;
                }

                lock (_gate)
                {
                    if (_worker is null || _worker.IsCompleted)
                    {
                        return;
                    }
                }

                if (Environment.TickCount64 >= deadline)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// 设置与阅读记录是两个文件，但失败只有一处要说（书架底部那一行）。
    /// 两边各自记失败再汇总：一个成功不能把另一个的失败抹掉。
    /// </summary>
    private void NoteSaveResult(bool isConfig, bool saved, string? error)
    {
        if (isConfig)
        {
            _configSaveFailed = !saved;
            _configSaveError = saved ? null : error;
        }
        else
        {
            _progressSaveFailed = !saved;
            _progressSaveError = saved ? null : error;
        }

        var failed = _configSaveFailed || _progressSaveFailed;
        var message = _configSaveFailed ? _configSaveError : _progressSaveFailed ? _progressSaveError : null;
        if (LastSaveFailed == failed && LastSaveError == message)
        {
            return;
        }

        LastSaveFailed = failed;
        LastSaveError = message;
        // 失败是后台写者发现的，书架页可能已经画好了；状态变了要主动刷那一行。
        _manage?.RefreshSaveStatus();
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
        ShowReadingMessage(null);
        ApplyAppearance();
    }

    /// <summary>
    /// 全局滚轮里唯一会被接过手的那一种：Ctrl+滚轮改字号。
    ///
    /// 为什么不挂在窗口的 MouseWheel 上：系统把 WM_MOUSEWHEEL 送给**有焦点的窗口**，
    /// 不是鼠标底下那个。常显阅读页调外观时焦点在设置页、鼠标在阅读页上，
    /// 那一格会滚设置页——恰好是该改字号的时候不生效。
    ///
    /// 钩子回调必须快（低级钩子超时会被系统摘掉），所以这里只攒级数、把重排排到 UI 队列；
    /// 返回 true 吞掉这一格，免得它接着去滚下面那个窗口。
    /// </summary>
    private bool OnGlobalWheel(int x, int y, int delta)
    {
        if (!_config.Behavior.CtrlWheelAdjustsFontSize ||
            (NativeMethods.GetAsyncKeyState(NativeMethods.VkControl) & 0x8000) == 0 ||
            _reading?.IsOverlayOpen == true ||
            !IsCursorOverReadingWindow(x, y))
        {
            return false;
        }

        _wheelZoomSteps += FontZoom.NotchStep(ref _wheelFontAccum, delta);
        if (_wheelZoomSteps != 0 && !_wheelZoomQueued)
        {
            _wheelZoomQueued = true;
            _ = _dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() =>
                {
                    _wheelZoomQueued = false;
                    var steps = _wheelZoomSteps;
                    _wheelZoomSteps = 0;
                    if (steps != 0)
                    {
                        AdjustFontSize(steps);
                    }
                }));
        }

        return true;
    }

    /// <summary>
    /// 光标是不是真的落在阅读页上。用窗口命中（WindowFromPoint）而不是配置里的矩形：
    /// 窗口被拖到别处、或者上面压着别的窗口时，矩形会骗人。
    /// </summary>
    private bool IsCursorOverReadingWindow(int x, int y)
    {
        if (_reading?.Handle is not { } handle || handle == IntPtr.Zero || !_reading.IsVisible)
        {
            return false;
        }

        var hit = NativeMethods.WindowFromPoint(new Point32 { X = x, Y = y });
        return hit != IntPtr.Zero && NativeMethods.GetAncestor(hit, NativeMethods.GaRoot) == handle;
    }

    /// <summary>
    /// Ctrl+滚轮调字号：一格 1 磅，夹在 <see cref="FontZoom.Min"/>–<see cref="FontZoom.Max"/>。
    ///
    /// 落的是当前配色方案（所以设置页里那个「字号」跟着变），走的也是设置页同一条路：
    /// 换 profile → 重排 → 重画。滚到 6 或 200 就什么都不做——到头了既不用重排，
    /// 也不必为同一个值再写一次盘。
    /// </summary>
    public void AdjustFontSize(int steps)
    {
        // 连续滚轮只累计，停下 80ms 后统一重排/落盘一次——每格都整章重排会明显卡顿。
        // 每来一格先把已有累计夹进 [Min, Max] 再加，越界的格不留在账上，
        // 否则到顶后再往回滚，前几格会被当初的越界量吃掉。
        var profile = _config.CurrentProfile;
        _pendingFontSteps = FontZoom.Clamp(FontZoom.Clamp(profile.FontSize + _pendingFontSteps) + steps) - profile.FontSize;
        if (Math.Abs(_pendingFontSteps) < 0.0001)
        {
            _pendingFontSteps = 0;
        }

        _fontZoomTimer.Stop();
        _fontZoomTimer.Start();
    }

    private void ApplyPendingFontSize()
    {
        var steps = _pendingFontSteps;
        _pendingFontSteps = 0;
        if (Math.Abs(steps) < 0.0001)
        {
            return;
        }

        var profile = _config.CurrentProfile;
        var size = FontZoom.Clamp(profile.FontSize + steps);
        if (Math.Abs(size - profile.FontSize) < 0.0001)
        {
            return;
        }

        _config = _config.WithCurrentProfile(profile with { FontSize = size });
        Persist();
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
        _hotkeys?.SetReadingVisible(_visibility.Visibility != ReadingVisibility.Hidden);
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

    /// <summary>服务端当前的可用状态。徽章与面板都读这一份，不各自去问一遍。</summary>
    public ServerStatus Server { get; private set; } = ServerStatus.NotConfigured;

    /// <summary>状态变了。书架页订阅它刷徽章，于是不必轮询。</summary>
    public event Action? ServerStatusChanged;

    private void SetServerStatus(ServerStatus status)
    {
        // record 是值相等：Testing → Testing 这种重复推送在这里就被吃掉了。
        if (Server == status)
        {
            return;
        }

        Server = status;
        ServerStatusChanged?.Invoke();
    }

    /// <summary>
    /// 实际用到服务端时发现够不着，就把徽章改成「连接失败」。
    ///
    /// 有这个，徽章才不必靠轮询保持真实：用户真正撞上问题的那一刻它就变色了，
    /// 而不是等他下次想起来点「重连」。反过来说，它也只在<b>够不着</b>时变色——
    /// 服务端答了话只是答得不对，不该画成红的（见 LegadoClient.IsConnectivityFailure）。
    /// </summary>
    private void NoteServerFailure(string? message)
    {
        if (LegadoClient.IsConnectivityFailure(message))
        {
            PostServerStatus(new ServerStatus(ServerState.Unreachable, message!));
        }
    }

    /// <summary>
    /// 反过来那一半：一次回传成功了，说明服务端刚才答了话，徽章就该是绿的。
    ///
    /// 少了它，「服务端又好了」这件事只有用户点一次「重连」才看得出来——而他明明正在读，
    /// 进度一直在往回传。
    ///
    /// 绿着的时候不改写：探活那句 Detail 里带着书架本书数，比「回传成功」有信息量；
    /// 而徽章本来就是「上一次结论」的快照，绿着的时候先到的那句话继续算数。
    /// </summary>
    private void NoteServerSuccess()
    {
        if (Server.State == ServerState.Connected)
        {
            return;
        }

        PostServerStatus(new ServerStatus(ServerState.Connected, "连接正常，最近一次进度回传成功。"));
    }

    /// <summary>
    /// 把结论推给徽章，并且保证它落在界面线程上。
    ///
    /// 回传那条链到写回之后已经不在界面线程上了（那一步是 ConfigureAwait(false)），
    /// 而徽章是界面元素。这里用 InvokeAsync 而不是 Invoke：退出时界面线程正卡在
    /// FlushProgressAndWait 里等这次回传落地，同步等回去就是互相卡住——而这两条结论
    /// 本来也不是非等到不可的东西。
    /// </summary>
    private void PostServerStatus(ServerStatus status)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            SetServerStatus(status);
            return;
        }

        dispatcher.InvokeAsync(() => SetServerStatus(status));
    }

    public bool ApplyServerAddress(string address, out string error)
    {
        if (!ServerAddress.TryNormalize(address, out var normalized, out error))
        {
            return false;
        }

        // 值没变就到此为止。后面那一串都是有副作用的：重建客户端会扔掉旧连接、
        // 刷新书架会重新拉一遍、而「重接上次那本书」还会按配置里的锚点重开一次——
        // 等于把正在读的位置往回拽。用户只是确认了一下地址，不该有这些动静。
        if (normalized == _config.Behavior.ServerAddress)
        {
            return true;
        }

        _config = _config.WithBehavior(_config.Behavior with { ServerAddress = normalized });
        Persist();

        // 这一刻的位置要先攥在手里：换完之后本机对的是新服务端，而旧地址该收到的是
        // 「离开时读到的位置」。先落一次盘，让位置与它的时间戳成对，再抄一份出来。
        PersistAnchor();
        var farewell = CaptureFarewell();

        var previous = _http;
        _http = BuildHttpClient(normalized);
        _client = new LegadoClient(_http);
        _webSource = new LegadoBookSource(_client);

        // 会话不重建：重建会把正在读的书关掉，而本地书根本不走 HTTP，
        // 换个服务端地址不该影响它。只有正在读 web 书时才把会话接到新客户端上。
        if (!IsLocalBook(_session.CurrentBook))
        {
            _session.UseSource(_webSource);
        }

        // 两个方向同时走，互不相干：旧地址收下刚才那一份位置，新地址把它的位置交给本机。
        // 各自用一个客户端——旧的那个等这一笔用完再释放（见 WriteToPreviousServerAsync）。
        _ = WriteToPreviousServerAsync(
            farewell,
            new LegadoBookSource(new LegadoClient(previous, FarewellOptions)),
            previous);

        // 探活与进度无关——状态说的是「服务端好不好」。
        _ = ProbeAsync();

        // 换了地址就等于换了一个书库：书架要重读。
        _ = _manage?.RefreshBookshelfAsync();

        // 会话里那本是旧服务端的书，页面上不该再留着它：一律退回书架，等用户在书架上挑一本——
        // 与「从没读过书」的启动路径一致。本地书不在此列：它不经过 HTTP，换个地址与它无关。
        if (_session.CurrentBook is { } open && !IsLocalBook(open))
        {
            _visibility.ForceHide();
            SyncVisibility();
            OpenManage(ManagePage.Bookshelf);

            // 书等「拉新地址的位置」回来之后再放掉：那一笔读的正是这本书在新服务端的记录。
            _ = PullFromNewServerThenCloseAsync(open);
        }

        return true;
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

    /// <summary>换地址时先攥在手里的那一份位置。换完之后本机就走新服务端了，旧地址只能靠它。</summary>
    private readonly record struct PendingFarewell(
        Book Book,
        ReadingAnchor Anchor,
        string ChapterTitle,
        string RawChapterText,
        long Stamp);

    /// <summary>
    /// 给旧地址那一笔用的预算。旧地址正在被离开：答不上来就算了——不重试，超时也压短，
    /// 因为旧客户端的释放挂在这一笔的末尾（等得越久，它活得越久）。
    /// </summary>
    private static readonly LegadoClientOptions FarewellOptions = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        RetryDelays = [],
    };

    /// <summary>
    /// 抄一份「离开时读到哪儿」。抄不出来就是 null：没开书、还没读到正文、本地书（进度只在本机）、
    /// 或者本章正文还没读进来——那等于拿不到原始下标，换算不到服务端的下标空间去。
    /// </summary>
    private PendingFarewell? CaptureFarewell()
    {
        if (_session.CurrentBook is not { } book || !_session.HasPosition)
        {
            return null;
        }

        if (SourceFor(book.BookUrl).ProgressSink is null || _session.RawChapterText is not { } raw)
        {
            return null;
        }

        var stamp = _progress.PositionTimes.TryGetValue(book.BookUrl, out var recorded)
            ? recorded
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return new PendingFarewell(book, _session.Anchor, _session.ChapterTitle, raw, stamp);
    }

    /// <summary>
    /// 换完地址之后的收尾：先把这本书在新服务端的位置收进本机记录，再把它关掉。
    /// 阅读窗在这之前已经收起、管理窗已经翻到书架页，所以用户看到的是书架，不是旧服务端的书。
    ///
    /// 拉取是强制单向（不比时间），与手动「拉取进度」同一条路；新服务端书架上没有这本书时，
    /// 它自己会安静地什么都不做。用户在等待期间开了别的书，就只拉不限——放掉这一步跳过，
    /// 别把他正在读的那本关掉。
    /// </summary>
    private async Task PullFromNewServerThenCloseAsync(Book open)
    {
        try
        {
            await PullCoreAsync(announce: false, expectedBookUrl: open.BookUrl);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            if (_session.CurrentBook?.BookUrl == open.BookUrl)
            {
                // 会话放掉、页面清空：唤起区再把阅读窗叫回来时，它手里不该还拿着旧服务端的书。
                _session.Close();
                _reading?.RenderPage();
            }
        }
    }

    /// <summary>
    /// 离开旧地址前把位置补给它。方向是固定的，不是可选项（与退出那一档无关）：
    /// 先取旧服务端这本书的记录比一次时间，本机不旧才写过去。服务端那份更新时不动它——
    /// 本机的位置马上就要由新地址那一笔决定，采纳它没有意义，覆盖它却会丢东西。
    ///
    /// 用旧客户端，整条都在后台跑：它与「从新地址拉取」并发，界面不等人。
    /// 结论不写徽章——徽章说的是当前（新）地址，旧地址答不答话与它无关。
    /// </summary>
    private async Task WriteToPreviousServerAsync(PendingFarewell? farewell, LegadoBookSource previousSource, HttpClient previous)
    {
        try
        {
            if (farewell is not { } pending)
            {
                return;
            }

            var shelf = await previousSource.GetBookshelfAsync().ConfigureAwait(false);
            if (!shelf.IsSuccess || shelf.Value is null)
            {
                return;
            }

            // 旧服务端书架上没有这本书（不是从它那儿读的）：不替它新建一条记录。
            if (shelf.Value.FirstOrDefault(book => book.BookUrl == pending.Book.BookUrl) is not { } remote)
            {
                return;
            }

            if (remote.DurChapterTime >= pending.Stamp)
            {
                return;
            }

            // 结果不看：这一笔是尽力而为，旧地址答不答话都不影响本机。
            await previousSource
                .SaveProgressAsync(BuildProgress(
                    pending.Book,
                    pending.Anchor,
                    pending.ChapterTitle,
                    pending.RawChapterText,
                    pending.Stamp))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            // 旧连接留到这一笔用完为止：这个客户端只服务这一条链，释放时机因此是确定的。
            previous.Dispose();
        }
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
            case HotkeyAction.Menu:
                _reading?.ToggleHubMenu();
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

        // 钩子已经把坐标送进来了，直接用，别再调一次 GetCursorPos/GetWindowRect。
        var inside = IsCursorInsideReadingWindow(x, y);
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

    /// <summary>取色期间右键 = 放弃这次取色。吞掉这次点击，下层不会弹出右键菜单。</summary>
    private bool OnRightButtonDown(int x, int y) => TryCancelColorPick();

    /// <summary>
    /// 唤起用的第三次点击：吞掉这次按下（以及配对的抬起），所以下层不会收到这一击。
    /// 前两击照常交给下层，它要拿这两下凑成一次双击是它自己的事。
    ///
    /// 吞掉是替下层那个程序做的决定——这一击它永远收不到——所以只有真叫得出窗口时才吞，
    /// 判据与唤起是同一个：见下面总开关那一段。
    /// </summary>
    private bool OnLeftButtonDown(int x, int y)
    {
        if (TryCompleteColorPick())
        {
            // 取色的那一次点击不传给下层。
            return true;
        }

        // 总开关关着：唤起区这一档整个不存在，连三击的账都不记。
        //
        // 必须单独拦在这里，是因为 Summon 在总开关关着时是个空动作
        // （AutoHideStateMachine.Summoned 直接返回），而这个处理器只要走到末尾就一定返回 true：
        // 「窗口没出来」与「下层的第三次点击被吃掉了」于是同时成立——下层那一击就白丢了。
        //
        // 记账一起清掉也是必须的：关着开关时攒下的几击若留在账上，重新打开开关之后
        // 单独一次点击就会被当成三击，窗口自己跳出来。
        if (!_visibility.MasterSwitchOn)
        {
            _summonClicks.Reset();
            return false;
        }

        // 只有「窗口藏起来了」且「这一下落在唤起区里」才进这一串。
        // 区外那一下必须把账清掉，不只是不数：留着的话，数到 2 之后移进区里按第三下，
        // 中间隔了多少别处的点击都不影响——串早就断了。
        if (_visibility.Visibility != ReadingVisibility.Hidden || !IsInsideSummonRect(x, y))
        {
            _summonClicks.Reset();
            return false;
        }

        var clicks = _summonClicks.Record(
            Environment.TickCount64, x, y, _doubleClickMs, _doubleClickRadiusX, _doubleClickRadiusY);

        // 两下以内的连点不动：唤出留给第三下。
        if (clicks < 3)
        {
            return false;
        }

        _summonClicks.Reset();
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
    /// 三击召唤时为真：语义是"我要看阅读页"。管理窗开着时默认是把阅读窗让开的，
    /// 但三击属于明确要求，所以除了把管理窗提到前面，也把阅读窗显示出来。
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
                // 这里是三击叫出来的，鼠标移开就该照常隐藏。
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

        if (_visibility.MasterSwitchOn && _visibility.Visibility == ReadingVisibility.Hidden && _progress.LastBookUrl is null)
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
                    NotifyReadingBoundsChanged();

                    // 唤起即视为重新开始阅读：按配置同步一次（见 SyncSettings.OnSummon），
                    // 该次请求的结论同时用于刷新徽章与页脚的服务端状态。
                    RequestSync(SyncTrigger.Summoned);
                }
            }
            else if (_reading.IsVisible)
            {
                CaptureSummonRect();
                PersistAnchor();
                _reading.Hide();
                RequestSync(SyncTrigger.Hidden);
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

        _hotkeys.SetReadingVisible(shouldBeVisible);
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

        return NativeMethods.TryGetCursorPosition(out var x, out var y) && IsCursorInsideReadingWindow(x, y);
    }

    /// <summary>
    /// 鼠标钩子每帧都要问的判定：直接用钩子送来的坐标 + 缓存的窗口矩形，不碰 user32。
    /// </summary>
    public bool IsCursorInsideReadingWindow(int x, int y)
    {
        if (_reading is null || !_reading.IsVisible)
        {
            return false;
        }

        if (!_readingRectValid)
        {
            RefreshReadingRect();
        }

        var rect = _readingRect;
        return rect.Width > 0 && x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom;
    }

    /// <summary>阅读窗移动/缩放/显隐后刷新缓存的屏幕矩形（由阅读窗的 WM_MOVE/WM_SIZE 调进来）。</summary>
    public void NotifyReadingBoundsChanged()
    {
        _readingRectValid = false;
        RefreshReadingRect();
    }

    private void RefreshReadingRect()
    {
        var handle = _reading?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || !NativeMethods.GetWindowRect(handle, out var rect))
        {
            return;
        }

        _readingRect = rect;
        _readingRectValid = true;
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

        // 书架刷新由 ShowPage 负责；这里再刷一次会把刚发出的 web 请求取消重发。
        // 管理窗自己不再置顶；阅读窗临时退出置顶层，管理窗激活后就在它上面。
        _reading?.SetTopmost(false);

        _visibility.Suspend(HideSuspendReason.ManageWindowOpen);

        // 默认把阅读窗让开：两个窗口叠着容易看错、也挡着设置。
        // 但"常显阅读页"打开时保留它——调外观需要一边改一边看效果。
        // 收起来就不再自动还原：阅读窗只认两种出现时机——刚启动时显示、
        // 以及三击唤醒。它是伪装面，自己冒出来反而会打扰你正在做的事。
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

    /// <summary>
    /// 设置里要求以管理员身份运行，但启动时那次 UAC 被取消了：这一次按普通权限跑。
    /// 设置页据此说一句实话——不然「勾了却没提权」在界面上完全看不出来。
    /// </summary>
    public bool ElevationDeclined { get; set; }

    /// <summary>
    /// 以管理员身份重启本程序（会弹一次 UAC）。返回 false 表示用户在 UAC 里点了「否」。
    /// 成功的话本进程会退出，由提权那个自己接着跑。
    /// </summary>
    public bool RestartElevated() => App.TryRestartElevated();

    // ---- 阅读 ----

    public async Task ResumeLastBookAsync()
    {
        var target = _progress.LastBookUrl;
        if (target is null)
        {
            return;
        }

        // 本地书不看书架、更不看网络：它要的东西全是本地的（书目在内存里的 library.json，
        // 进度在自己的配置里）。以前这里无条件先 await 整张书架（含 web 那一路），
        // 于是「打开上次那本本地书」被一个远程资源门禁住了——本地 2 ms 就绪，却要等
        // web 往返、甚至等它超时，才肯交出来。
        var targetIsLocal = _localSource.Contains(target);

        if (targetIsLocal)
        {
            var local = await _localSource.GetBookshelfAsync();
            if (local.Value?.FirstOrDefault(b => b.BookUrl == target) is { } localBook)
            {
                await OpenBookAsync(new ShelfEntry(await WithLocalProgressAsync(localBook), BookSourceKind.Local));
                return;
            }

            // 是本地 key 却不在书库里，只有一个解释：这本书被删了。
            // 这跟服务端毫无关系，别再往下走一趟网络去「确认」。
            ShowReadingMessage("上次阅读的书籍已不在书架中");
            return;
        }

        // 剩下的是 web 书。它没法不依赖服务端，但也没必要陪着常规预算干等：
        // 先用探活那套短预算（4 秒、不重试）确认服务端在不在。
        // 不在就立刻给一条出路，而不是让用户对着白窗口等「60 秒超时 × 4 次尝试」。
        // 探活最长 4 秒，而这期间阅读窗已经显示出来了。先让它自己说明在等什么，
        // 而不是留一页空白让人以为卡住了——探完这句会被结论覆盖掉，成功时被清掉。
        ShowReadingMessage("正在检测服务端连接……");

        var server = await ProbeAsync();
        if (server.State != ServerState.Connected)
        {
            ShowReadingMessage(server.State == ServerState.NotConfigured
                ? "上次阅读的是服务端书籍，但尚未配置服务端地址。请在书架页选择其他书籍，或配置服务端地址。"
                : $"{server.Detail} 上次阅读的是服务端书籍，暂时无法打开。请在书架页选择其他书籍，或检查服务端配置。");
            // 这里不打开管理窗：OpenManage 会把阅读窗 ForceHide 掉（"两个窗口不叠着"是本来的设计），
            // 那等于把刚写上去的提示立刻藏起来，用户根本读不到。
            // 要去书架有面板里的「书架」按钮，让人自己决定。
            return;
        }

        var shelf = await FetchShelfAsync();
        var entry = shelf.Entries.FirstOrDefault(e => e.Book.BookUrl == target);

        if (entry is null)
        {
            // 名单不完整时别说「书没了」：web 那一路可能压根没读到，书还在服务端上。
            if (shelf.WebError is not null)
            {
                ShowReadingMessage(shelf.WebError);
                return;
            }

            ShowReadingMessage("上次阅读的书籍已不在书架中");
            return;
        }

        await OpenBookAsync(entry);
    }

    public async Task OpenBookAsync(ShelfEntry entry)
    {
        // 落在哪、要不要换算，见 ReadingPositionRestore——web 书听「写得晚」的那一份（本机或服务端），
        // 本地书只在本机。这条规则写反过两次，两次都丢了进度，所以它留在 Core 里能自动验。
        var (anchor, posMapper, originTime) = ReadingPositionRestore.For(
            entry,
            _progress.Positions,
            _progress.PositionTimes);

        await OpenBookAsync(entry, anchor, posMapper, originTime);
    }

    /// <summary>打开这本书并落在指定的锚点上——换目录规则之后用它落到迁移后的位置。</summary>
    public async Task OpenBookAsync(ShelfEntry entry, ReadingAnchor anchor) =>
        await OpenBookAsync(entry, anchor, anchorPosMapper: null);

    /// <param name="anchorPosMapper">
    /// 锚点是从服务端那个下标空间拿来的时候，用它换成本项目正文里的原始下标（见 <see cref="LegadoPosition"/>）。
    /// </param>
    /// <param name="originTime">
    /// 锚点是从服务端采纳来的话，服务端记的达到时间；本机自己走到的位置传 0
    /// （见 <see cref="ReadingPositionStamp"/>）。
    /// </param>
    private async Task OpenBookAsync(
        ShelfEntry entry,
        ReadingAnchor anchor,
        Func<string, int, int>? anchorPosMapper,
        long originTime = ReadingPositionStamp.NoOrigin)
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
            _lastFailedAction = () => OpenBookAsync(entry);
            ShowReadingMessage(outcome.ErrorMessage);

            // web 书取不到多半就是够不着服务端；本地书失败与网络无关，不该动徽章。
            if (entry.Kind == BookSourceKind.Web)
            {
                NoteServerFailure(outcome.ErrorMessage);
            }

            return;
        }

        ShowReadingMessage(null);
        PersistAnchor(originTime);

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
        var anchor = _progress.Positions.TryGetValue(book.BookUrl, out var saved)
            ? saved
            : _session.Anchor;
        var migrated = ReadingPositionMigration.Migrate(before, after, anchor);

        await OpenBookAsync(new ShelfEntry(book, BookSourceKind.Local), migrated ?? ReadingAnchor.Start);

        if (migrated is null)
        {
            ShowReadingMessage(migrationFailedMessage);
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
        // 阅读窗先于书出现（Start 里 SyncVisibility 在前，开书是 fire-and-forget），
        // 那几毫秒里用户已经点得了、滚得动。这时候的翻页请求不是失败，是「还没到时候」：
        // 走错误通道会在正文已经画出来之后还盖着一句「还没有打开书」，还挂个重试入口。
        if (!_session.CanNavigate)
        {
            return;
        }

        var outcome = await navigation();
        if (!outcome.IsSuccess)
        {
            _lastFailedAction = () => NavigateAsync(navigation);
            ShowReadingMessage(outcome.ErrorMessage);

            // 手上这本不是本地书，说明这次请求是打向服务端的。
            if (!IsLocalBook(_session.CurrentBook))
            {
                NoteServerFailure(outcome.ErrorMessage);
            }

            return;
        }

        ShowReadingMessage(null);
        _reading?.RenderPage();
        PersistAnchor();
        RequestSync(SyncTrigger.PageTurn);
    }

    // ---- 进度 ----

    /// <param name="originTime">
    /// 锚点是从服务端采纳来的话，服务端记的达到时间；本机自己走到的位置传 0
    /// （见 <see cref="ReadingPositionStamp"/>）。非 0 同时意味着这份锚点服务端已经有了，
    /// 记进 <see cref="_serverPosition"/>，退出时的兜底回传因此不必原样写回去。
    /// </param>
    public void PersistAnchor(long originTime = ReadingPositionStamp.NoOrigin)
    {
        var book = _session.CurrentBook;
        if (book is null)
        {
            return;
        }

        // 一个字都还没读进来时锚点是 (0,0) 这个默认值，不是用户的位置——拿它落盘会把本机存的
        // 那条（还读得到的）位置盖掉。但「上次读的是哪本」不受这条限制：正文还没回来也要记住，
        // 下次启动才接得回去。
        if (!_session.HasPosition)
        {
            PersistLastBook(book.BookUrl);
            return;
        }

        var positions = new Dictionary<string, ReadingAnchor>(_progress.Positions, StringComparer.Ordinal)
        {
            [book.BookUrl] = _session.Anchor,
        };
        // 时间与位置一起写：它表示「这个位置是什么时候读到的」，打开与比较时间时都靠它判先后。
        // 位置没变就不刷新、采纳来的位置带它自己的时间，规则见 ReadingPositionStamp。
        var previousAnchor = _progress.Positions.TryGetValue(book.BookUrl, out var stored)
            ? stored
            : (ReadingAnchor?)null;
        var previousTime = _progress.PositionTimes.TryGetValue(book.BookUrl, out var recorded)
            ? recorded
            : (long?)null;
        var times = new Dictionary<string, long>(_progress.PositionTimes, StringComparer.Ordinal)
        {
            [book.BookUrl] = ReadingPositionStamp.Resolve(
                _session.Anchor,
                previousAnchor,
                previousTime,
                originTime,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
        };

        // 只落阅读记录这一份文件。以前这里顺手把整份配置也重写了一遍——用户的设置就在那个文件里，
        // 于是「一边读书一边改设置」的改动，翻下一页就被这一行盖掉。
        _progress = _progress with { Positions = positions, PositionTimes = times, LastBookUrl = book.BookUrl };
        PersistProgress();

        // 带来源时间的锚点就是服务端记的那一份位置，它已经持有，不必再发一次。时间上可能仍有出入
        // （位置没变时沿用本机原来的时间），但写回去只会把服务端更晚的时间改成更旧的，跳过没有损失。
        // originTime 为 0 时判不出是谁的（本机胜出、或服务端没记时间），按本机那份对待，宁可多发一次。
        if (originTime > ReadingPositionStamp.NoOrigin)
        {
            _serverPosition = (book.BookUrl, _session.Anchor);
        }
    }

    /// <summary>只更新「上次读的是哪本」。值未变化时不写入。</summary>
    private void PersistLastBook(string bookUrl)
    {
        if (_progress.LastBookUrl == bookUrl)
        {
            return;
        }

        _progress = _progress with { LastBookUrl = bookUrl };
        PersistProgress();
    }

    /// <summary>
    /// 到达一个同步时机：按配置决定是否同步、向哪个方向同步。
    ///
    /// 不阻塞调用方（鼠标事件、窗口显隐与定时器均在界面线程上），网络往返交由
    /// <see cref="RunSyncAsync"/> 执行。此处依次过滤：动作为 None；无可同步的位置；
    /// 单飞（上次未返回则不叠加）；节流（距上次同步过近则跳过）。
    ///
    /// 两处例外：本地书没有服务端进度，四个动作均不适用，但唤出时探活一次，
    /// 使页脚的服务端状态保持真实；「不操作」与无可同步的位置都直接跳过。
    ///
    /// 返回这次同步的任务，被跳过时为 null：退出那一档要等它落地才关（见 <see cref="ExitAfterSyncAsync"/>）。
    /// </summary>
    private Task? StartSync(SyncTrigger trigger)
    {
        var (action, throttledByConfig) = _config.Behavior.Sync.For(trigger);
        if (action == SyncAction.None)
        {
            return null;
        }

        // 锚点 (0,0) 表示尚未读到正文，此时上传会把服务端进度重置到第一章。
        if (_session.CurrentBook is not { } book || !_session.HasPosition)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        var window = TimeSpan.FromSeconds(SyncSettings.ClampThrottle(_config.Behavior.Sync.ThrottleSeconds));
        var throttled = throttledByConfig && now - _lastProgressWrite < window;

        if (SourceFor(book.BookUrl).ProgressSink is null)
        {
            // 本地书：进度没有服务端副本。唤出时探活一次，刷新页脚与徽章上的服务端状态
            // （探活只读取服务端书架，不涉及本机位置）。
            if (trigger == SyncTrigger.Summoned &&
                !throttled &&
                !string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
            {
                _lastProgressWrite = now;
                _ = ProbeAsync();
            }

            return null;
        }

        if (_syncInFlight || throttled)
        {
            return null;
        }

        // 时间戳与单飞标记在此先置位：后续请求异步执行，同一批触发可能连续到达。
        _lastProgressWrite = now;
        _syncInFlight = true;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            // 界面已关闭（正在退出），无会话可同步。
            _syncInFlight = false;
            return null;
        }

        // 交由 dispatcher 执行：调用方可能是全局鼠标钩子（回调发生于消息泵内部），
        // 此时 SynchronizationContext 未必属于界面线程，而后续流程要访问会话与阅读页。
        // Unwrap 拿到的是「里面那次同步真的结束」——退出那一档等的是它。
        // 也留一份在字段上：单飞挡下退出那次新请求时，退出等的是仍然在飞的这一份。
        var task = dispatcher.InvokeAsync(() => RunSyncAsync(action)).Task.Unwrap();
        _syncInFlightTask = task;
        return task;
    }

    /// <summary>按配置同步一次，不等结果。窗口显隐与翻页都走这里。</summary>
    private void RequestSync(SyncTrigger trigger) => _ = StartSync(trigger);

    /// <summary>
    /// 执行一次自动同步。<paramref name="action"/> 决定方向：Push 上传本机位置；
    /// Pull 先取服务端书架（durChapterTime 在其中）再跳转；Compare 比较两端时间戳后择一执行。
    ///
    /// 本路径不产生界面提示：结果只反映在徽章与页脚的服务端状态上。
    /// </summary>
    private async Task RunSyncAsync(SyncAction action)
    {
        // 单飞标记由 RequestSync 置位，此处仅负责复位。
        try
        {
            if (_session.CurrentBook is not { } book)
            {
                return;
            }

            if (action == SyncAction.Push)
            {
                await FlushProgressAsync();
                return;
            }

            // Pull 与 Compare 都需要服务端记录的位置，它只存在于书架项中。
            var (entries, error) = await FetchWebShelfAsync();
            if (error is not null)
            {
                // 够不着的情况已由 NoteServerFailure 记入徽章。
                return;
            }

            // 请求期间可能已切换书籍。
            if (_session.CurrentBook?.BookUrl != book.BookUrl)
            {
                return;
            }

            if (entries.FirstOrDefault(e => e.Book.BookUrl == book.BookUrl) is not { } entry)
            {
                // 服务端书架不含此书（已删除，或已更换服务端）。
                return;
            }

            var (anchor, posMapper, originTime) = action == SyncAction.Compare
                ? ReadingPositionRestore.For(entry, _progress.Positions, _progress.PositionTimes)
                : ReadingPositionRestore.FromServer(entry);

            // Compare 返回 null 换算函数表示判定采用本机位置，此时上传。
            if (action == SyncAction.Compare && posMapper is null)
            {
                await FlushProgressAsync();
                return;
            }

            await ApplyRemoteAnchorAsync(anchor, posMapper, originTime);
        }
        finally
        {
            _syncInFlight = false;
        }
    }

    /// <summary>跳转到服务端记录的位置。已在同一位置时不动作，避免重排当前页。</summary>
    private async Task ApplyRemoteAnchorAsync(ReadingAnchor anchor, Func<string, int, int>? posMapper, long originTime)
    {
        if (IsAlreadyAt(anchor, posMapper))
        {
            return;
        }

        var outcome = await _session.GoToChapterAsync(anchor.ChapterIndex, anchor.ChapterPos, posMapper);
        if (!outcome.IsSuccess)
        {
            NoteServerFailure(outcome.ErrorMessage);
            return;
        }

        PersistAnchor(originTime);
        _reading?.RenderPage();
    }

    /// <summary>
    /// 服务端位置是否即当前位置。比较前需换算到本项目的原始下标，换算依赖本章正文；
    /// 正文不可用时返回 false，由导航流程取回正文后重新定位。
    /// </summary>
    private bool IsAlreadyAt(ReadingAnchor anchor, Func<string, int, int>? posMapper)
    {
        if (anchor.ChapterIndex != _session.Anchor.ChapterIndex)
        {
            return false;
        }

        if (_session.RawChapterText is not { } raw)
        {
            return false;
        }

        var pos = posMapper is null ? anchor.ChapterPos : posMapper(raw, anchor.ChapterPos);
        return pos == _session.Anchor.ChapterPos;
    }

    /// <summary>
    /// 关机路径上的最后一道保险：把当前位置回传一次并等它落地（上限 <see cref="ProgressFlushWait"/>）。
    ///
    /// 它只在上传方向上有意义——写入链不回到界面线程（末段为 ConfigureAwait(false)），
    /// 而 OnExit 里界面线程是被阻塞着等的（见 <see cref="App.OnExit"/>）。
    /// 配置成强制拉取时它整个跳过——那一次的方向是「服务端覆盖本机」，临走前再上传一遍
    /// 正好把刚采纳的位置反着盖回去（<see cref="ExitAfterSyncAsync"/> 已按配置执行过）。
    ///
    /// 位置与上次成功发送的一致时不再发一次：那条路刚刚发过（见 <see cref="StartSync"/>）。
    ///
    /// 窗口在这里就先收起来：各条关机路径都从这里过，而下面那次等待不该让人对着一个
    /// 已经决定要关的窗口。
    /// </summary>
    public void FlushProgressAndWait()
    {
        HideWindows();

        // 只在退出那一档的方向可能上传时才补这一次：配置成强制拉取时，本机位置不该在临走前
        // 盖掉服务端那份（ExitAfterSyncAsync 已经按配置拉过一次了）。
        if (_config.Behavior.Sync.For(SyncTrigger.Exit).Action is SyncAction.None or SyncAction.Pull)
        {
            return;
        }

        if (_session.CurrentBook is { } book &&
            _serverPosition is { } known &&
            known.BookUrl == book.BookUrl &&
            known.Anchor == _session.Anchor)
        {
            return;
        }

        var budget = RemainingExitBudget();
        if (budget <= TimeSpan.Zero)
        {
            return;
        }
        // 这一次不回写徽章：进程马上就走，这个结论没人看得到——何况界面线程正卡在下面这个
        // Wait 里，回写还得排到它后面才轮得到。
        FlushProgressAsync(updatesBadge: false).Wait(budget);
    }

    /// <summary>
    /// 这一次关机还剩多少等待预算。两次等待（<see cref="ExitAfterSyncAsync"/> 与
    /// <see cref="FlushProgressAndWait"/>）共用 <see cref="ProgressFlushWait"/> 这一份总量，
    /// 于是「点了退出到进程真的结束」有个确定的上限。
    /// </summary>
    private TimeSpan RemainingExitBudget()
    {
        if (_exitStartedTicks == 0)
        {
            return ProgressFlushWait;
        }

        var spent = TimeSpan.FromMilliseconds(Environment.TickCount64 - _exitStartedTicks);
        return spent >= ProgressFlushWait ? TimeSpan.Zero : ProgressFlushWait - spent;
    }

    /// <summary>
    /// 退出前把窗口收起来：后面最多还要等一次同步（上限 <see cref="ProgressFlushWait"/>），
    /// 不该让人对着一个已经决定要关的窗口。取色放大镜也在其中。
    /// </summary>
    private void HideWindows()
    {
        _pickOverlay?.Hide();
        _reading?.Hide();
        _manage?.Hide();
    }

    /// <summary>
    /// 退出之前先把「退出程序」这一档配置的动作执行完（最多等 <see cref="ProgressFlushWait"/>），再关。
    ///
    /// 不阻塞界面线程：等待是 await 出去的，续体回到界面线程才 Shutdown，两者不会互相卡住。
    /// 这样拉取与比较时间在这里也真的能做完——换成阻塞等待的话，它们的续体永远回不到界面线程，
    /// 只会等到超时然后什么都没发生。窗口此时已经收起来了（见 <see cref="HideWindows"/>），
    /// 所以这段时间对用户来说就是「程序已经关掉了」。
    /// 这里同时开始计时：OnExit 里那道保险只拿剩下的时间（见 <see cref="RemainingExitBudget"/>）。
    /// </summary>
    private async Task ExitAfterSyncAsync()
    {
        _exitStartedTicks = Environment.TickCount64;

        try
        {
            // 单飞挡下退出那一档的新请求时，等的是仍在飞的那一次：那条路刚刚发过，
            // 而它随进程一起消失就等于这一档什么都没做。
            if ((StartSync(SyncTrigger.Exit) ?? _syncInFlightTask) is { } sync)
            {
                await Task.WhenAny(sync, Task.Delay(ProgressFlushWait));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
        finally
        {
            ShutdownApplication();
        }
    }

    /// <summary>关掉程序。可能要从不持有 dispatcher 的线程上调进来，所以显式回到界面线程。</summary>
    private static void ShutdownApplication()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Application.Current?.Shutdown();
            return;
        }

        dispatcher.InvokeAsync(() => Application.Current?.Shutdown());
    }

    /// <summary>把当前位置立刻回传一次，并把这次回传的任务交给调用方。</summary>
    /// <param name="updatesBadge">这次回传的结论要不要写进徽章。见 <see cref="WriteProgressAsync"/>。</param>
    private Task FlushProgressAsync(bool updatesBadge = true)
    {
        // 同上：没读到过位置就没有可回传的东西。退出时的那次回传（FlushProgressAndWait）也走这里。
        if (_session.CurrentBook is null || !_session.HasPosition)
        {
            return Task.CompletedTask;
        }

        _lastProgressWrite = DateTime.UtcNow;
        return WriteProgressAsync(_session.Anchor, _session.ChapterTitle, _session.RawChapterText, updatesBadge);
    }

    /// <summary>
    /// 「拉取进度」：问服务端这本书读到哪了，直接落到那儿。
    ///
    /// <b>不比较时间</b>——「取较晚的一份」只用于自动同步的几个时机（打开书、隐藏窗口、退出）；
    /// 手动两颗按钮是互相对称的强制单向：拉取用服务端的覆盖本机，上传用本机的覆盖服务端。
    /// 不这样，本机刚翻过页、时间戳更新，拉取就成了空动作：本机更晚时只报一句「保留这一章
    /// 不动」，同一章内更是直接说「与当前一致」——服务端在这一章里的偏移根本不生效。
    /// 代价是显式拉取可能把本机的位置改旧，那是这个动作本身的意思。
    /// </summary>
    public Task PullProgressAsync() => PullCoreAsync(announce: true);

    /// <summary>
    /// 拉取的核心。announce 只管「要不要出声」：手动那颗按钮要当场给答复；换服务端地址那一路是
    /// 自动的，不打扰正文——成败由徽章与页脚体现。两边方向一致：都是强制拉取，不比时间。
    ///
    /// expectedBookUrl 给自动那一路用：请求飞在路上时用户可能已经在书架上开了别的书，
    /// 那就别拿旧书的位置去动现在这本（手动那颗按钮是当场按的，不需要这道闸）。
    /// </summary>
    private async Task PullCoreAsync(bool announce, string? expectedBookUrl = null)
    {
        void Say(string message)
        {
            if (announce)
            {
                ShowReadingToast(message);
            }
        }

        if (_session.CurrentBook is not { } book)
        {
            Say("还没有打开书");
            return;
        }

        if (SourceFor(book.BookUrl).ProgressSink is null)
        {
            Say("本地书没有服务端进度，位置只存在本机");
            return;
        }

        var (entries, error) = await FetchWebShelfAsync();
        if (error is not null)
        {
            Say(error);
            return;
        }

        // 请求期间可能已切换书籍（换地址那一路会先把人送回书架）。
        if (expectedBookUrl is not null && _session.CurrentBook?.BookUrl != expectedBookUrl)
        {
            return;
        }

        if (entries.FirstOrDefault(e => e.Book.BookUrl == book.BookUrl) is not { } entry)
        {
            Say("这本书不在服务端书架上");
            return;
        }

        // 显式动作：要的就是服务端停在哪。不比时间戳，也不因为「本机这份更晚」而不动。
        var (anchor, posMapper, originTime) = ReadingPositionRestore.FromServer(entry);

        var outcome = await _session.GoToChapterAsync(anchor.ChapterIndex, anchor.ChapterPos, posMapper);
        if (!outcome.IsSuccess)
        {
            Say(outcome.ErrorMessage);
            return;
        }

        PersistAnchor(originTime);
        _reading?.RenderPage();
        Say($"已拉取服务端进度：{_session.ChapterTitle}");
    }

    /// <summary>
    /// 「上传进度」：立刻回传一次，并且等它的结果。
    ///
    /// 常规路径（翻页节流、窗口隐藏、退出）都是静默的，只有这颗按钮需要当场告诉用户成没成；
    /// 它是明示动作——直接以本机位置为准，不比时间戳（要比就用「拉取进度」）。
    /// </summary>
    public async Task PushProgressAsync()
    {
        if (_session.CurrentBook is not { } book)
        {
            ShowReadingToast("还没有打开书");
            return;
        }

        if (!_session.HasPosition)
        {
            ShowReadingToast("还没有读到正文，没有可上传的位置");
            return;
        }

        if (SourceFor(book.BookUrl).ProgressSink is null)
        {
            ShowReadingToast("本地书没有服务端可传，位置只存在本机");
            return;
        }

        PersistAnchor();
        _lastProgressWrite = DateTime.UtcNow;

        var error = await WriteProgressAsync(_session.Anchor, _session.ChapterTitle, _session.RawChapterText, updatesBadge: true);

        ShowReadingToast(error ?? $"已上传当前进度：{_session.ChapterTitle}");
    }

    /// <summary>
    /// 把当前位置回传给服务端。章内偏移要先换到服务端自己的下标空间去——那边图片整段只占一个
    /// 字符、章标题还排在正文之前（见 <see cref="LegadoPosition"/>）。正文没到手就没法换算，
    /// 这一次直接不发，而不是把本项目的下标当成服务端那个发出去。
    /// </summary>
    /// <returns>
    /// 失败的原因；成功（或本来就没有回传能力）是 null。常规路径不看它——只有「上传进度」
    /// 那颗按钮要当场给用户一个答复。
    /// </returns>
    /// <param name="updatesBadge">
    /// 这次回传的结论要不要写进徽章。要：送达即绿、够不着即红——徽章因此不必等下一次探活
    /// 才知道服务端好了。只有「退出」那条路不要，理由写在那边。
    /// </param>
    private async Task<string?> WriteProgressAsync(ReadingAnchor anchor, string chapterTitle, string? rawChapterText, bool updatesBadge)
    {
        var book = _session.CurrentBook;
        if (book is null)
        {
            return null;
        }

        // 本地书源没有回传能力（ProgressSink 是 null），所以这里不是「判断一下再跳过」，
        // 而是根本没有东西可调——这条不变量是结构上的，不靠谁记得加 if。
        if (SourceFor(book.BookUrl).ProgressSink is not { } sink)
        {
            return null;
        }

        // 正文没到手就没法换算：直接发原始下标，等于把本项目的下标空间当成服务端那个用，
        // 带图章节里这个数会偏掉「排在它前面的那些图片的长度」——实测一章能偏十万字符，比不发更糟。
        // 不发送也不会丢失：翻页、隐藏窗口、退出时都会重试。
        if (rawChapterText is null)
        {
            return "这一章的正文还没读进来，位置没有回传";
        }

        try
        {
            // 时间用「这次回传携带的位置是什么时候在 progress.json 里记下的」，不是「现在」：两边同一个口径，
            // 比时间才比得出「谁最近读过」（见 ReadingPositionRestore）。查不到（旧版 config 搬过来的位置、
            // 或从没落过盘）就退回现在——总比发个 0 把服务端的时间戳抹掉好。
            var stamp = _progress.PositionTimes.TryGetValue(book.BookUrl, out var recorded)
                ? recorded
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // 服务端按书名加作者匹配书籍；同名同作者会写串，这里只记日志不打扰用户。
            var outcome = await sink
                .SaveProgressAsync(BuildProgress(book, anchor, chapterTitle, rawChapterText, stamp))
                .ConfigureAwait(false);

            if (outcome.IsSuccess)
            {
                _serverPosition = (book.BookUrl, anchor);

                // 回传是真实请求，它答了话就算数：徽章据此变绿，用户不必为这个去点一次「重连」。
                if (updatesBadge)
                {
                    NoteServerSuccess();
                }
            }
            else if (updatesBadge)
            {
                // 只有「够不着」才变红（判据在 NoteServerFailure 里），与书架、打开、翻页三条路同一个口子。
                NoteServerFailure(outcome.ErrorMessage);
            }

            return outcome.IsSuccess ? null : outcome.ErrorMessage;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return $"回传进度时出错：{ex.Message}";
        }
    }

    /// <summary>
    /// 回传用的那条记录。章内偏移在这里换算到服务端的下标空间（见 <see cref="LegadoPosition"/>），
    /// 时间用「这个位置是什么时候读到的」，不是「现在」。
    /// </summary>
    private static BookProgress BuildProgress(
        Book book,
        ReadingAnchor anchor,
        string chapterTitle,
        string rawChapterText,
        long stamp) =>
        new(
            book.Name,
            book.Author,
            anchor.ChapterIndex,
            LegadoPosition.ToServer(rawChapterText, chapterTitle, anchor.ChapterPos),
            stamp,
            chapterTitle);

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
    /// 一次书架快照。列表与错误走<b>两条路</b>：这既是流式的前提，也是本来就有的事实——
    /// web 那边读不到从来不算「书架读取失败」，本地书还在。
    ///
    /// 以前这个区分是靠返回值里一句特殊的失败勉强表达的（本地空 + web 报错才 Fail），
    /// 而流式发出去的第一批根本没法回头改口。现在失败从列表里拿出来了，由徽章负责显示，
    /// 列表就永远是「实际拿到了什么」。
    /// </summary>
    public readonly record struct ShelfSnapshot(IReadOnlyList<ShelfEntry> Entries, string? WebError);

    /// <summary>
    /// 本地书这一路。永远成功：它是内存里的 library.json，没有 I/O，也没有网络。
    /// 单独开一个口子，是为了让书架页能把它<b>立刻</b>画出来，而不是等 web 一起。
    /// </summary>
    public async Task<IReadOnlyList<ShelfEntry>> FetchLocalShelfAsync()
    {
        var entries = new List<ShelfEntry>();

        var local = await _localSource.GetBookshelfAsync();
        if (local.IsSuccess && local.Value is not null)
        {
            foreach (var book in local.Value)
            {
                entries.Add(new ShelfEntry(await WithLocalProgressAsync(book), BookSourceKind.Local));
            }
        }

        return entries;
    }

    /// <summary>
    /// web 书架这一路。慢，而且可能失败——所以它单独一个口子，
    /// 让调用方自己决定「等它」还是「先把本地书摆出来」。
    /// </summary>
    /// <returns>拿到的书；拿不到就是空列表加一句原因。它<b>不是异常</b>，也不是列表的失败。</returns>
    public async Task<(IReadOnlyList<ShelfEntry> Entries, string? Error)> FetchWebShelfAsync(
        CancellationToken cancellationToken = default)
    {
        // 没配地址不是「读不到」，是「本来就没有这一路」——那不算错误，也就没有理由写进徽章。
        if (string.IsNullOrWhiteSpace(_config.Behavior.ServerAddress))
        {
            return ([], null);
        }

        var web = await _webSource.GetBookshelfAsync(cancellationToken);
        if (web.IsSuccess && web.Value is not null)
        {
            return (web.Value.Select(b => new ShelfEntry(b, BookSourceKind.Web)).ToList(), null);
        }

        // 顺手把徽章改成「连接失败」——用户不必等自己去点重连。
        NoteServerFailure(web.ErrorMessage);
        return ([], web.ErrorMessage);
    }

    /// <summary>两路合起来一次拿全。给「恢复上次那本书」用：它要在一份完整名单里找。</summary>
    public async Task<ShelfSnapshot> FetchShelfAsync(CancellationToken cancellationToken = default)
    {
        var local = await FetchLocalShelfAsync();
        var (web, error) = await FetchWebShelfAsync(cancellationToken);

        // 本地在前、web 追加在后——与原来一致，所以改成流式不会打乱书架上的顺序。
        return new ShelfSnapshot([.. local, .. web], error);
    }

    /// <summary>
    /// 本地书的进度存在本机的阅读记录里，不在书籍模型上。书架那行要显示「读到第几章」，
    /// 所以打开书架时把它填回去。
    /// </summary>
    private async Task<Book> WithLocalProgressAsync(Book book)
    {
        if (!_progress.Positions.TryGetValue(book.BookUrl, out var anchor))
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
        var positions = new Dictionary<string, ReadingAnchor>(_progress.Positions, StringComparer.Ordinal);
        positions.Remove(key);

        var times = new Dictionary<string, long>(_progress.PositionTimes, StringComparer.Ordinal);
        times.Remove(key);

        var choices = new Dictionary<string, long>(_config.Behavior.TocRuleChoices, StringComparer.Ordinal);
        choices.Remove(key);

        _progress = _progress with
        {
            Positions = positions,
            PositionTimes = times,
            LastBookUrl = _progress.LastBookUrl == key ? null : _progress.LastBookUrl,
        };
        PersistProgress();

        UpdateBehavior(_config.Behavior with { TocRuleChoices = choices });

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


    /// <summary>重来一次刚才失败的请求，而不是让用户自己去猜哪里可以点。</summary>
    public async Task RetryAsync()
    {
        var action = _lastFailedAction;
        _lastFailedAction = null;
        ShowReadingMessage(null);

        if (action is not null)
        {
            await action();
            return;
        }

        await ResumeLastBookAsync();
    }

    /// <summary>
    /// 探活的一次性预算：短，而且<b>不重试</b>。
    ///
    /// 可以这么短，是因为这是给「徽章」用的判断，而用户就坐在旁边——连不上他点一下就能重来。
    /// 自动重试在这里是错的：它把等待从「一次往返」放大成「往返 × 重试次数」，
    /// 放大出来的那几十秒里用户什么都做不了，而结局与第一次完全相同。
    ///
    /// 只压缩探活。真正取数（书架、章节正文）仍走常规预算：弱网下把正文也按 4 秒判死，
    /// 会把本来读得完的书变成读不完。
    /// </summary>
    private static readonly LegadoClientOptions ProbeOptions = new()
    {
        Timeout = TimeSpan.FromSeconds(4),
        RetryDelays = [],
    };

    /// <summary>正在飞的那一次探活。完成之后自然失效，不需要谁去清它。</summary>
    private Task<ServerStatus>? _probeInFlight;

    /// <summary>
    /// 探一次服务端。
    ///
    /// 传 addressOverride 就试那个地址（面板里「测试连通性」用），不给就试已保存的地址。
    /// <b>只有后者会改徽章</b>：试一个还没保存的地址，不该动「当前配置好不好用」这个结论。
    /// </summary>
    public Task<ServerStatus> ProbeAsync(string? addressOverride = null, CancellationToken cancellationToken = default)
    {
        // 试草稿地址探的是另一个目标，不能拿别人的结论顶替，所以它从不共享。
        if (addressOverride is not null)
        {
            return ProbeCoreAsync(addressOverride, updatesBadge: false, cancellationToken);
        }

        // 「启动时的自动探测」和「恢复上次那本 web 书之前的探测」是同一件事，而且会同时发生。
        // 共用一次在途请求：对同一个地址同时发两次请求没有意义，还会让徽章闪。
        if (_probeInFlight is { IsCompleted: false } flying)
        {
            return flying;
        }

        var probe = ProbeCoreAsync(null, updatesBadge: true, cancellationToken);
        _probeInFlight = probe;
        return probe;
    }

    private async Task<ServerStatus> ProbeCoreAsync(
        string? addressOverride,
        bool updatesBadge,
        CancellationToken cancellationToken)
    {
        var address = addressOverride ?? _config.Behavior.ServerAddress;

        if (!ServerAddress.TryNormalize(address, out var normalized, out var error))
        {
            var invalid = new ServerStatus(ServerState.Unreachable, error);
            if (updatesBadge)
            {
                SetServerStatus(invalid);
            }

            return invalid;
        }

        // 地址是可选的：空着不叫「连不上」，它就是「只用本地书」。
        if (normalized.Length == 0)
        {
            if (updatesBadge)
            {
                SetServerStatus(ServerStatus.NotConfigured);
            }

            return ServerStatus.NotConfigured;
        }

        if (updatesBadge)
        {
            SetServerStatus(ServerStatus.Testing);
        }

        // 每次探测单开一个 HttpClient：它的 BaseAddress 就是这次要试的地址，
        // 于是探测与「当前配置」解耦——换地址的半路上探测也不会串味。
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.BaseAddress = new Uri(normalized);
        var probe = new LegadoClient(http, ProbeOptions);
        var result = await probe.GetBookshelfAsync(cancellationToken);

        var status = result.IsSuccess
            ? new ServerStatus(ServerState.Connected, $"连接正常，服务端书架共 {result.Value?.Count ?? 0} 本书。")
            : new ServerStatus(ServerState.Unreachable, result.ErrorMessage);

        if (updatesBadge)
        {
            SetServerStatus(status);
        }

        return status;
    }

    public void RequestExit()
    {
        // 两个全局副作用先摘掉：低级鼠标钩子与全局热键。它们是这个进程里唯一会影响
        // **别的程序**的东西（钩子挂着而进程不再泵消息，全机器的鼠标都会卡在它的超时上），
        // 而且摘下之后，接下来这段等待里没有任何输入还能作用到这个即将退出的进程上。
        // Dispose 里还会各摘一次，两者都是幂等的。
        _mouse?.Dispose();
        _hotkeys?.Dispose();

        // 去抖中的字号改动先落地，别让最后一次滚轮白滚。
        _fontZoomTimer.Stop();
        ApplyPendingFontSize();

        PersistAnchor();

        // 先把窗口收起来（界面仍在泵消息，只是不再显示任何东西）。
        HideWindows();

        // 按配置把这一档的动作做完再关：等的是那次同步本身，不是界面线程（见 ExitAfterSyncAsync）。
        _ = ExitAfterSyncAsync();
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
