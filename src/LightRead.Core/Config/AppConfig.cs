using System.Text.Json;
using System.Text.Json.Serialization;
using LightRead.Core.Library;

namespace LightRead.Core.Config;

/// <summary>页脚：是否显示，以及显示哪些内容。</summary>
public sealed record FooterOptions
{
    /// <summary>是否显示页脚。关掉之后正文区一直用到窗口下沿。</summary>
    public bool Show { get; init; } = true;

    public bool ShowChapterProgress { get; init; } = true;

    /// <summary>本章进度按百分比显示；关掉就按页码显示（"3/12"）。</summary>
    public bool ChapterProgressAsPercent { get; init; }

    public bool ShowBookProgress { get; init; } = true;
}

/// <summary>一套外观配置。外观类的项都随配置走，行为类的项全局唯一。</summary>
public sealed record AppearanceProfile
{
    public string Name { get; init; } = "默认";

    public string Background { get; init; } = "#FFFFFFFF";

    public string Foreground { get; init; } = "#FF000000";

    public string FontFamily { get; init; } = "Microsoft YaHei UI";

    public double FontSize { get; init; } = 16;

    /// <summary>
    /// 章节标题的字号。与正文字号独立——它同时决定标题占几行，
    /// 而那又决定章节第一页能装多少正文。默认与正文同号。
    /// </summary>
    public double HeadingFontSize { get; init; } = 16;

    /// <summary>章节标题的水平对齐。默认居中——靠位置与正文区分。</summary>
    public HeadingAlignmentMode HeadingAlignment { get; init; } = HeadingAlignmentMode.Center;

    /// <summary>章节标题是否加粗。默认不加粗。</summary>
    public bool HeadingBold { get; init; }

    /// <summary>行距倍数。</summary>
    public double LineSpacing { get; init; } = 1.5;

    /// <summary>
/// 段间距，单位是【行高】的倍数：0.5 表示段落之间空半行。
/// 与行距同为倍数，于是改字号时两者一起等比，不用分别重调。
/// </summary>
    public double ParagraphSpacing { get; init; }

    /// <summary>字距，单位与字号一致。</summary>
    public double LetterSpacing { get; init; }

    /// <summary>
    /// 页面四周留白（左、上、右、下）。
    /// 值直接当作像素用（ReadingWindow 把它接到 _pageHost.Margin 上，不再乘字号）——
    /// 所以 5 就是 5，不是 5 个字高。
    /// 默认只有下边距留 5：正文贴着上/左/右三边，底下留一点，免得最后一行
    /// 正好压在页脚上。
    /// 名字是 Margins 而不是 Margin：早期版本用的是单个数字 Margin，
    /// 换个名字它就成了"未知字段"被 JSON 忽略，旧配置照常加载、其余设置不会丢，
    /// 只有页边距回到默认（本来也得重设）。
    /// </summary>
    public PageMargins Margins { get; init; } = new(0, 0, 0, 5);

    /// <summary>
    /// 页脚自身的四周留白。与 <see cref="Margins"/>（正文区四边）相互独立：
    /// 正文区那组决定正文离窗口和页脚多远，这一组决定页脚离窗口多远。
    /// 默认全 0：页脚就贴着窗口下沿，留白完全交给正文区那组去管。
    /// </summary>
    public PageMargins FooterMargins { get; init; } = PageMargins.Uniform(0);


    public FooterOptions Footer { get; init; } = new();
}

public sealed record WindowGeometry(double Width, double Height, double? Left, double? Top);

/// <summary>页面四周留白。上下左右要能分别调，所以单独成一个类型。</summary>
public readonly record struct PageMargins(double Left, double Top, double Right, double Bottom)
{
    public static PageMargins Uniform(double value) => new(value, value, value, value);
}


/// <summary>管理窗的配色。它是"正经干活"的地方，不参与阅读窗的伪装，所以不受外观配置影响。</summary>
/// <summary>章节标题的水平对齐。</summary>
public enum HeadingAlignmentMode
{
    /// <summary>与正文一样靠左。</summary>
    Left,

    /// <summary>居中。</summary>
    Center,
}

public enum ManageThemeMode
{
    FollowSystem,
    Light,
    Dark,
}

/// <summary>
/// 一个同步时机上执行的动作。五个时机各配置一个，见 <see cref="SyncSettings"/>。
/// </summary>
public enum SyncAction
{
    /// <summary>不同步。位置仅写入本机。</summary>
    None,

    /// <summary>上传：以本机位置覆盖服务端。唯一不读取服务端的动作。</summary>
    Push,

    /// <summary>拉取：跳转到服务端记录的位置，覆盖本机位置。</summary>
    Pull,

