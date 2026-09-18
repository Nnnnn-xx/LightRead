using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.IO;
using System.Windows.Media.Imaging;
using LightRead.App.Interop;
using LightRead.App.Services;
using LightRead.Core.Config;

namespace LightRead.App.Views;

/// <summary>
/// 管理窗：装书架页和设置页。带系统原生边框，可以拖、可以调大小、有最小化按钮，
/// 但它不进任务栏、不进 Alt+Tab、不被录屏捕获；也不参与自动隐藏——鼠标移开不消失。
///
/// 配色与阅读窗完全无关——这里是"正经干活"的地方，不该跟着伪装走。
/// 浅色 / 深色 / 跟随系统三档，默认跟随系统。
///
/// 置顶是关掉的：它不该浮在编辑器或浏览器上面。代价是阅读窗（还置顶着）会盖住它，
/// 所以打开管理窗时由 AppHost 把阅读窗临时降下来。
/// </summary>
internal sealed class ManageWindow : Window
{
    private const int WmSettingChange = 0x001A;

    private const double TitleBarHeight = 40;

    /// <summary>
    /// 隐式样式与控件模板。里面的颜色一律走 DynamicResource：
    /// 字典里放的是调色板颜色的<b>副本</b>（副本被冻结没关系，换主题时整个替换掉），
    /// 而两个页面直接持有的是可变的原始实例，两者互不干扰。
    /// </summary>
    private const string StylesXaml = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

          <Style TargetType="TextBlock">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
          </Style>

          <Style TargetType="CheckBox">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <!-- 行高向输入框看齐。开关本体高 20，但排版卡片里它和 29 高的输入框
                 同处一列，不撑一下行高就会明显矮一截。 -->
            <Setter Property="MinHeight" Value="28" />
            <!-- 药丸之外也是可点区域，光标给个提示，否则很容易只当它是个图标。 -->
            <Setter Property="Cursor" Value="Hand" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="CheckBox">
                  <StackPanel Orientation="Horizontal" Background="Transparent">
                    <!-- 胶囊轨道。开关本体高 20：比复选框那种 16 的小方框更能站住
                         一个 29 高的输入框，也不用把一个方框描得又粗又黑。
                         关态不描边，底色得自己立住：SwitchOff 这颗中性灰在白卡片上
                         看得见，也不像输入框那样靠一圈边框才成立。 -->
                    <Border x:Name="Track"
                            Width="36" Height="20" CornerRadius="10"
                            Background="{DynamicResource Manage.SwitchOff}"
                            VerticalAlignment="Center">
                      <!-- 滑块。位置和颜色同时表示状态：关是左边一颗灰的（叠在空轨道上），
                           开是右边一颗深的（叠在绿轨道上）。深色滑块在两档里都成立：
                           浅色下是近黑，深色下是近白。 -->
                      <Border x:Name="Knob"
                              Width="16" Height="16" CornerRadius="8"
                              Background="{DynamicResource Manage.DimText}"
                              HorizontalAlignment="Left"
                              VerticalAlignment="Center"
                              Margin="3,0,0,0" />
                    </Border>
                    <ContentPresenter Margin="8,0,0,0" VerticalAlignment="Center" RecognizesAccessKey="True" />
                  </StackPanel>
                  <ControlTemplate.Triggers>
                    <!-- 悬停写在前面：同一个属性上后写的触发器赢。提示落在滑块上：
                         关态那颗灰的会变成开态的深色，等于预览一下"打开"；
                         开态本来就是这个色，所以悬停不再变化。 -->
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Knob" Property="Background" Value="{DynamicResource Manage.Text}" />
                    </Trigger>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Track" Property="Background" Value="{DynamicResource Manage.SwitchOn}" />
                      <Setter TargetName="Knob" Property="Background" Value="{DynamicResource Manage.Text}" />
                      <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right" />
                      <Setter TargetName="Knob" Property="Margin" Value="0,0,3,0" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style TargetType="ListBox">
            <Setter Property="Background" Value="Transparent" />
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="BorderThickness" Value="0" />
          </Style>

