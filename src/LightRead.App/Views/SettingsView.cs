using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LightRead.App.Interop;
using LightRead.App.Services;
using LightRead.Core.Config;
using LightRead.Core.Library;
using LightRead.Core.Rules;

namespace LightRead.App.Views;

/// <summary>
/// 设置页：常规 / 外观 / 快捷键 / 目录规则 / 同步 各一栏。
///
/// tab 条是手写的按钮条，不用 WPF 自带的 TabControl：它的选中态模板把背景写死成系统窗口色，
/// 深色模式下会变成一块白，要压下去得整块换 ControlTemplate，代价大于收益。
/// 这里复用已经跟随主题的按钮样式，选中态用一条下划线标出来。
/// </summary>
internal sealed class SettingsView : Grid
{
    private readonly AppHost _host;
    private readonly ManagePalette _palette;

    // 调色板里的共享画刷实例：换主题时它们自己变色，这里不用重新套一遍。
    private readonly Brush Text;
    private readonly Brush Dim;
    private readonly Brush _strong;
    private readonly Brush _warning;
    private readonly Brush _surface;
    private readonly Brush _border;

    private readonly Grid _contentHost = new();
    private readonly Dictionary<string, Button> _tabButtons = new();
    private readonly Dictionary<string, ScrollViewer> _pages = new();

    private readonly ComboBox _profiles = new();
    private readonly ComboBox _themeCombo = new();
    private readonly ComboBox _fontFamily = new();
    private readonly TextBox _backgroundBox = new();
    private readonly TextBox _foregroundBox = new();
    private readonly Button _backgroundSwatch = new();
    private readonly CheckBox _keepVisible = new();
    private readonly Button _foregroundSwatch = new();
    private readonly TextBox _fontSizeBox = new();
    private readonly TextBox _headingFontSizeBox = new();
    private readonly TextBox _paragraphSpacingBox = new();
    private readonly CheckBox _headingBold = new();
    private readonly ComboBox _headingAlign = new();
    private readonly TextBox _lineSpacingBox = new();
    private readonly TextBox _letterSpacingBox = new();
    private readonly TextBox _marginLeft = new();
    private readonly TextBox _marginTop = new();
    private readonly TextBox _marginRight = new();
    private readonly TextBox _marginBottom = new();
    private readonly CheckBox _footerVisible = new();
    private readonly CheckBox _footerChapter = new();
    private readonly CheckBox _footerBook = new();
    private readonly ComboBox _footerProgress = new();
    private readonly TextBox _footerMarginLeft = new();
    private readonly TextBox _footerMarginTop = new();
    private readonly TextBox _footerMarginRight = new();
    private readonly TextBox _footerMarginBottom = new();
    private readonly TextBlock _hotkeyStatus = new();

    private readonly Dictionary<HotkeyAction, HotkeyBox> _hotkeyBoxes = new();
    private readonly TextBox _fallbackChunkBox = new();
    private readonly ComboBox _syncSummon = new();
    private readonly ComboBox _syncHide = new();
    private readonly ComboBox _syncPageTurn = new();
    private readonly ComboBox _syncInterval = new();
    private readonly ComboBox _syncExit = new();
    private readonly CheckBox _syncThrottleSummon = new();
    private readonly CheckBox _syncThrottleHide = new();
    private readonly CheckBox _syncThrottlePageTurn = new();
    private readonly CheckBox _syncThrottleInterval = new();
    private readonly CheckBox _syncThrottleExit = new();
    private readonly TextBox _syncIntervalSeconds = new();
    private readonly TextBox _syncThrottleSeconds = new();

    private bool _suppress;

    public SettingsView(AppHost host, ManagePalette palette)
    {
        _host = host;
        _palette = palette;
        Text = palette.Text;
        Dim = palette.DimText;
        _strong = palette.StrongText;
        _warning = palette.Warning;
        _surface = palette.Surface;
        _border = palette.Border;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // 搭页面时复选框会按当前值初始化并触发 Checked/Unchecked，
        // 那时后面的页面还没建好，Reload 会去拿不存在的控件——先压住，全部搭完再统一 Reload。
        _suppress = true;
        _pages["常规"] = Wrap(BuildGeneralPage());
        _pages["外观"] = Wrap(BuildAppearancePage());
        _pages["快捷键"] = Wrap(BuildHotkeyPage());

        _pages["目录规则"] = Wrap(BuildTocRulePage());
        _pages["同步"] = Wrap(BuildSyncPage());
        _suppress = false;

        var strip = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var title in _pages.Keys)
        {
            strip.Children.Add(TabButton(title));
        }

        SetRow(strip, 0);
        Children.Add(strip);

        var separator = new Border
        {
            Height = 1,
            Background = Dim,
            Opacity = 0.4,
            Margin = new Thickness(0, 6, 0, 10),
        };
        SetRow(separator, 1);
        Children.Add(separator);

        SetRow(_contentHost, 2);
        Children.Add(_contentHost);