    /// <summary>
    /// 比较时间：采用两端中写入较晚的一份，即服务端较新时拉取，否则上传。
    /// 判据与打开书籍时相同（见 <see cref="LightRead.Core.Progress.ReadingPositionRestore"/>）。
    /// </summary>
    Compare,
}

/// <summary>
/// 一个自动同步的触发时机，与设置页「同步」一栏的五项一一对应。
///
/// 它放在 Core 而不是界面层：哪个时机读哪两项配置，是这份配置自身的知识，
/// 写在 <see cref="SyncSettings.For"/> 一处，并可由单元测试逐项断言。
/// </summary>
public enum SyncTrigger
{
    /// <summary>阅读页被唤起（双击召唤、从管理窗返回后重新显示）。</summary>
    Summoned,

    /// <summary>阅读页隐藏。</summary>
    Hidden,

    /// <summary>翻页，含翻章与跳章。</summary>
    PageTurn,

    /// <summary>固定间隔到点。</summary>
    Interval,

    /// <summary>退出程序。换服务端地址不在此列：那一刻的方向是固定的。</summary>
    Exit,
}

/// <summary>
/// 自动同步配置：五个时机分别执行什么动作、是否受节流窗约束，以及固定间隔与节流窗的长度。
/// 全局唯一，不随外观方案变化。
/// </summary>
public sealed record SyncSettings
{
    /// <summary>唤出阅读页。</summary>
    public SyncAction OnSummon { get; init; } = SyncAction.Compare;

    /// <summary>隐藏阅读页。与唤出同一方向：两端取较晚的一份。</summary>
    public SyncAction OnHide { get; init; } = SyncAction.Compare;

    /// <summary>翻页，含翻章与跳章。</summary>
    public SyncAction OnPageTurn { get; init; } = SyncAction.Push;

    /// <summary>固定间隔到点。</summary>
    public SyncAction OnInterval { get; init; } = SyncAction.Push;

    /// <summary>
    /// 退出程序。退出前执行一次，并等它落地之后才关（上限由界面层给出），四种动作与其余时机一致。
    /// <b>换服务端地址不读这一档</b>：那一刻的方向是固定的，不由配置决定。
    /// </summary>
    public SyncAction OnExit { get; init; } = SyncAction.Push;

    /// <summary>各时机是否受节流窗约束。固定间隔本身即周期，默认不受约束。</summary>
    public bool ThrottleOnSummon { get; init; } = true;

    public bool ThrottleOnHide { get; init; } = true;

    public bool ThrottleOnPageTurn { get; init; } = true;

    public bool ThrottleOnInterval { get; init; }

    /// <summary>退出与更换地址是一次性动作，默认不受节流窗约束。</summary>
    public bool ThrottleOnExit { get; init; }

    /// <summary>固定间隔的周期（秒）。决定服务端进度最多滞后多久。</summary>
    public int IntervalSeconds { get; init; } = 15;

    /// <summary>节流窗（秒）：两次自动同步之间的最小间隔，0 表示不节流。</summary>
    public int ThrottleSeconds { get; init; } = 15;

    /// <summary>间隔上限。下限见两个夹取方法：固定间隔不可为 0，节流可为 0。</summary>
    public const int MaxSeconds = 3600;

    public static int ClampInterval(int seconds) => Math.Clamp(seconds, 1, MaxSeconds);

    public static int ClampThrottle(int seconds) => Math.Clamp(seconds, 0, MaxSeconds);

    /// <summary>
    /// 这个时机执行什么动作、是否受节流窗约束。
    ///
    /// 五个时机与十项配置的对应关系仅此一处：两栏配置成对读出，分开写成两张 switch
    /// 就多一次写串的机会，而这里能由测试逐项断言（见 SyncSettingsTests）。
    /// 五个成员逐一写出（不靠 `_` 兜底），因此新增一个时机时这里必然出现在改动里；
    /// `_` 只接枚举被强转出来的界外值，接到「退出」那一档。
    /// </summary>
    public (SyncAction Action, bool Throttled) For(SyncTrigger trigger) => trigger switch
    {
        SyncTrigger.Summoned => (OnSummon, ThrottleOnSummon),
        SyncTrigger.Hidden => (OnHide, ThrottleOnHide),
        SyncTrigger.PageTurn => (OnPageTurn, ThrottleOnPageTurn),
        SyncTrigger.Interval => (OnInterval, ThrottleOnInterval),
        SyncTrigger.Exit => (OnExit, ThrottleOnExit),
        _ => (OnExit, ThrottleOnExit),
    };
}

/// <summary>全局唯一一份的行为配置。</summary>
public sealed record BehaviorConfig
{
    /// <summary>默认留空：地址是装这台机器的人自己填的，不该由程序替他决定。</summary>
    public string ServerAddress { get; init; } = string.Empty;

    /// <summary>自动同步：五个时机、动作与两个时间间隔。</summary>
    public SyncSettings Sync { get; init; } = new();

