using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LightRead.App.Views;

/// <summary>
/// 快捷键录入控件：点一下进入"请按下快捷键"，按什么记什么，Esc 取消。
///
/// 两条纪律：
/// 1. 仅支持组合键：必须带 Ctrl / Alt / Shift / Win。全局快捷键是独占的，裸键会吞掉那个键。
/// 2. 捕获期间要把所有全局热键摘掉（由调用方通过 <see cref="CaptureStarted"/> 处理），
///    否则你按到已经设过的组合，那个功能会真的被触发一次——总开关一按下去窗口就没了。
/// </summary>
internal sealed class HotkeyBox : Button
{
    private bool _capturing;
    private Window? _captureWindow;
    private string _gesture = string.Empty;

    public HotkeyBox()
    {
        // WPF 的隐式样式只按"精确类型"匹配：TargetType="Button" 的定义不会落到 Button 的子类上，
        // 所以这个控件一直用着系统默认按钮样式——浅底黑字，深色模式下就是一个白框。
        // 显式把 Style 指到 Button 的那个隐式样式上，它才会跟着主题走。
        SetResourceReference(StyleProperty, typeof(Button));

        Focusable = true;
        MinWidth = 210;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        Click += (_, _) => StartCapture();
        LostKeyboardFocus += (_, _) =>
        {
            if (_capturing)
            {
                EndCapture();
            }
        };

        UpdateDisplay();
    }

    /// <summary>捕获开始时触发（调用方应当先把全局热键摘掉）。</summary>
    public Action? CaptureStarted { get; set; }

    /// <summary>捕获结束（成功或取消）时触发，之后应当把全局热键装回去。</summary>
    public Action? CaptureFinished { get; set; }

    /// <summary>捕获成功后把组合交出去。</summary>
    public Action<string>? GestureCaptured { get; set; }

    /// <summary>捕获中用来提示的颜色。</summary>
    public Brush? CapturingForeground { get; set; }

    public string Gesture
    {
        get => _gesture;
        set
        {
            _gesture = value ?? string.Empty;
            if (!_capturing)
            {
                UpdateDisplay();
            }
        }
    }

    /// <summary>进入捕获状态。点击录入框会走这里；也可以从别处调起（例如以后加个"改快捷键"的入口）。</summary>
    public void StartCapture()
    {
        if (_capturing)
        {
            return;
        }

        _capturing = true;

        // 捕获挂在<b>窗口</b>上而不是这个按钮上：这样只要管理窗是活动窗口，
        // 按什么键都收得到，不依赖"按钮确实拿到了键盘焦点"这件容易失手的事。
        _captureWindow = Window.GetWindow(this);
        if (_captureWindow is not null)
        {
            _captureWindow.PreviewKeyDown += OnWindowPreviewKeyDown;
        }
        else
        {
            PreviewKeyDown += OnPreviewKeyDown;
        }

        CaptureStarted?.Invoke();
        Focus();
        UpdateDisplay();
    }

    private void EndCapture()
    {
        if (_captureWindow is not null)
        {
            _captureWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
            _captureWindow = null;
        }
        else
        {
            PreviewKeyDown -= OnPreviewKeyDown;
        }

        _capturing = false;
        CaptureFinished?.Invoke();
        UpdateDisplay();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e) => HandleKey(e);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e) => HandleKey(e);

    private void HandleKey(KeyEventArgs e)
    {
        if (!_capturing)
        {
            return;
        }

        // 捕获期间不让 Esc/Enter/Space 之类的默认行为漏出去。
        e.Handled = true;

        if (e.Key == Key.Escape)
        {
            EndCapture();
            return;
        }

        // Alt 组合在 WPF 里会走 SystemKey，真正的键在 SystemKey 上。
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsModifier(key))
        {
            // 只按住了修饰键，继续等真正的那个键。
            return;
        }

        var text = Format(Keyboard.Modifiers, key);
        if (text is null)
        {
            Content = "这个键不能用作全局快捷键，换一个";
            return;
        }

        _gesture = text;
        UpdateDisplay();
        EndCapture();

        // 捕获完把焦点让出去，免得 Enter/Space 又把它重新点开。
        Keyboard.ClearFocus();
        GestureCaptured?.Invoke(text);
    }

    private void UpdateDisplay()
    {
        if (_capturing)
        {
            Content = "请按下快捷键…（Esc 取消）";
            if (CapturingForeground is not null)
            {
                Foreground = CapturingForeground;
            }

            return;
        }

        Content = string.IsNullOrWhiteSpace(_gesture) ? "未设置" : _gesture;

        // 交还给样式里的动态资源，别把捕获色留在上面。
        ClearValue(ForegroundProperty);
    }

    private static bool IsModifier(Key key) => key
        is Key.LeftAlt or Key.RightAlt
        or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftShift or Key.RightShift
        or Key.LWin or Key.RWin
        or Key.None;

    /// <summary>把 WPF 的按键翻译成 HotkeyGesture 认识的那种写法；返回 null 表示不支持。</summary>
    private static string? Format(ModifierKeys modifiers, Key key)
    {
        var name = KeyName(key);
        if (name is null)
        {
            return null;
        }

        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            parts.Add("Ctrl");
        }

        if (modifiers.HasFlag(ModifierKeys.Alt))
        {
            parts.Add("Alt");
        }

        if (modifiers.HasFlag(ModifierKeys.Shift))
        {
            parts.Add("Shift");
        }

        if (modifiers.HasFlag(ModifierKeys.Windows))
        {
            parts.Add("Win");
        }

        // 仅支持组合键：没有修饰键的一律不接受。
        // 全局快捷键是独占的，裸键会在任何程序里吞掉那个键——这条限制
        // 不是规矩问题，是代价问题。
        if (parts.Count == 0)
        {
            return null;
        }


        parts.Add(name);
        return string.Join('+', parts);
    }

    private static string? KeyName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => ((char)('A' + (key - Key.A))).ToString(),
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Left => "Left",
        Key.Up => "Up",
        Key.Right => "Right",
        Key.Down => "Down",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Space => "Space",
        Key.Enter => "Enter",
        Key.Tab => "Tab",
        Key.OemTilde => "Backquote",
        _ => null,
    };
}