        Select("常规");
        Reload();
    }

    /// <summary>把配置里的当前值重新灌进控件。</summary>
    public void Reload()
    {
        // 必须 try/finally：这里一旦抛异常，_suppress 会永远停在 true，
        // 之后在设置里做的任何修改都会被无声忽略。
        _suppress = true;
        try
        {
            ReloadCore();
        }
        finally
        {
            _suppress = false;
        }
    }

    private void ReloadCore()
    {
        var profile = _host.Profile;

        _profiles.ItemsSource = _host.Config.Profiles.Select(p => p.Name).ToList();
        _profiles.SelectedItem = profile.Name;

        _themeCombo.SelectedIndex = _host.Behavior.ManageTheme switch
        {
            ManageThemeMode.Light => 1,
            ManageThemeMode.Dark => 2,
            _ => 0,
        };

        _backgroundBox.Text = profile.Background;
        _foregroundBox.Text = profile.Foreground;
        PaintSwatch(_backgroundSwatch, profile.Background);
        PaintSwatch(_foregroundSwatch, profile.Foreground);
        _fontFamily.SelectedItem = profile.FontFamily;
        _fontSizeBox.Text = profile.FontSize.ToString(CultureInfo.InvariantCulture);
        _headingFontSizeBox.Text = profile.HeadingFontSize.ToString(CultureInfo.InvariantCulture);
        _headingAlign.SelectedIndex = profile.HeadingAlignment == HeadingAlignmentMode.Center ? 1 : 0;
        _lineSpacingBox.Text = profile.LineSpacing.ToString(CultureInfo.InvariantCulture);
        _letterSpacingBox.Text = profile.LetterSpacing.ToString(CultureInfo.InvariantCulture);
        _paragraphSpacingBox.Text = profile.ParagraphSpacing.ToString(CultureInfo.InvariantCulture);
        _marginLeft.Text = profile.Margins.Left.ToString(CultureInfo.InvariantCulture);
        _marginTop.Text = profile.Margins.Top.ToString(CultureInfo.InvariantCulture);
        _marginRight.Text = profile.Margins.Right.ToString(CultureInfo.InvariantCulture);
        _marginBottom.Text = profile.Margins.Bottom.ToString(CultureInfo.InvariantCulture);
        _footerMarginLeft.Text = profile.FooterMargins.Left.ToString(CultureInfo.InvariantCulture);
        _footerMarginTop.Text = profile.FooterMargins.Top.ToString(CultureInfo.InvariantCulture);
        _footerMarginRight.Text = profile.FooterMargins.Right.ToString(CultureInfo.InvariantCulture);
        _footerMarginBottom.Text = profile.FooterMargins.Bottom.ToString(CultureInfo.InvariantCulture);
        _footerVisible.IsChecked = profile.Footer.Show;
        _footerChapter.IsChecked = profile.Footer.ShowChapterProgress;
        _footerBook.IsChecked = profile.Footer.ShowBookProgress;
        _footerProgress.SelectedIndex = profile.Footer.ChapterProgressAsPercent ? 0 : 1;
        _fallbackChunkBox.Text = _host.Behavior.FallbackChunkChars.ToString(CultureInfo.InvariantCulture);

        var sync = _host.Behavior.Sync;
        SelectSyncAction(_syncSummon, sync.OnSummon);
        SelectSyncAction(_syncHide, sync.OnHide);
        SelectSyncAction(_syncPageTurn, sync.OnPageTurn);
        SelectSyncAction(_syncInterval, sync.OnInterval);
        SelectSyncAction(_syncExit, sync.OnExit);
        _syncThrottleSummon.IsChecked = sync.ThrottleOnSummon;
        _syncThrottleHide.IsChecked = sync.ThrottleOnHide;
        _syncThrottlePageTurn.IsChecked = sync.ThrottleOnPageTurn;
        _syncThrottleInterval.IsChecked = sync.ThrottleOnInterval;
        _syncThrottleExit.IsChecked = sync.ThrottleOnExit;
        _syncIntervalSeconds.Text = sync.IntervalSeconds.ToString(CultureInfo.InvariantCulture);
        _syncThrottleSeconds.Text = sync.ThrottleSeconds.ToString(CultureInfo.InvariantCulture);


        _hotkeyBoxes[HotkeyAction.MasterSwitch].Gesture = _host.Behavior.MasterSwitchHotkey;
        _hotkeyBoxes[HotkeyAction.ManageWindow].Gesture = _host.Behavior.ManageWindowHotkey;
        _hotkeyBoxes[HotkeyAction.Menu].Gesture = _host.Behavior.MenuHotkey;
        _hotkeyBoxes[HotkeyAction.PreviousPage].Gesture = _host.Behavior.PreviousPageHotkey;
        _hotkeyBoxes[HotkeyAction.NextPage].Gesture = _host.Behavior.NextPageHotkey;
        _hotkeyBoxes[HotkeyAction.PreviousChapter].Gesture = _host.Behavior.PreviousChapterHotkey;
        _hotkeyBoxes[HotkeyAction.NextChapter].Gesture = _host.Behavior.NextChapterHotkey;
        _hotkeyStatus.Text = _host.Hotkeys is { } hotkeys && hotkeys.Failures.Count > 0
            ? string.Join("；", hotkeys.Failures)
            : string.Empty;
    }


    // ---- tab 条 ----

    private Button TabButton(string title)
    {
        var button = new Button
        {
            Content = title,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(16, 6, 16, 6),
            BorderThickness = new Thickness(0),
        };

        button.Click += (_, _) => Select(title);
        _tabButtons[title] = button;
        return button;
    }

    private void Select(string title)
    {
        if (!_pages.TryGetValue(title, out var page))
        {
            return;
        }

        _contentHost.Children.Clear();
        _contentHost.Children.Add(page);

        foreach (var (name, button) in _tabButtons)
        {
            var selected = name == title;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Opacity = selected ? 1.0 : 0.72;
            button.Background = selected ? _palette.CurrentChapter : Brushes.Transparent;
        }
    }

    private static ScrollViewer Wrap(StackPanel page) => new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Content = page,
    };

    private static StackPanel Page() => new() { Margin = new Thickness(2) };

    // ---- 常规 ----

    private StackPanel BuildGeneralPage()
    {
        var page = Page();

        var ui = Group("界面");
        _themeCombo.Width = 160;
        _themeCombo.ItemsSource = new[] { "跟随系统", "浅色", "深色" };
        _themeCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || _themeCombo.SelectedIndex < 0)
            {
                return;
            }

            _host.SetManageTheme(_themeCombo.SelectedIndex switch
            {
                1 => ManageThemeMode.Light,
                2 => ManageThemeMode.Dark,
                _ => ManageThemeMode.FollowSystem,
            });
        };
        ui.Children.Add(Wrap("管理窗配色", _themeCombo));
        ui.Children.Add(Hint("阅读窗配色见「外观」页。"));
        page.Children.Add(Card(ui));

        var reading = Group("阅读");
        reading.Children.Add(CheckRow("滚轮翻页", _wheelTurns,
            () => _host.Behavior.WheelTurnsPages,
            value => _host.UpdateBehavior(_host.Behavior with { WheelTurnsPages = value })));

        page.Children.Add(Card(reading));

        // 权限。它要的不是「多一点权限」，而是「和提权的程序平级」：以管理员身份运行的游戏占着
        // 前台时，权限更低的进程抢不到前台，阅读页唤出来也会被压在它下面。清单里写
        // requireAdministrator 就是每次启动都弹 UAC，而平时并不需要管理员，所以交给用户自己打钩。
        var permissions = Group("权限");
        var runAsAdmin = new CheckBox();
        permissions.Children.Add(CheckRow("以管理员身份运行", runAsAdmin,
            () => _host.Behavior.RunAsAdministrator,
            value => _host.UpdateBehavior(_host.Behavior with { RunAsAdministrator = value })));

        var elevationNote = new TextBlock
        {
            Foreground = _warning,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            Text = "上次请求管理员权限被取消，这一次仍以普通权限运行；下次启动会再试一次。",
            Visibility = _host.ElevationDeclined ? Visibility.Visible : Visibility.Collapsed,
        };

        var applyNow = Row("立即生效");
        applyNow.Children.Add(Small("以管理员身份重启", () =>
        {
            if (_host.RestartElevated())
            {
                // 本进程即将退出，由提权那个自己接着跑。
                return;
            }

            elevationNote.Text = "已取消。这一次仍以普通权限运行；下次启动会再试一次。";
            elevationNote.Visibility = Visibility.Visible;
        }));
        permissions.Children.Add(applyNow);

        permissions.Children.Add(Hint("勾选后，启动时会以管理员身份重新启动自己（弹一次 UAC）。"));
        permissions.Children.Add(Hint("用来盖住以管理员身份运行的程序——比如提权运行的游戏：权限比它低时，阅读页唤出来也会被压在它下面、抢不到前台，看起来就是「双击唤出失效」。平时不需要开。"));
        permissions.Children.Add(elevationNote);
        page.Children.Add(Card(permissions));

        var misc = Group("其他");
        var row = Row("操作引导");
        row.Children.Add(Small("重新查看", () =>
        {
            _host.CloseManage();
            _host.ReplayOnboarding();
            _host.Summon(alsoReading: true);
        }));
        misc.Children.Add(row);
        misc.Children.Add(Hint($"配置文件：{_host.ConfigPath}"));
        misc.Children.Add(Hint($"阅读记录：{_host.ProgressPath}"));
        page.Children.Add(Card(misc));

        return page;
    }

    // ---- 目录规则 ----

    /// <summary>
    /// 本地 txt 的拆章规则。单独一页——它只对本地 txt 有意义，摆在「常规」里既容易被淹没，
    /// 也让常规页越堆越长。
    /// </summary>
    private StackPanel BuildTocRulePage()
    {
        var page = Page();

        var rules = Group("内置规则（本地 txt）");
        rules.Children.Add(Hint("自动挑选只会从「已启用」的规则里挑。停用一条就等于把它从候选池里拿掉——某条规则老是误判时，这是最直接的补救。"));
        rules.Children.Add(Hint("只对本地 txt 有效：epub 的目录来自它自己的 nav/ncx，web 书的目录由服务端给，两者都不经过规则。"));

        foreach (var rule in TxtTocRuleSet.BuiltInRules.Where(r => r.HasPattern))
        {
            var check = new CheckBox();

            // 规则名和它的示例是一件事：示例紧贴自己的名字，整条规则之间才留距离。
            // 量过（把这两块照原样搭出来，读真实排版后的 y 偏移）：名字文字到示例 10.4px，
            // 示例到下一条的名字 22.4px，比值 2.15；原来这两头是 14.4 对 6.4——正好反着，
            // 所以示例看上去像下一条规则的。
            var entry = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            entry.Children.Add(CheckRow(
                rule.Name,
                check,
                () => _host.IsTocRuleEnabled(rule.Id),
                value => _ = _host.SetTocRuleEnabledAsync(rule.Id, value),
                RuleLabelWidth));

            if (rule.Example is { Length: > 0 } example)
            {
                entry.Children.Add(Example(example));
            }

            rules.Children.Add(entry);
        }

        page.Children.Add(Card(rules));

        var fallback = Group("固定长度切分");
        fallback.Children.Add(Hint(
            $"一条规则都没匹配上时（或手挑的那条切不出章节），按固定长度切成「第 N 节」。每节多少字符（默认 {TxtChapterSplitter.DefaultMaxChars}）："));
        fallback.Children.Add(NumberRow(
            "每节字符数",
            _fallbackChunkBox,
            TxtChapterSplitter.MinChunkChars,
            TxtChapterSplitter.MaxChunkChars,
            value => _ = _host.SetFallbackChunkCharsAsync((int)value)));

        page.Children.Add(Card(fallback));

        return page;
    }

    // ---- 同步 ----

    /// <summary>
    /// 同步页：五个时机的动作与节流设置，以及两个时间间隔。
    /// </summary>
    private StackPanel BuildSyncPage()
    {
        var page = Page();

        var timings = Group("同步时机");
        timings.Children.Add(Hint("每次自动同步至多产生一个请求：连续触发由节流窗与「上次请求未返回」两处过滤。"));

        timings.Children.Add(ActionRow("唤出阅读页", _syncSummon, _syncThrottleSummon,
            () => _host.Behavior.Sync.OnSummon,
            value => MutateSync(s => s with { OnSummon = value }),
            value => MutateSync(s => s with { ThrottleOnSummon = value })));
        timings.Children.Add(ActionRow("隐藏阅读页", _syncHide, _syncThrottleHide,
            () => _host.Behavior.Sync.OnHide,
            value => MutateSync(s => s with { OnHide = value }),
            value => MutateSync(s => s with { ThrottleOnHide = value })));
        timings.Children.Add(ActionRow("翻页", _syncPageTurn, _syncThrottlePageTurn,
            () => _host.Behavior.Sync.OnPageTurn,
            value => MutateSync(s => s with { OnPageTurn = value }),
            value => MutateSync(s => s with { ThrottleOnPageTurn = value })));
        timings.Children.Add(ActionRow("固定间隔", _syncInterval, _syncThrottleInterval,
            () => _host.Behavior.Sync.OnInterval,
            value => MutateSync(s => s with { OnInterval = value }),
            value => MutateSync(s => s with { ThrottleOnInterval = value })));

        timings.Children.Add(ActionRow("退出程序", _syncExit, _syncThrottleExit,
            () => _host.Behavior.Sync.OnExit,
            value => MutateSync(s => s with { OnExit = value }),
            value => MutateSync(s => s with { ThrottleOnExit = value })));

        timings.Children.Add(new Border { Height = 8 });
        timings.Children.Add(Hint("强制上传：将本机位置发送到服务端，以本机覆盖服务端。"));
        timings.Children.Add(Hint("强制拉取：跳转到服务端记录的位置，覆盖本机位置；需先读取服务端书架，开销高于上传。"));
        timings.Children.Add(Hint("比较时间：采用两端中写入较晚的一份，即服务端较新时拉取、否则上传；判据与打开书籍时相同。"));
        timings.Children.Add(Hint("不操作：该时机不同步，位置仅写入本机。"));
        timings.Children.Add(Hint("「退出程序」：退出程序时，先隐藏窗口，在后台完成指定同步操作后（最多等待10秒），才退出程序。"));
        timings.Children.Add(Hint("「更换服务端地址」：更换服务端地址时，与旧地址比较一次进度时间（若旧地址已无法连接，则丢失进度），同时从新地址拉取进度。换完地址一律退回书架：会话放掉、阅读窗收起，等你在书架上重新挑一本（手里那本是本地书则不受影响）。"));
        timings.Children.Add(Hint("换地址之后总会探活一次——它只说明服务端好不好，与进度往哪边走无关。"));
        page.Children.Add(Card(timings));

        var cadence = Group("时间间隔");
        cadence.Children.Add(NumberRow("固定间隔（秒）", _syncIntervalSeconds,
            1, SyncSettings.MaxSeconds,
            value => MutateSync(s => s with { IntervalSeconds = (int)value })));
        cadence.Children.Add(Hint("周期性检查一次位置，决定服务端进度最多滞后多久：被节流窗跳过的位置由它补发。"));

        cadence.Children.Add(NumberRow("节流窗（秒）", _syncThrottleSeconds,
            0, SyncSettings.MaxSeconds,
            value => MutateSync(s => s with { ThrottleSeconds = (int)value })));
        cadence.Children.Add(Hint("两次自动同步之间的最小间隔，0 表示不节流；只作用于上方开启「受节流」的时机。"));
        cadence.Children.Add(Hint("在翻页或固定间隔上选择拉取或比较时间，阅读位置会随服务端位置移动。"));
        page.Children.Add(Card(cadence));

        return page;
    }

    /// <summary>动作下拉框的选项。取值与 <see cref="SyncAction"/> 一一对应。</summary>
    private static readonly (SyncAction Action, string Label)[] SyncActions =
    [
        (SyncAction.None, "不操作"),
        (SyncAction.Push, "强制上传"),
        (SyncAction.Pull, "强制拉取"),
        (SyncAction.Compare, "比较时间"),
    ];

    /// <summary>节流开关上的文字。</summary>
    private const string ThrottleLabel = "受节流";

    private static void SelectSyncAction(ComboBox combo, SyncAction action)
    {
        var index = Array.FindIndex(SyncActions, entry => entry.Action == action);
        combo.SelectedIndex = index < 0 ? 0 : index;
    }

    private void MutateSync(Func<SyncSettings, SyncSettings> change) =>
        _host.UpdateBehavior(_host.Behavior with { Sync = change(_host.Behavior.Sync) });

    /// <summary>一行同步设置：标签、动作下拉框、是否受节流窗约束。</summary>
    private UIElement ActionRow(
        string label,
        ComboBox combo,
        CheckBox throttle,
        Func<SyncAction> readAction,
        Action<SyncAction> applyAction,
        Action<bool> applyThrottle,
        double labelWidth = LabelWidth)
    {
        combo.Width = 140;
        combo.ItemsSource = SyncActions.Select(entry => entry.Label).ToList();
        SelectSyncAction(combo, readAction());

        throttle.Content = ThrottleLabel;
        throttle.VerticalAlignment = VerticalAlignment.Center;
        throttle.Margin = new Thickness(12, 0, 0, 0);

        combo.SelectionChanged += (_, _) =>
        {
            if (!_suppress && combo.SelectedIndex >= 0)
            {
                applyAction(SyncActions[combo.SelectedIndex].Action);
            }
        };

        throttle.Checked += (_, _) =>
        {
            if (!_suppress)
            {
                applyThrottle(true);
            }
        };
        throttle.Unchecked += (_, _) =>
        {
            if (!_suppress)
            {
                applyThrottle(false);
            }
        };
        var row = Row(label, labelWidth);
        row.Children.Add(combo);
        row.Children.Add(throttle);
        return row;
    }

    // ---- 外观 ----

    private StackPanel BuildAppearancePage()
    {
        var page = Page();

        var profiles = Group("配色方案");
        _profiles.Width = 180;
        _profiles.SelectionChanged += (_, _) =>
        {
            if (_suppress || _profiles.SelectedItem is not string name || name == _host.Profile.Name)
            {
                return;
            }

            _host.SelectProfile(name);
            Reload();
        };

        var profileRow = Row("当前方案");
        profileRow.Children.Add(_profiles);

        profileRow.Children.Add(Small("重命名", () =>
        {
            var name = PromptWindow.Ask(Window.GetWindow(this)!, "重命名配置", _host.Profile.Name);
            if (name is null || name == _host.Profile.Name)
            {
                return;
            }

            // 撞名就顺延一个，不覆盖别人的方案。
            MutateProfile(p => p with { Name = UniqueName(name) }, rename: true);
        }));
        profileRow.Children.Add(Small("新建", () =>
        {
            var name = PromptWindow.Ask(Window.GetWindow(this)!, "新建配置", UniqueName("新配置"));
            if (name is null)
            {
                return;
            }

            // 新建是添一条，旧的留着。
            MutateProfile(p => p with { Name = UniqueName(name) }, rename: false);
        }));
        profileRow.Children.Add(Small("复制", () => MutateProfile(p => p with { Name = UniqueName(p.Name + " 副本") }, false)));
        profileRow.Children.Add(Small("删除", () =>
        {
            _host.RemoveProfile(_host.Profile.Name);
            Reload();
        }));
        profiles.Children.Add(profileRow);
        // 阅读窗作为"窗口"怎么表现：会不会自己消失、会不会被别的窗口盖住。
        // 这两条是一类问题，放同一张卡片、放在最上面——调外观时要一边改一边看。
        var preview = Group("阅读窗行为");

        // 两条用同一副骨架：左边标签列、右边控件、各自带说明。
        // 原来一个是按钮（标签写在按钮里）、一个是复选框（标签在左列），
        // 左边对齐右边不齐，控件类型还不同，挨在一起就显乱。
        // 也不用在这里 Reload：CheckRow 自己负责初始化勾选状态。
        preview.Children.Add(CheckRow("窗口置顶", _alwaysOnTop,
            () => _host.Behavior.AlwaysOnTop,
            value => _host.SetAlwaysOnTop(value)));
        preview.Children.Add(Hint("阅读窗压在其他窗口上面。关闭后会被别的窗口盖住（唤起时也不再强制置顶）。"));

        preview.Children.Add(new Border { Height = 8 });

        preview.Children.Add(CheckRow("常显阅读页", _keepVisible,
            () => _host.Behavior.KeepReadingVisible,
            value => _host.SetKeepReadingVisible(value)));
        preview.Children.Add(Hint("不随鼠标移开而隐藏，便于边改外观配置，边查看结果。"));
        page.Children.Add(Card(preview));

        page.Children.Add(Card(profiles));

        var colors = Group("颜色");
        colors.Children.Add(ColorRow("背景色", _backgroundSwatch, _backgroundBox,
            hex => MutateProfile(p => p with { Background = hex }, false)));
        colors.Children.Add(ColorRow("文字颜色", _foregroundSwatch, _foregroundBox,
            hex => MutateProfile(p => p with { Foreground = hex }, false)));
        page.Children.Add(Card(colors));

        var typography = Group("排版");

        // 段首缩进属于排版，放在这张卡片最上面——它管的是"每段怎么起头"，
        // 比字体字号更靠前。
        typography.Children.Add(CheckRow("去掉段首全角空格", _stripIndent,
            () => _host.Behavior.StripParagraphIndent,
            value =>
            {
                _host.UpdateBehavior(_host.Behavior with { StripParagraphIndent = value });
                _host.Relayout();
            }));
        _fontFamily.Width = 220;
        _fontFamily.ItemsSource = new[]
        {
            "Microsoft YaHei UI", "微软雅黑", "宋体", "SimSun", "等线", "楷体", "Consolas", "Segoe UI",
        };
        _fontFamily.SelectionChanged += (_, _) =>
        {
            if (!_suppress && _fontFamily.SelectedItem is string name)
            {
                MutateProfile(p => p with { FontFamily = name }, false);
            }
        };
        typography.Children.Add(Wrap("字体", _fontFamily));
        typography.Children.Add(NumberRow("字号", _fontSizeBox, 6, 200,
            value => MutateProfile(p => p with { FontSize = value }, false)));

        typography.Children.Add(NumberRow("行距", _lineSpacingBox, 1, 3,
            value => MutateProfile(p => p with { LineSpacing = value }, false)));
        typography.Children.Add(NumberRow("段间距", _paragraphSpacingBox, 0, 3,
            value => MutateProfile(p => p with { ParagraphSpacing = value }, false)));
        typography.Children.Add(NumberRow("字距", _letterSpacingBox, -5, 20,
            value => MutateProfile(p => p with { LetterSpacing = value }, false)));

        // 标题一组放一起，正文一组放一起；两组之间留一点空。
        typography.Children.Add(new Border { Height = 8 });
        typography.Children.Add(NumberRow("标题字号", _headingFontSizeBox, 6, 200,
            value => MutateProfile(p => p with { HeadingFontSize = value }, false)));
        typography.Children.Add(CheckRow("标题加粗", _headingBold,
            () => _host.Profile.HeadingBold,
            value => MutateProfile(p => p with { HeadingBold = value }, false)));
        _headingAlign.Width = 160;
        _headingAlign.ItemsSource = new[] { "左对齐", "居中" };
        _headingAlign.SelectionChanged += (_, _) =>
        {
            if (_suppress || _headingAlign.SelectedIndex < 0)
            {
                return;
            }

            MutateProfile(
                p => p with
                {
                    HeadingAlignment = _headingAlign.SelectedIndex == 0
                        ? HeadingAlignmentMode.Left
                        : HeadingAlignmentMode.Center,
                },
                false);
        };
        typography.Children.Add(Wrap("标题对齐", _headingAlign));

        typography.Children.Add(new Border { Height = 8 });

        typography.Children.Add(NumberRow("左边距", _marginLeft, 0, 120, value => MutateProfile(p => p with { Margins = p.Margins with { Left = value } }, false)));
        typography.Children.Add(NumberRow("上边距", _marginTop, 0, 120, value => MutateProfile(p => p with { Margins = p.Margins with { Top = value } }, false)));
        typography.Children.Add(NumberRow("右边距", _marginRight, 0, 120, value => MutateProfile(p => p with { Margins = p.Margins with { Right = value } }, false)));
        typography.Children.Add(NumberRow("下边距", _marginBottom, 0, 120, value => MutateProfile(p => p with { Margins = p.Margins with { Bottom = value } }, false)));
        typography.Children.Add(Hint("这组是正文区的四边距：上边距对窗口上沿，下边距对页脚上沿。"));
        page.Children.Add(Card(typography));

        var footer = Group("页脚");
        footer.Children.Add(CheckRow("显示页脚", _footerVisible,
            () => _host.Profile.Footer.Show,
            value => MutateProfile(p => p with { Footer = p.Footer with { Show = value } }, false)));
        footer.Children.Add(CheckRow("显示本章进度", _footerChapter,
            () => _host.Profile.Footer.ShowChapterProgress,
            value => MutateProfile(p => p with { Footer = p.Footer with { ShowChapterProgress = value } }, false)));
        footer.Children.Add(CheckRow("显示全书进度", _footerBook,
            () => _host.Profile.Footer.ShowBookProgress,
            value => MutateProfile(p => p with { Footer = p.Footer with { ShowBookProgress = value } }, false)));
        // 原来是个复选框"本章用百分比"，还得配一句"关掉则显示页码"才说得清。
        // 换成下拉框：两个选项都是正向表述，不用靠否定来解释。
        _footerProgress.Width = 160;
        _footerProgress.ItemsSource = new[] { "百分比", "页码" };
        _footerProgress.SelectionChanged += (_, _) =>
        {
            if (_suppress || _footerProgress.SelectedIndex < 0)
            {
                return;
            }

            MutateProfile(
                p => p with { Footer = p.Footer with { ChapterProgressAsPercent = _footerProgress.SelectedIndex == 0 } },
                false);
        };
        footer.Children.Add(Wrap("章节进度显示", _footerProgress));
        footer.Children.Add(NumberRow("左边距", _footerMarginLeft, 0, 120,
            value => MutateProfile(p => p with { FooterMargins = p.FooterMargins with { Left = value } }, false)));
        footer.Children.Add(NumberRow("上边距", _footerMarginTop, 0, 120,
            value => MutateProfile(p => p with { FooterMargins = p.FooterMargins with { Top = value } }, false)));
        footer.Children.Add(NumberRow("右边距", _footerMarginRight, 0, 120,
            value => MutateProfile(p => p with { FooterMargins = p.FooterMargins with { Right = value } }, false)));
        footer.Children.Add(NumberRow("下边距", _footerMarginBottom, 0, 120,
            value => MutateProfile(p => p with { FooterMargins = p.FooterMargins with { Bottom = value } }, false)));
        footer.Children.Add(Hint("页脚常显于阅读页底部；整行可关。上边距是它与正文之间的距离，下边距是它与窗口下沿之间的距离；与正文的下边距会叠加。"));
        page.Children.Add(Card(footer));

        return page;
    }

    private void MutateProfile(Func<AppearanceProfile, AppearanceProfile> change, bool rename)
    {
        // 旧名字必须在更新之前记下来：AddOrReplaceProfile 之后 _host.Profile 已经是新的了，
        // 拿它去比一定相等，于是永远删不到旧条目——改名会留下一份多余的。
        var previousName = _host.Profile.Name;
        var updated = change(_host.Profile);
        _host.AddOrReplaceProfile(updated, makeCurrent: true);

        if (rename && !string.Equals(previousName, updated.Name, StringComparison.Ordinal))
        {
            _host.RemoveProfile(previousName);
        }

        Reload();
    }

    private string UniqueName(string seed)
    {
        var name = seed;
        var index = 2;
        while (_host.Config.Profiles.Any(p => p.Name == name))
        {
            name = $"{seed} {index++}";
        }

        return name;
    }

    // ---- 快捷键 ----

    private StackPanel BuildHotkeyPage()
    {
        var page = Page();
        var group = Group("快捷键");

        group.Children.Add(HotkeyRow(HotkeyAction.MasterSwitch, value => _host.Behavior with { MasterSwitchHotkey = value }));
        group.Children.Add(HotkeyRow(HotkeyAction.ManageWindow, value => _host.Behavior with { ManageWindowHotkey = value }));
        group.Children.Add(HotkeyRow(HotkeyAction.Menu, value => _host.Behavior with { MenuHotkey = value }));
        group.Children.Add(HotkeyRow(HotkeyAction.PreviousPage, value => _host.Behavior with { PreviousPageHotkey = value }));
        group.Children.Add(HotkeyRow(HotkeyAction.NextPage, value => _host.Behavior with { NextPageHotkey = value }));
        group.Children.Add(HotkeyRow(HotkeyAction.PreviousChapter, value => _host.Behavior with { PreviousChapterHotkey = value }));
        group.Children.Add(HotkeyRow(HotkeyAction.NextChapter, value => _host.Behavior with { NextChapterHotkey = value }));

        group.Children.Add(Hint("点击后按下要用的键，Esc 取消。录入期间全局快捷键暂停响应。"));
        // 「管理窗」和翻页那几个不是一类：它跟总开关一样随时注册着。
        group.Children.Add(Hint("总开关与管理窗常驻，不看阅读页在不在：「管理窗」不在任务栏，被盖住或最小化了就靠它找回；总开关关闭时，其余快捷键全部失效。阅读页菜单与翻页翻章只在阅读页显示着的时候才占按键，阅读页一藏就把按键还给系统，所以默认给的都是裸键。"));
        _hotkeyStatus.Foreground = _warning;
        _hotkeyStatus.TextWrapping = TextWrapping.Wrap;
        group.Children.Add(_hotkeyStatus);
        page.Children.Add(Card(group));
        return page;
    }

    private UIElement HotkeyRow(HotkeyAction action, Func<string, BehaviorConfig> change)
    {
        var box = new HotkeyBox
        {
            CapturingForeground = _warning,
            CaptureStarted = () => _host.SetHotkeysSuspended(true),
            CaptureFinished = () => _host.SetHotkeysSuspended(false),
            GestureCaptured = text =>
            {
                _host.UpdateBehavior(change(text));
                _host.Hotkeys?.Apply(_host.Behavior);
                Reload();
            },
        };

        _hotkeyBoxes[action] = box;
        return Wrap(HotkeyManager.Label(action), box);
    }


    // ---- 小控件 ----

    private readonly CheckBox _wheelTurns = new();

    private readonly CheckBox _stripIndent = new();
    private readonly CheckBox _alwaysOnTop = new();

    /// <summary>把一组设置包成一张圆角卡片：分组更清楚，也更像现代设置页。</summary>
    private Border Card(StackPanel body)
    {
        body.Margin = new Thickness(0);
        return new Border
        {
            Background = _surface,
            BorderBrush = _border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 14),
            Margin = new Thickness(0, 0, 0, 12),
            Child = body,
        };
    }

    private StackPanel Group(string title)
    {
        var panel = new StackPanel { Margin = new Thickness(0) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = _strong,
            FontSize = 14,
            // SemiBold 而不是 Bold：卡片标题只要"比正文重一点"就够区分了，
            // Bold 在这个字号下显得笨重，也压过卡片里的输入框。
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        });
        return panel;
    }

    private TextBlock Hint(string text) => new()
    {
        Text = text,
        Foreground = Dim,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0),
    };

    /// <summary>
    /// 规则名底下那行示例。它不是一条独立的提示，而是那条规则的一部分——所以它紧贴自己的名字
    /// （上面的距离全靠上面那行的 4px，自己不再加），缩进到名字文字下面，
    /// 而它与下一条规则之间的距离交给外面那一块。
    /// </summary>
    private TextBlock Example(string example) => new()
    {
        Text = $"例：{example.Replace("\n", " / ")}",
        Foreground = Dim,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(16, 0, 0, 0),
    };

    private StackPanel Row(string label, double labelWidth = LabelWidth)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 4),
        };
        row.Children.Add(Label(label, labelWidth));
        return row;
    }

    /// <summary>一行里那个固定的标签列多宽。给窄了，文字会溢到右边压在控件底下。</summary>
    private const double LabelWidth = 130;

    /// <summary>
    /// 目录规则那页的标签列。规则名最长的到 227px（「Chapter/Section/Part/Episode 序号 标题」），
    /// 比默认那列宽得多——那一页原来就是被这一点弄坏的：文字溢出去，画到了右边的胶囊开关底下。
    /// 这个数是量出来的，不是估的（26 条里只有 3 条超过 130）。
    /// </summary>
    private const double RuleLabelWidth = 250;

    private TextBlock Label(string text, double width = LabelWidth) => new()
    {
        Text = text,
        Foreground = Text,
        Width = width,
        // 万一某个名字比这一列还宽（把系统字号调大了也算），宁可换行，也不溢出去压在控件上——
        // 那样看上去就像左边那截文字「被开关截断了」。
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private StackPanel Wrap(string label, UIElement control)
    {
        var row = Row(label);
        row.Children.Add(control);
        return row;
    }

    private Button Small(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(4, 0, 0, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    private UIElement ColorRow(string label, Button swatch, TextBox box, Action<string> apply)
    {
        var row = Row(label);
        swatch.Width = 40;
        swatch.Height = 20;

        // 给色块描一圈。这里原来是 BorderThickness = 0：背景色一选成白色，
        // 色块就和白卡片完全融为一体，看不出哪儿是可点的色块。
        // 用中间调的灰（DimText）而不是主题描边色：白底和黑底上都得看得见。
        swatch.BorderThickness = new Thickness(1);
        swatch.BorderBrush = _palette.DimText;
        swatch.Margin = new Thickness(0, 0, 6, 0);

        // 原来旁边有个"取色器"按钮，和色块点的是同一件事。按钮去掉后，
        // "点它能取色"这个信息改由提示承担。
        swatch.ToolTip = "点击进入取色器";
        swatch.Cursor = Cursors.Hand;
        row.Children.Add(swatch);

        box.Width = 120;

        void Commit()
        {
            if (!_suppress)
            {
                apply(box.Text.Trim());
            }
        }

        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
            }
        };

        void Pick()
        {
            _host.BeginColorPick(color =>
            {
                var hex = ScreenColor.ToHex(color);
                box.Text = hex;
                PaintSwatch(swatch, hex);
                apply(hex);
            });
        }

        row.Children.Add(box);
        swatch.Click += (_, _) => Pick();

        return row;
    }

    private UIElement NumberRow(string label, TextBox box, double min, double max, Action<double> apply)
    {
        box.Width = 80;

        void Commit()
        {
            if (_suppress)
            {
                return;
            }

            if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                Reload();
                return;
            }

            var clamped = Math.Clamp(value, min, max);
            box.Text = clamped.ToString(CultureInfo.InvariantCulture);
            apply(clamped);
        }

        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
            }
        };

        var row = Row(label);
        row.Children.Add(box);
        row.Children.Add(new TextBlock
        {
            Text = $"（{min}–{max}）",
            Foreground = Dim,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        });
        return row;
    }

    private UIElement CheckRow(
        string label,
        CheckBox check,
        Func<bool> read,
        Action<bool> apply,
        double labelWidth = LabelWidth)
    {
        check.IsChecked = read();
        check.VerticalContentAlignment = VerticalAlignment.Center;
        check.Checked += (_, _) =>
        {
            if (!_suppress)
            {
                apply(true);
            }
        };
        check.Unchecked += (_, _) =>
        {
            if (!_suppress)
            {
                apply(false);
            }
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(Label(label, labelWidth));
        row.Children.Add(check);
        return row;
    }

    private static void PaintSwatch(Button swatch, string hex) =>
        swatch.Background = new SolidColorBrush(ScreenColor.FromHex(hex, Colors.Black));
}