    public string MasterSwitchHotkey { get; init; } = "Alt+H";

    /// <summary>
    /// 唤起管理窗。跟总开关一样始终注册着，不看阅读窗可不可见——管理窗既不进任务栏
    /// 也不进 Alt+Tab，被最小化或被别的窗口盖住之后，这条是最快的找回方式。
    /// 总开关关闭时它同样失效。
    /// </summary>
    public string ManageWindowHotkey { get; init; } = "Alt+M";

    /// <summary>
    /// 阅读页菜单。与翻页翻章同档：只在阅读页显示着的时候注册，阅读页一藏就把按键还给系统。
    /// </summary>
    public string MenuHotkey { get; init; } = "M";

    /// <summary>
    /// 翻页与翻章。这四条只在阅读页显示着的时候才注册，所以裸方向键是安全的——
    /// 阅读页一藏起来，这几个键就还给系统了。默认给裸键是因为这是最顺手的按法；
    /// 想换成组合键随时可以在设置页里改。
    /// </summary>
    public string PreviousPageHotkey { get; init; } = "Left";

    public string NextPageHotkey { get; init; } = "Right";

    public string PreviousChapterHotkey { get; init; } = "Up";

    public string NextChapterHotkey { get; init; } = "Down";

    public bool WheelTurnsPages { get; init; } = true;

    /// <summary>把每段开头自带的两个全角空格去掉。</summary>
    public bool StripParagraphIndent { get; init; }

    public WindowGeometry ReadingWindow { get; init; } = new(420, 320, null, null);

    public WindowGeometry ManageWindow { get; init; } = new(920, 660, null, null);

    /// <summary>管理窗配色，默认跟随系统。</summary>
    public ManageThemeMode ManageTheme { get; init; } = ManageThemeMode.FollowSystem;

    /// <summary>
    /// 常显阅读页：开着就一直挂着，不随鼠标移开而隐藏——调外观时用它一边改一边看实际效果。
    /// 默认关闭。注意它的作用范围不止「管理窗开着」那一种场景：整条自动隐藏都会被它挂起。
    /// </summary>
    public bool KeepReadingVisible { get; init; }

    /// <summary>阅读窗是否置顶。默认开——它本来就要压在其他窗口上面才藏得住。</summary>
    public bool AlwaysOnTop { get; init; } = true;

    /// <summary>
    /// 启动时以管理员身份重新启动自己。默认关。
    ///
    /// 它要解决的不是「权限不够」，而是「和提权的程序不平级」：以管理员身份运行的程序（很多游戏）
    /// 占着前台时，完整性级别更低的进程抢不到前台（UIPI 会挡下），阅读窗唤出来也会被压在它下面
    /// ——表现就是「双击唤出没反应，退出那个程序又好了」。开着的话每次启动都会弹一次 UAC，
    /// 所以由用户自己决定，不默认打开。
    /// </summary>
    public bool RunAsAdministrator { get; init; }

    public bool HasSeenOnboarding { get; init; }

    /// <summary>
    /// 按书籍地址记的目录规则指定（规则号）。没记就是「交回自动挑选」——
    /// 和阅读记录里的 positions 一样按书籍地址索引，本地书用它的合成标识当键。
    /// </summary>
    public Dictionary<string, long> TocRuleChoices { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 内置目录规则的启停覆盖（规则号 → 是否启用）。没记的规则用出厂状态。
    /// </summary>
    public Dictionary<long, bool> TocRuleEnableOverrides { get; init; } = [];

    /// <summary>
    /// 一条目录规则都没匹配上时，兜底切分每节多少<b>字符</b>（不是字节——按字节切会让同一本书
    /// 因编码不同而切出相差约 1.5 倍的块）。全局设置，不做每本覆盖。
    /// </summary>
    public int FallbackChunkChars { get; init; } = TxtChapterSplitter.DefaultMaxChars;
}

public sealed record AppConfig
{
    public List<AppearanceProfile> Profiles { get; init; } = [new AppearanceProfile()];

    public string CurrentProfileName { get; init; } = "默认";

    public BehaviorConfig Behavior { get; init; } = new();

    public AppearanceProfile CurrentProfile =>
        Profiles.FirstOrDefault(p => p.Name == CurrentProfileName) ?? Profiles[0];

    public AppConfig WithCurrentProfile(AppearanceProfile profile)
    {
        var index = Profiles.FindIndex(p => p.Name == profile.Name);
        var profiles = new List<AppearanceProfile>(Profiles);
        if (index >= 0)
        {
            profiles[index] = profile;
        }
        else
        {
            profiles.Add(profile);
        }

        return this with { Profiles = profiles };
    }

    public AppConfig WithBehavior(BehaviorConfig behavior) => this with { Behavior = behavior };
}
