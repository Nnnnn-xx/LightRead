using System.Text.Json;
using System.Text.Json.Serialization;
using LightRead.Core.Library;
using LightRead.Core.Progress;

namespace LightRead.Core.Config;

/// <summary>页脚显示内容。</summary>
public sealed record FooterOptions
{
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

/// <summary>全局唯一一份的行为配置。</summary>
public sealed record BehaviorConfig
{
    /// <summary>默认留空：地址是装这台机器的人自己填的，不该由程序替他决定。</summary>
    public string ServerAddress { get; init; } = string.Empty;

    public string MasterSwitchHotkey { get; init; } = "Alt+H";

    /// <summary>
    /// 唤起管理窗。跟总开关一样始终注册着，不看阅读窗可不可见——管理窗既不进任务栏
    /// 也不进 Alt+Tab，被最小化或被别的窗口盖住之后，这条是最快的找回方式。
    /// 总开关关闭时它同样失效。
    /// </summary>
    public string ManageWindowHotkey { get; init; } = "Alt+M";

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

    public bool HasSeenOnboarding { get; init; }

    public string? LastBookUrl { get; init; }

    /// <summary>按书籍地址记的阅读锚点。</summary>
    public Dictionary<string, ReadingAnchor> Positions { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 上面每个锚点是什么时候写的（Unix 毫秒），键与 <see cref="Positions"/> 一致。
    ///
    /// 单独一份而不是并进锚点里，是为了让旧 config.json 直接可用：旧文件没有这一份，
    /// 那些位置就是「时间未知」——时间未知一律让服务端那份赢（见 ReadingPositionRestore）。
    /// </summary>
    public Dictionary<string, long> PositionTimes { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 按书籍地址记的目录规则指定（规则号）。没记就是「交回自动挑选」——
    /// 和 <see cref="Positions"/> 一样按书籍地址索引，本地书用它的合成标识当键。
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