          <Style TargetType="ListBoxItem">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="Padding" Value="2" />
          </Style>

          <Style TargetType="Button">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="Background" Value="{DynamicResource Manage.Surface}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Manage.Border}" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="12,5" />
            <!-- 显式声明默认居中：模板现在接的是这两个属性，
                 若不声明就会退回 HorizontalAlignment.Left，
                 最小化/关闭那种固定尺寸、靠居中的图标按钮会贴到左边。
                 需要整行左对齐的地方（书架卡片）自己覆盖成 Stretch。 -->
            <Setter Property="HorizontalContentAlignment" Value="Center" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Border x:Name="Bd"
                          CornerRadius="7"
                          Background="{TemplateBinding Background}"
                          BorderBrush="{TemplateBinding BorderBrush}"
                          BorderThickness="{TemplateBinding BorderThickness}">
                    <!-- 必须接模板父级的对齐属性：写死 Center 的话，
                         书架卡片那种"整行左对齐"的用法就永远失效，内容会被居中。 -->
                    <ContentPresenter Margin="{TemplateBinding Padding}"
                                      HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                      VerticalAlignment="{TemplateBinding VerticalContentAlignment}" />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Input}" />
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Accent}" />
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="IsMouseOver" Value="True" />
                        <Condition Property="Tag" Value="close" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.ErrorSurface}" />
                    </MultiTrigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style TargetType="TextBox">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="Background" Value="{DynamicResource Manage.Input}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Manage.Border}" />
            <Setter Property="CaretBrush" Value="{DynamicResource Manage.Text}" />
            <Setter Property="Padding" Value="8,5" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="TextBox">
                  <Border x:Name="Bd"
                          CornerRadius="7"
                          Background="{TemplateBinding Background}"
                          BorderBrush="{TemplateBinding BorderBrush}"
                          BorderThickness="1">
                    <!-- 不在这里接 Padding：TextBoxBase 已经把 Padding 传给内容宿主了，
                         再接一次就是上下各叠两倍（实测 39 高，比同一个卡片里的下拉框高出 12），
                         整张卡片就出现三种控件高度。让它只吃一次 → 29 高，与下拉框齐平。 -->
                    <ScrollViewer x:Name="PART_ContentHost"
                                  VerticalAlignment="Center" />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.DimText}" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <!-- 必须自绘模板：系统默认模板的选中框背景来自主题字典里写死的浅色，
               Setter 里的 Background 管不到它——深色模式下就成了"浅灰字 + 浅色底"，看不清。
               约定：Popup 必须叫 PART_Popup，ToggleButton 的 IsChecked 双向绑到 IsDropDownOpen，
               弹出层里要有 items host。 -->
          <Style TargetType="ComboBox">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="Background" Value="{DynamicResource Manage.Input}" />
            <Setter Property="BorderBrush" Value="{DynamicResource Manage.Border}" />
            <!-- 竖直 6 而不是 5：下拉框与输入框并排，两者得一样高（都是 29）。 -->
            <Setter Property="Padding" Value="10,6" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ComboBox">
                  <Grid>
                    <ToggleButton x:Name="ToggleButton"
                                  Focusable="False"
                                  ClickMode="Press"
                                  Background="{TemplateBinding Background}"
                                  BorderBrush="{TemplateBinding BorderBrush}"
                                  IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                      <ToggleButton.Template>
                        <ControlTemplate TargetType="ToggleButton">
                          <Border x:Name="Bd" CornerRadius="7"
                                  Background="{TemplateBinding Background}"
                                  BorderBrush="{TemplateBinding BorderBrush}"
                                  BorderThickness="1">
                            <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,10,0"
                                  Data="M 0 0 L 4.5 4.5 L 9 0"
                                  Stroke="{DynamicResource Manage.DimText}"
                                  StrokeThickness="1.6"
                                  StrokeStartLineCap="Round"
                                  StrokeEndLineCap="Round"
                                  Stretch="None" />
                          </Border>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                              <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.DimText}" />
                            </Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </ToggleButton.Template>
                    </ToggleButton>
                    <ContentPresenter Margin="{TemplateBinding Padding}"
                                      IsHitTestVisible="False"
                                      Content="{TemplateBinding SelectionBoxItem}"
                                      ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"
                                      ContentStringFormat="{TemplateBinding SelectionBoxItemStringFormat}"
                                      VerticalAlignment="Center"
                                      HorizontalAlignment="Left" />
                    <Popup x:Name="PART_Popup"
                           AllowsTransparency="True"
                           Focusable="False"
                           PopupAnimation="Fade"
                           Placement="Bottom"
                           IsOpen="{TemplateBinding IsDropDownOpen}">
                      <Border Margin="0,3,0,0"
                              MinWidth="{TemplateBinding ActualWidth}"
                              MaxHeight="{TemplateBinding MaxDropDownHeight}"
                              CornerRadius="7"
                              Background="{DynamicResource Manage.Surface}"
                              BorderBrush="{DynamicResource Manage.Border}"
                              BorderThickness="1">
                        <ScrollViewer>
                          <ItemsPresenter />
                        </ScrollViewer>
                      </Border>
                    </Popup>
                  </Grid>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <!-- 下拉项也自绘：默认高亮是浅蓝底，深色下同样看不清 -->
          <Style TargetType="ComboBoxItem">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="Padding" Value="8,4" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ComboBoxItem">
                  <Border x:Name="Bd" Background="Transparent" CornerRadius="5"
                          Margin="2,1" Padding="{TemplateBinding Padding}">
                    <ContentPresenter />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsHighlighted" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Input}" />
                    </Trigger>
                    <Trigger Property="IsSelected" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Accent}" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <!-- 细滚动条：系统默认那条浅色滚动条在深色模式下很扎眼 -->
          <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="10" />
            <Setter Property="Background" Value="Transparent" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ScrollBar">
                  <Grid Background="Transparent">
                    <Track x:Name="PART_Track"
                           Orientation="{TemplateBinding Orientation}"
                           IsDirectionReversed="True">
                      <Track.Thumb>
                        <Thumb>
                          <Thumb.Template>
                            <ControlTemplate TargetType="Thumb">
                              <Border CornerRadius="3" Margin="3,1" Opacity="0.5"
                                      Background="{DynamicResource Manage.DimText}" />
                            </ControlTemplate>
                          </Thumb.Template>
                        </Thumb>
                      </Track.Thumb>
                    </Track>
                  </Grid>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

        </ResourceDictionary>
        """;

    private readonly AppHost _host;
    private readonly ManagePalette _palette = new();
    private readonly Grid _contentHost = new();

    private readonly Button _serverBadge = new();
    private readonly System.Windows.Shapes.Ellipse _serverDot = new();
    private readonly TextBlock _serverLabel = new();
    private readonly Border _serverBackdrop = new();
    private readonly Border _serverPanel = new();
    private readonly TextBlock _serverDetail = new();
    private readonly TextBox _serverAddress = new();
    private readonly TextBlock _serverError = new();
    private readonly Button _serverTest = new();
    private readonly Button _serverSave = new();
    private readonly Button _serverRetry = new();
    private readonly BookshelfView _bookshelf;
    private readonly SettingsView _settings;
    private StackPanel? _captionButtons;
    private ManagePage _currentPage = ManagePage.Bookshelf;
    private readonly TextBlock _pageTitle = new();
    private readonly Button _pageAction = new();

    public ManageWindow(AppHost host)
    {
        _host = host;

        // 先把颜色算出来，两个页面构造时就能拿到正确的画刷。
        _palette.ApplyTheme(host.Behavior.ManageTheme);

        Title = "LightRead";

        // 任务管理器与 Alt+Tab 取的是窗口图标，不设的话那里是空白。
        Icon = AppMark();

        // 系统标题栏换成自绘的：原生那套按钮贴着右上角、样式也改不掉。
        // 这里不用 WindowChrome —— 实测它在 WindowStyle=None 下仍然留下了一圈没绘制的
        // 非客户区，最外 6px 会透出桌面（浅色背景下就是一条白边）。
        // 改成阅读窗那套已经验证过的做法：WM_NCCALCSIZE 把客户区铺满整窗，
        // WM_NCHITTEST 自己判定缩放边、拖动条和按钮。
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        // 不进任务栏、不进 Alt+Tab。注意这跟那圈灰框无关——
        // 灰框的真正原因是没拦 WM_NCACTIVATE / WM_NCPAINT（见 WndProc），
        // 那个修好之后阅读窗同样是"隐藏"状态却没有框。
        // 代价：最小化后不在任务栏，只能靠 OpenManage 把它恢复回来。
        ShowInTaskbar = false;
        Topmost = false;
        // 基准字号。按钮、下拉框、输入框、标签这些没有显式字号的控件都靠继承，
        // 所以调这一个值就能让它们全体 +1。
        FontSize = 13;
        Width = 920;
        Height = 660;
        UseLayoutRounding = true;

        _bookshelf = new BookshelfView(host, _palette);
        _settings = new SettingsView(host, _palette);

        // 先订阅再碰 Handle：ApplyTheme 会通过 Handle 提前创建 HWND 并触发 SourceInitialized，
        // 如果订阅写在后面，"隐藏任务栏 / 排除录屏 / 挂消息钩子"这三件事就一次都不会执行。

        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                _host.CloseManage();
            }
        };

        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(StylesXaml));
        Content = BuildLayout();
        ApplyTheme();
    }

    /// <summary>
    /// 把窗口摆到主屏工作区正中（不含任务栏）。
    /// 每次唤起都重新居中，不受上一次拖到哪儿影响。
    /// </summary>
    public void CenterOnScreen()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + ((area.Width - Width) / 2);
        Top = area.Top + ((area.Height - Height) / 2);
    }

    /// <summary>当前停在哪一页。唤起管理窗时用它保持原样，而不是每次弹回书架。</summary>
    public ManagePage CurrentPage => _currentPage;

    public void ShowPage(ManagePage page)
    {
        _currentPage = page;
        _contentHost.Children.Clear();

        // 页面头跟着切：书架页给"设置"入口，设置页给"返回书架"。
        var settings = page == ManagePage.Settings;
        _pageTitle.Text = settings ? "设置" : "书架";
        _pageAction.Content = settings ? "返回书架" : "设置";
        _pageAction.ToolTip = settings ? "回到书架" : "打开设置";
        _contentHost.Children.Add(page == ManagePage.Settings ? _settings : _bookshelf);

        if (page == ManagePage.Bookshelf)
        {
            // 切到书架就顺手读一次。以前刷新只在"从别处打开书架"那条路径上做，
            // 直接点标签切过来看到的是一张从没加载过的空列表。
            _ = _bookshelf.RefreshAsync();
        }
    }

    public Task RefreshBookshelfAsync() => _bookshelf.RefreshAsync();

    public void ApplyAppearance() => _settings.Reload();

    /// <summary>按当前的模式（浅色 / 深色 / 跟随系统）重算颜色。</summary>
    public void ApplyTheme()
    {
        _palette.ApplyTheme(_host.Behavior.ManageTheme);
        _palette.Publish(Resources);
        Background = _palette.WindowBackground;
        // 走和阅读窗同一条已验证的路径：不圆角 + 无边框 + 标题栏染成背景色。
        // 之前这里用的是"圆角 + 无边框"，但实测那圈 DWM 边框依然在——
        // 让系统画圆角时，它似乎无论如何都会描一圈轮廓（活动时用强调色，非活动时浅灰）。
        // 管理窗是普通窗口，用系统圆角（配上 DWM 自身的阴影，是 Win11 原生观感）。
        NativeMethods.ApplyFramelessChrome(Handle, ColorRef(_palette.WindowBackground.Color), rounded: true);
        _settings.Reload();
    }



    /// <summary>窗口句柄。原生样式与标题栏配色都要用。</summary>
    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>
    /// 应用图标，以 pack URI 从程序集资源里读。
    /// 图标文件只有一份（assets/lightread.ico），同时充当 exe 图标与窗口图标。
    /// </summary>
    private static ImageSource? AppMark()
    {
        try
        {
            return new BitmapImage(new Uri("pack://application:,,,/Assets/lightread.ico", UriKind.Absolute));
        }
        catch (IOException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static int ColorRef(Color color) => (color.B << 16) | (color.G << 8) | color.R;

    private FrameworkElement BuildLayout()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = BuildTitleBar();
        Grid.SetRow(titleBar, 0);
        grid.Children.Add(titleBar);

        var pageHeader = BuildPageHeader();
        Grid.SetRow(pageHeader, 1);
        grid.Children.Add(pageHeader);

        _contentHost.Margin = new Thickness(18, 0, 18, 16);
        Grid.SetRow(_contentHost, 2);
        grid.Children.Add(_contentHost);

        // 面板与挡板挂在这一层，而不是挂在某个页面里：徽章在页面头（两页都在），
        // 面板得跟着它走——挂在页面里的话，切到设置页就没地方展开了。
        _serverBackdrop.Background = Brushes.Transparent;
        _serverBackdrop.Visibility = Visibility.Collapsed;
        _serverBackdrop.MouseDown += (_, e) =>
        {
            e.Handled = true;
            CloseServerPanel();
        };
        Grid.SetRow(_serverBackdrop, 0);
        Grid.SetRowSpan(_serverBackdrop, 3);

        var serverPanel = BuildServerPanel();
        Grid.SetRow(serverPanel, 1);
        Grid.SetRowSpan(serverPanel, 2);

        grid.Children.Add(_serverBackdrop);
        grid.Children.Add(serverPanel);

        return grid;
    }

    /// <summary>
    /// 自绘标题栏：左边标题、右边最小化与关闭。
    /// 两个按钮都设了 IsHitTestVisibleInChrome，否则点它们会变成拖窗口。
    /// </summary>
    private FrameworkElement BuildTitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = Title,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, ManagePalette.DimTextKey);

        // 自绘标题栏里的图标：原生标题栏那一个被我们去掉了，所以要自己画。
        var mark = new Image
        {
            Source = AppMark(),
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,

            // 18 与页面头、标签条、卡片一致。原来是 14，整条左边缘就它差 4px——
            // 说不出哪儿不对，但看着别扭的那类问题。
            Margin = new Thickness(18, 0, 0, 0),
        };
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);

        var heading = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        heading.Children.Add(mark);
        heading.Children.Add(title);
        Grid.SetColumn(heading, 0);
        bar.Children.Add(heading);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            // 不贴边：留出和内容一致的边距，看着才不像"被挤到角落里"
            Margin = new Thickness(0, 0, 10, 0),
        };

        buttons.Children.Add(CaptionButton("关闭", "M 0 0 L 10 10 M 10 0 L 0 10", () => _host.CloseManage(), isClose: true));
        _captionButtons = buttons;
        Grid.SetColumn(buttons, 1);
        bar.Children.Add(buttons);

        return bar;
    }


    private Button CaptionButton(string tooltip, string glyph, Action action, bool isClose)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = System.Windows.Media.Geometry.Parse(glyph),
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, ManagePalette.TextKey);

        var button = new Button
        {
            Content = path,
            Width = 34,
            Height = 26,
            Padding = new Thickness(0),
            ToolTip = tooltip,

            // 不再抹掉边框：样式里本来就有 1px 描边，抹掉之后它就只剩一根笔画，
            // 看着不像按钮。现在它和「设置」是同一副身体——细边框的小方块。
            Background = Brushes.Transparent,
            Margin = new Thickness(4, 0, 0, 0),
        };

        if (isClose)
        {
            // 样式里有一条 Tag=close 且悬停的 MultiTrigger，给它一点红。
            button.Tag = "close";

        }

        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>
    /// 内容区顶部的页面头：左边是这一页的名字，右边是本页的入口按钮。
    ///
    /// 导航不放标题栏——那是窗口控制（关闭）的地盘，混在一起两者都会显得莫名其妙。
    /// </summary>
    private FrameworkElement BuildPageHeader()
    {
        var grid = new Grid { Margin = new Thickness(18, 14, 18, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _pageTitle.FontSize = 17;
        _pageTitle.FontWeight = FontWeights.SemiBold;
        _pageTitle.VerticalAlignment = VerticalAlignment.Center;
        _pageTitle.SetResourceReference(TextBlock.ForegroundProperty, ManagePalette.StrongTextKey);
        Grid.SetColumn(_pageTitle, 0);
        grid.Children.Add(_pageTitle);

        _pageAction.Height = 28;
        _pageAction.Padding = new Thickness(14, 0, 14, 0);
        _pageAction.VerticalAlignment = VerticalAlignment.Center;
        _pageAction.Click += (_, _) => ShowPage(
            _currentPage == ManagePage.Settings ? ManagePage.Bookshelf : ManagePage.Settings);

        // 退出程序放在页面按钮右边，而且两页都在。原来它只活在设置页「常规」的一张卡片里——
        // 那等于把唯一的出口藏进一个 tab 的内容里：人在书架页想退出，得先进设置、还得正好停在常规。
        // 也省得和标题栏那个「关闭」混淆：关闭只是收起管理窗，阅读窗还留在屏幕上。
        var exitButton = new Button
        {
            Content = "退出程序",
            Height = 28,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "结束 LightRead（不只是收起这个窗口）",
        };
        exitButton.Click += (_, _) => _host.RequestExit();

        var actions = new StackPanel { Orientation = Orientation.Horizontal };

        // 服务端徽章摆在「设置」左边。它本来就是全局状态，这一行两页都在，正合适；
        // 原来它在书架页的操作区里，把那一列的宽度撑开、挤掉了搜索框那列——
        // 它不属于「书架的操作」，属于这一行。
        actions.Children.Add(_serverBadge);

        actions.Children.Add(_pageAction);
        actions.Children.Add(exitButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        return grid;
    }

    /// <summary>
    /// 窗口句柄一存在就把它从"露面清单"上抹掉。注意这一句必须在构造函数里第一次碰 Handle
    /// <b>之前</b>就订阅好，否则永远不会被调用。
    /// </summary>
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;

        // 管理窗也排除录屏：书架页和设置页被截进图里、被共享出去，一样是把伪装抖出来。
        // 只做这一件事——不牵连自动隐藏：管理窗该待在屏幕上就待着，鼠标移开不消失。
        NativeMethods.ExcludeFromCapture(handle);
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
        NativeMethods.HideFromTaskbarAndAltTab(handle);
        NativeMethods.RemoveMinimizeBox(handle);
        NativeMethods.ApplyFramelessChrome(handle, ColorRef(_palette.WindowBackground.Color), rounded: true);
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case NativeMethods.WmGetMinMaxInfo:
            {
                // 无边框 + 客户区铺满整窗，系统不再替我们让开任务栏，
                // 最大化会连任务栏一起盖住。这里按显示器工作区把范围收回来。
                var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
                if (monitor != IntPtr.Zero)
                {
                    var info = new NativeMethods.MonitorInfo
                    {
                        Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>(),
                    };

                    if (NativeMethods.GetMonitorInfo(monitor, ref info))
                    {
                        var mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.MinMaxInfo>(lParam);
                        mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
                        mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
                        mmi.MaxSize.X = info.Work.Right - info.Work.Left;
                        mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top;
                        System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, false);
                    }
                }

                handled = true;
                return IntPtr.Zero;
            }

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
                // 客户区铺满整窗，抹掉 WS_THICKFRAME 留下的那圈非客户区。
                handled = true;
                return IntPtr.Zero;

            case NativeMethods.WmNcHitTest:
            {
                var screenX = unchecked((short)(long)lParam);
                var screenY = unchecked((short)((long)lParam >> 16));
                var border = (int)Math.Round(6 * VisualTreeHelper.GetDpi(this).DpiScaleX);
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

                // 标题栏区域交给系统当标题栏用（可拖、双击最大化），
                // 但按钮占的那块必须还回来，否则按下去只会开始拖窗口。
                if (_captionButtons is not null)
                {
                    var corner = _captionButtons.TranslatePoint(new Point(0, 0), this);
                    if (new Rect(corner, _captionButtons.RenderSize).Contains(local))
                    {
                        handled = false;
                        return IntPtr.Zero;
                    }
                }

                if (local.Y < TitleBarHeight)
                {
                    return new IntPtr(NativeMethods.HtCaption);
                }

                handled = false;
                return IntPtr.Zero;
            }
        }

        // 系统主题变了；只有"跟随系统"这一档需要重算。
        if (message == WmSettingChange && _host.Behavior.ManageTheme == ManageThemeMode.FollowSystem)
        {
            ApplyTheme();
        }

        return IntPtr.Zero;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // 关管理窗不等于退出程序：只是把阅读窗的自动隐藏与置顶恢复过来。
        e.Cancel = true;
        _host.RememberGeometry();
        _host.CloseManage();
    }
    // ---- 服务端徽章与面板 ----

    /// <summary>
    /// 徽章常驻在页面头那一行（「设置」左边），面板从它下方展开——不是弹窗：
    /// 这个窗口本身就是管理界面，再叠一层模态只会让「改个地址」变成一件要思考的事。
    /// </summary>
    private FrameworkElement BuildServerPanel()
    {
        _serverDot.Width = 8;
        _serverDot.Height = 8;
        _serverDot.VerticalAlignment = VerticalAlignment.Center;

        _serverLabel.VerticalAlignment = VerticalAlignment.Center;
        _serverLabel.Margin = new Thickness(6, 0, 0, 0);

        var badgeContent = new StackPanel { Orientation = Orientation.Horizontal };
        badgeContent.Children.Add(_serverDot);
        badgeContent.Children.Add(_serverLabel);
        _serverBadge.Content = badgeContent;
        // 高度与字体跟左边的「设置」对齐：它们在同一条线上，差一点都很显眼。
        _serverBadge.Height = 28;
        _serverBadge.Padding = new Thickness(10, 0, 12, 0);
        _serverBadge.Margin = new Thickness(0, 0, 8, 0);
        _serverBadge.VerticalAlignment = VerticalAlignment.Center;
        _serverBadge.Click += (_, _) => ToggleServerPanel();

        _serverDetail.Foreground = _palette.DimText;
        _serverDetail.TextWrapping = TextWrapping.Wrap;
        _serverDetail.Margin = new Thickness(0, 6, 0, 0);

        _serverAddress.Foreground = _palette.Text;
        _serverAddress.Padding = new Thickness(6, 4, 6, 4);
        _serverAddress.Margin = new Thickness(0, 10, 0, 0);
        _serverAddress.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                _ = RunServerActionAsync(save: true);
            }
        };

        _serverError.Foreground = _palette.Warning;
        _serverError.TextWrapping = TextWrapping.Wrap;
        _serverError.Margin = new Thickness(0, 6, 0, 0);
        _serverError.Visibility = Visibility.Collapsed;

        _serverTest.Content = "测试连接";
        _serverTest.Margin = new Thickness(0, 0, 6, 0);
        _serverTest.Click += (_, _) => _ = RunServerActionAsync(testDraft: true);

        _serverSave.Content = "保存";
        _serverSave.Margin = new Thickness(0, 0, 6, 0);
        _serverSave.Click += (_, _) => _ = RunServerActionAsync(save: true);

        _serverRetry.Content = "重连";
        _serverRetry.Click += (_, _) => _ = RunServerActionAsync();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(_serverTest);
        buttons.Children.Add(_serverSave);
        buttons.Children.Add(_serverRetry);

        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = "Legado 服务端",
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.Text,
        });
        body.Children.Add(_serverDetail);
        body.Children.Add(_serverAddress);
        body.Children.Add(_serverError);
        body.Children.Add(buttons);
        _serverPanel.Child = body;

        _serverPanel.Width = 340;
        _serverPanel.Padding = new Thickness(12);
        _serverPanel.Background = _palette.Surface;
        _serverPanel.BorderBrush = _palette.Border;
        _serverPanel.BorderThickness = new Thickness(1);
        _serverPanel.CornerRadius = new CornerRadius(6);
        _serverPanel.HorizontalAlignment = HorizontalAlignment.Right;
        _serverPanel.VerticalAlignment = VerticalAlignment.Top;
        _serverPanel.Margin = new Thickness(0, 6, 18, 0);
        _serverPanel.Visibility = Visibility.Collapsed;

        // 订阅而不是轮询：状态只在探测或实际失败时变，没人去问它。
        _host.ServerStatusChanged += UpdateServerBadge;
        UpdateServerBadge();

        return _serverPanel;
    }

    private void ToggleServerPanel()
    {
        if (_serverPanel.Visibility == Visibility.Visible)
        {
            CloseServerPanel();
        }
        else
        {
            OpenServerPanel();
        }
    }

    /// <summary>书架页那条「配置服务端」的入口也走这里——地址只有这一个地方能改。</summary>
    public void OpenServerPanel()
    {
        _serverAddress.Text = _host.Behavior.ServerAddress;
        _serverDetail.Text = _host.Server.Detail;
        _serverError.Visibility = Visibility.Collapsed;
        // 没存过地址就没有「重连」可言，别摆一个按不出结果的按钮。
        _serverRetry.Visibility = _host.Behavior.ServerAddress.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        _serverPanel.Visibility = Visibility.Visible;
        _serverBackdrop.Visibility = Visibility.Visible;
        _serverAddress.Focus();
    }

    private void CloseServerPanel()
    {
        _serverPanel.Visibility = Visibility.Collapsed;
        _serverBackdrop.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 面板上那三个动作。「测试连接」试的是输入框里那个<b>还没保存</b>的地址，
    /// 另外两个试已保存的——所以前者不动徽章，后者动。
    /// </summary>
    private async Task RunServerActionAsync(bool testDraft = false, bool save = false)
    {
        SetServerBusy(true);
        try
        {
            if (save && !_host.ApplyServerAddress(_serverAddress.Text, out var error))
            {
                ShowServerError(error);
                return;
            }

            if (save)
            {
                // 换成规范化之后的值（可能去掉了首尾空格）。地址真变了的话，
                // ApplyServerAddress 自己会去刷书架并重接上次那本，这里不重复触发。
                _serverAddress.Text = _host.Behavior.ServerAddress;
            }

            var status = await _host.ProbeAsync(testDraft ? _serverAddress.Text : null);
            _serverError.Visibility = Visibility.Collapsed;
            _serverDetail.Text = status.Detail;
        }
        finally
        {
            SetServerBusy(false);
        }
    }

    /// <summary>探测最长几秒，这期间连点会把同一个请求发好几次，所以把三个按钮一起禁掉。</summary>
    private void SetServerBusy(bool busy)
    {
        _serverTest.IsEnabled = !busy;
        _serverSave.IsEnabled = !busy;
        _serverRetry.IsEnabled = !busy;

        if (busy)
        {
            _serverDetail.Text = ServerStatus.Testing.Detail;
        }
    }

    private void ShowServerError(string message)
    {
        _serverError.Text = message;
        _serverError.Visibility = Visibility.Visible;
    }

    private void UpdateServerBadge()
    {
        var server = _host.Server;
        _serverLabel.Text = server.Label;
        _serverDot.Fill = server.State switch
        {
            ServerState.Connected => _palette.StatusOk,
            ServerState.Unreachable => _palette.StatusBad,
            _ => _palette.DimText,
        };

        if (_serverPanel.Visibility == Visibility.Visible)
        {
            _serverDetail.Text = server.Detail;
        }
    }
}
