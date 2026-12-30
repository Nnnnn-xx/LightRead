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
/// 管理窗：左侧导航（书架 / 设置），右侧内容区。带系统原生缩放能力，
/// 但它不进任务栏、不进 Alt+Tab、不被录屏捕获；也不参与自动隐藏——鼠标移开不消失。
///
/// 配色与阅读窗完全无关——这里是"正经干活"的地方，不该跟着伪装走。
/// 整体是单色的：浅色 / 深色 / 跟随系统三档，默认跟随系统。
///
/// 置顶是关掉的：它不该浮在编辑器或浏览器上面。代价是阅读窗（还置顶着）会盖住它，
/// 所以打开管理窗时由 AppHost 把阅读窗临时降下来。
/// </summary>
internal sealed class ManageWindow : Window
{
    private const int WmSettingChange = 0x001A;

    private const double TitleBarHeight = 44;

    private const double SidebarWidth = 216;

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

          <Style TargetType="ToolTip">
            <Setter Property="Foreground" Value="{DynamicResource Manage.AccentText}" />
            <Setter Property="Background" Value="{DynamicResource Manage.Accent}" />
            <Setter Property="BorderThickness" Value="0" />
            <Setter Property="Padding" Value="9,5" />
            <Setter Property="FontSize" Value="12" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ToolTip">
                  <Border CornerRadius="6"
                          Background="{TemplateBinding Background}"
                          Padding="{TemplateBinding Padding}">
                    <ContentPresenter />
                  </Border>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <Style TargetType="CheckBox">
            <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <Setter Property="MinHeight" Value="32" />
            <Setter Property="Cursor" Value="Hand" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="CheckBox">
                  <StackPanel Orientation="Horizontal" Background="Transparent">
                    <!-- 胶囊开关：开＝实心 Accent，关＝中性灰轨道。 -->
                    <Border x:Name="Track"
                            Width="38" Height="22" CornerRadius="11"
                            Background="{DynamicResource Manage.SwitchOff}"
                            VerticalAlignment="Center">
                      <Border x:Name="Knob"
                              Width="16" Height="16" CornerRadius="8"
                              Background="{DynamicResource Manage.SwitchKnob}"
                              HorizontalAlignment="Left"
                              VerticalAlignment="Center"
                              Margin="3,0,0,0" />
                    </Border>
                    <ContentPresenter Margin="10,0,0,0" VerticalAlignment="Center" RecognizesAccessKey="True" />
                  </StackPanel>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsChecked" Value="True">
                      <Setter TargetName="Track" Property="Background" Value="{DynamicResource Manage.SwitchOn}" />
                      <Setter TargetName="Knob" Property="Background" Value="{DynamicResource Manage.SwitchKnobOn}" />
                      <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right" />
                      <Setter TargetName="Knob" Property="Margin" Value="0,0,3,0" />
                    </Trigger>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Track" Property="Opacity" Value="0.86" />
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.45" />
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
            <Setter Property="Padding" Value="14,7" />
            <Setter Property="MinHeight" Value="32" />
            <Setter Property="Cursor" Value="Hand" />
            <Setter Property="HorizontalContentAlignment" Value="Center" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="Button">
                  <Border x:Name="Bd"
                          CornerRadius="8"
                          Background="{TemplateBinding Background}"
                          BorderBrush="{TemplateBinding BorderBrush}"
                          BorderThickness="{TemplateBinding BorderThickness}">
                    <ContentPresenter Margin="{TemplateBinding Padding}"
                                      HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                      VerticalAlignment="{TemplateBinding VerticalContentAlignment}" />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Hover}" />
                    </Trigger>
                    <Trigger Property="IsPressed" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.CurrentChapter}" />
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.45" />
                    </Trigger>

                    <!-- 主操作：实心黑（深色下为白），全界面唯一的强填充。 -->
                    <Trigger Property="Tag" Value="primary">
                      <Setter Property="Foreground" Value="{DynamicResource Manage.AccentText}" />
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Accent}" />
                      <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.Accent}" />
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="primary" />
                        <Condition Property="IsMouseOver" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Accent}" />
                      <Setter TargetName="Bd" Property="Opacity" Value="0.88" />
                    </MultiTrigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="primary" />
                        <Condition Property="IsPressed" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Accent}" />
                      <Setter TargetName="Bd" Property="Opacity" Value="0.76" />
                    </MultiTrigger>

                    <!-- 幽灵按钮：无边框无底色，悬停才浮现。 -->
                    <Trigger Property="Tag" Value="ghost">
                      <Setter Property="Foreground" Value="{DynamicResource Manage.DimText}" />
                      <Setter TargetName="Bd" Property="Background" Value="Transparent" />
                      <Setter TargetName="Bd" Property="BorderBrush" Value="Transparent" />
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="ghost" />
                        <Condition Property="IsMouseOver" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Hover}" />
                      <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
                    </MultiTrigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="ghost" />
                        <Condition Property="IsPressed" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.CurrentChapter}" />
                    </MultiTrigger>

                    <!-- 侧栏导航项：整行左对齐，无边框。选中态由代码直接设 Background。 -->
                    <Trigger Property="Tag" Value="nav">
                      <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
                      <Setter Property="HorizontalContentAlignment" Value="Left" />
                      <Setter TargetName="Bd" Property="Background" Value="Transparent" />
                      <Setter TargetName="Bd" Property="BorderBrush" Value="Transparent" />
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="nav" />
                        <Condition Property="IsMouseOver" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Hover}" />
                    </MultiTrigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="nav" />
                        <Condition Property="IsPressed" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.CurrentChapter}" />
                    </MultiTrigger>

                    <!-- 设置页标签：文字按钮，选中态由代码加粗并点亮下划线。 -->
                    <Trigger Property="Tag" Value="tab">
                      <Setter Property="Foreground" Value="{DynamicResource Manage.DimText}" />
                      <Setter Property="Background" Value="Transparent" />
                      <Setter Property="BorderThickness" Value="0" />
                      <Setter Property="MinHeight" Value="0" />
                    </Trigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="tab" />
                        <Condition Property="IsMouseOver" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Hover}" />
                      <Setter Property="Foreground" Value="{DynamicResource Manage.Text}" />
                    </MultiTrigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="tab" />
                        <Condition Property="IsPressed" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.CurrentChapter}" />
                    </MultiTrigger>
                    <Trigger Property="Tag" Value="tab-selected">
                      <Setter Property="Foreground" Value="{DynamicResource Manage.StrongText}" />
                      <Setter Property="FontWeight" Value="SemiBold" />
                      <Setter Property="Background" Value="Transparent" />
                      <Setter Property="BorderThickness" Value="0" />
                      <Setter Property="MinHeight" Value="0" />
                    </Trigger>

                    <!-- 书架卡片：悬停时描边收紧，给整行一点可点的反馈。 -->
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="card" />
                        <Condition Property="IsMouseOver" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Hover}" />
                      <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.DimText}" />
                    </MultiTrigger>
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="card" />
                        <Condition Property="IsPressed" Value="True" />
                      </MultiTrigger.Conditions>
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.CurrentChapter}" />
                    </MultiTrigger>

                    <!-- 关闭按钮：悬停给一层克制的红底。 -->
                    <MultiTrigger>
                      <MultiTrigger.Conditions>
                        <Condition Property="Tag" Value="close" />
                        <Condition Property="IsMouseOver" Value="True" />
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
            <Setter Property="SelectionBrush" Value="{DynamicResource Manage.Accent}" />
            <Setter Property="SelectionOpacity" Value="0.22" />
            <Setter Property="Padding" Value="10,6" />
            <Setter Property="MinHeight" Value="32" />
            <Setter Property="VerticalContentAlignment" Value="Center" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="TextBox">
                  <Border x:Name="Bd"
                          CornerRadius="8"
                          Background="{TemplateBinding Background}"
                          BorderBrush="{TemplateBinding BorderBrush}"
                          BorderThickness="1">
                    <!-- 不在这里接 Padding：TextBoxBase 已经把 Padding 传给内容宿主了，
                         再接一次就是上下各叠两倍，整张卡片会出现好几种控件高度。 -->
                    <ScrollViewer x:Name="PART_ContentHost"
                                  VerticalAlignment="Center" />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.DimText}" />
                    </Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True">
                      <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.Accent}" />
                    </Trigger>
                    <Trigger Property="IsEnabled" Value="False">
                      <Setter Property="Opacity" Value="0.5" />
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
            <Setter Property="MinHeight" Value="32" />
            <Setter Property="Padding" Value="12,6" />
            <Setter Property="Cursor" Value="Hand" />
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
                          <Border x:Name="Bd" CornerRadius="8"
                                  Background="{TemplateBinding Background}"
                                  BorderBrush="{TemplateBinding BorderBrush}"
                                  BorderThickness="1">
                            <Path HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,12,0"
                                  Data="M 0 0 L 4 4 L 8 0"
                                  Stroke="{DynamicResource Manage.DimText}"
                                  StrokeThickness="1.5"
                                  StrokeStartLineCap="Round"
                                  StrokeEndLineCap="Round"
                                  Stretch="None" />
                          </Border>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                              <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.DimText}" />
                            </Trigger>
                            <Trigger Property="IsChecked" Value="True">
                              <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Manage.Accent}" />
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
                      <Border Margin="0,4,0,0"
                              MinWidth="{TemplateBinding ActualWidth}"
                              MaxHeight="{TemplateBinding MaxDropDownHeight}"
                              CornerRadius="10"
                              Background="{DynamicResource Manage.Surface}"
                              BorderBrush="{DynamicResource Manage.Border}"
                              BorderThickness="1">
                        <Border.Effect>
                          <DropShadowEffect BlurRadius="20" ShadowDepth="4" Direction="270"
                                            Opacity="0.16" Color="Black" />
                        </Border.Effect>
                        <ScrollViewer>
                          <ItemsPresenter Margin="4" />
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
            <Setter Property="Padding" Value="10,6" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ComboBoxItem">
                  <Border x:Name="Bd" Background="Transparent" CornerRadius="6"
                          Margin="2,1" Padding="{TemplateBinding Padding}">
                    <ContentPresenter />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsHighlighted" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.Hover}" />
                    </Trigger>
                    <Trigger Property="IsSelected" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Manage.CurrentChapter}" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>

          <!-- 细滚动条：系统默认那条浅色滚动条在深色模式下很扎眼 -->
          <Style TargetType="ScrollBar">
            <Setter Property="Width" Value="8" />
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
                              <Border x:Name="Bd" CornerRadius="4" Margin="2,1" Opacity="0.35"
                                      Background="{DynamicResource Manage.DimText}" />
                              <ControlTemplate.Triggers>
                                <Trigger Property="IsMouseOver" Value="True">
                                  <Setter TargetName="Bd" Property="Opacity" Value="0.6" />
                                </Trigger>
                              </ControlTemplate.Triggers>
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
    private readonly Grid _helpOverlay = new();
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
    private readonly TextBlock _pageSubtitle = new();
    private readonly Dictionary<ManagePage, Button> _navButtons = new();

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
        // 不进任务栏、不进 Alt+Tab。代价：最小化后不在任务栏，只能靠 OpenManage 把它恢复回来。
        ShowInTaskbar = false;
        Topmost = false;
        // 基准字号。按钮、下拉框、输入框、标签这些没有显式字号的控件都靠继承。
        FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
        FontSize = 13;
        Width = 980;
        Height = 660;
        // 左侧栏固定 216px，窗口再窄设置页的整行控件就会被裁掉。
        MinWidth = 960;
        MinHeight = 520;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        _bookshelf = new BookshelfView(host, _palette);
        _settings = new SettingsView(host, _palette);

        // 先订阅再碰 Handle：ApplyTheme 会通过 Handle 提前创建 HWND 并触发 SourceInitialized，
        // 如果订阅写在后面，"隐藏任务栏 / 排除录屏 / 挂消息钩子"这三件事就一次都不会执行。

        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape)
            {
                return;
            }

            if (_helpOverlay.Visibility == Visibility.Visible)
            {
                CloseHelp();
                e.Handled = true;
                return;
            }

            _host.CloseManage();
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

        var settings = page == ManagePage.Settings;
        _pageTitle.Text = settings ? "设置" : "书架";
        _pageSubtitle.Text = settings
            ? "外观、快捷键、目录规则与同步"
            : "本地书与 web 书架，点击即可开始阅读";
        _contentHost.Children.Add(settings ? _settings : _bookshelf);

        if (settings)
        {
            // 管理窗收起期间改过配置（例如 Ctrl+滚轮改字号），切到设置页时重新灌一次当前值。
            _settings.Reload();
        }

        foreach (var (navPage, button) in _navButtons)
        {
            var active = navPage == page;
            // 选中项是一枚带发丝描边的浅色胶囊，未选中项是无边框的文字导航。
            button.Tag = active ? null : "nav";
            button.Background = active ? _palette.Surface : Brushes.Transparent;
            button.BorderBrush = active ? _palette.Border : Brushes.Transparent;
            button.BorderThickness = active ? new Thickness(1) : new Thickness(0);
            button.Foreground = active ? _palette.StrongText : _palette.Text;
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (page == ManagePage.Bookshelf)
        {
            // 切到书架就顺手读一次。以前刷新只在"从别处打开书架"那条路径上做，
            // 直接点标签切过来看到的是一张从没加载过的空列表。
            _ = _bookshelf.RefreshAsync();
        }
    }

    public Task RefreshBookshelfAsync() => _bookshelf.RefreshAsync();

    /// <summary>后台落盘结果变了：让书架页的状态行立刻刷新，不必等下一次整页刷新。</summary>
    public void RefreshSaveStatus() => _bookshelf.UpdateSaveStatus();

    public void ApplyAppearance()
    {
        // 管理窗没开着时不必重建设置页控件；重新打开时 ShowPage 会再灌一次。
        if (IsVisible)
        {
            _settings.Reload();
        }
    }

    /// <summary>按当前的模式（浅色 / 深色 / 跟随系统）重算颜色。</summary>
    public void ApplyTheme()
    {
        _palette.ApplyTheme(_host.Behavior.ManageTheme);
        _palette.Publish(Resources);
        Background = _palette.WindowBackground;
        // 走和阅读窗同一条已验证的路径：不圆角 + 无边框 + 标题栏染成背景色。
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
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebar = BuildSidebar();
        Grid.SetColumn(sidebar, 0);
        grid.Children.Add(sidebar);

        var content = new Grid { Background = _palette.ContentBackground };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = BuildTitleBar();
        Grid.SetRow(titleBar, 0);
        content.Children.Add(titleBar);

        var pageHeader = BuildPageHeader();
        Grid.SetRow(pageHeader, 1);
        content.Children.Add(pageHeader);

        _contentHost.Margin = new Thickness(28, 0, 28, 20);
        Grid.SetRow(_contentHost, 2);
        content.Children.Add(_contentHost);

        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        // 面板与挡板挂在这一层，而不是挂在某个页面里：徽章在侧栏底部（两页都在），
        // 面板得跟着它走——挂在页面里的话，切到设置页就没地方展开了。
        _serverBackdrop.Background = Brushes.Transparent;
        _serverBackdrop.Visibility = Visibility.Collapsed;
        _serverBackdrop.MouseDown += (_, e) =>
        {
            e.Handled = true;
            CloseServerPanel();
        };
        Grid.SetColumnSpan(_serverBackdrop, 2);

        var serverPanel = BuildServerPanel();
        // 面板比侧栏宽，横跨两列才不会在侧栏边缘被裁掉。
        Grid.SetColumnSpan(serverPanel, 2);

        grid.Children.Add(_serverBackdrop);
        grid.Children.Add(serverPanel);

        // 操作说明：盖在整个管理窗上的模态卡片，由侧栏底部的「?」打开。
        _helpOverlay.Visibility = Visibility.Collapsed;
        _helpOverlay.Background = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0));
        Grid.SetColumnSpan(_helpOverlay, 2);
        _helpOverlay.MouseDown += (_, e) =>
        {
            e.Handled = true;
            CloseHelp();
        };
        _helpOverlay.Children.Add(BuildHelpCard());
        grid.Children.Add(_helpOverlay);

        return grid;
    }

    /// <summary>左侧栏：品牌、导航、底部服务端状态与退出。</summary>
    private FrameworkElement BuildSidebar()
    {
        var sidebar = new Grid { Background = _palette.WindowBackground };
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleBarHeight) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var mark = new Image
        {
            Source = AppMark(),
            Width = 18,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 0, 0, 0),
        };
        brand.Children.Add(mark);
        brand.Children.Add(new TextBlock
        {
            Text = "LightRead",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.StrongText,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        });
        Grid.SetRow(brand, 0);
        sidebar.Children.Add(brand);

        var nav = new StackPanel { Margin = new Thickness(12, 6, 12, 0) };
        nav.Children.Add(NavButton("书架", ManagePage.Bookshelf));
        nav.Children.Add(NavButton("设置", ManagePage.Settings));
        Grid.SetRow(nav, 1);
        sidebar.Children.Add(nav);

        var footer = new StackPanel { Margin = new Thickness(12, 0, 12, 14) };

        var serverRow = new Grid();
        serverRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        serverRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_serverBadge, 0);
        serverRow.Children.Add(_serverBadge);

        var help = new Button
        {
            Content = "?",
            Tag = "ghost",
            Width = 30,
            Height = 30,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            FontSize = 13,
            ToolTip = "操作说明",
            VerticalAlignment = VerticalAlignment.Center,
        };
        help.Click += (_, _) => OpenHelp();
        Grid.SetColumn(help, 1);
        serverRow.Children.Add(help);
        footer.Children.Add(serverRow);

        var exit = new Button
        {
            Content = "退出程序",
            Tag = "ghost",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 8, 12, 8),
            MinHeight = 0,
            Margin = new Thickness(0, 4, 0, 0),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            ToolTip = "结束 LightRead（不只是收起这个窗口）",
        };
        exit.Click += (_, _) => _host.RequestExit();
        footer.Children.Add(exit);
        Grid.SetRow(footer, 3);
        sidebar.Children.Add(footer);

        return new Border
        {
            Background = _palette.WindowBackground,
            BorderBrush = _palette.Border,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebar,
        };
    }

    private Button NavButton(string text, ManagePage page)
    {
        var button = new Button
        {
            Content = text,
            Tag = "nav",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 2),
            BorderThickness = new Thickness(0),
            FontSize = 13.5,
        };
        button.Click += (_, _) => ShowPage(page);
        _navButtons[page] = button;
        return button;
    }

    /// <summary>自绘标题栏：只剩右上角的关闭按钮，拖动区域由 WM_NCHITTEST 判定。</summary>
    private FrameworkElement BuildTitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 12, 0),
        };

        buttons.Children.Add(CaptionButton("关闭", "M 0 0 L 10 10 M 10 0 L 0 10", () => _host.CloseManage(), isClose: true));
        _captionButtons = buttons;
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
            Width = 36,
            Height = 28,
            MinHeight = 0,
            Padding = new Thickness(0),
            ToolTip = tooltip,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };

        if (isClose)
        {
            button.Tag = "close";
        }

        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>内容区顶部的页面头：这一页的名字和一句说明。</summary>
    private FrameworkElement BuildPageHeader()
    {
        var stack = new StackPanel { Margin = new Thickness(28, 8, 28, 18) };

        _pageTitle.FontSize = 22;
        _pageTitle.FontWeight = FontWeights.SemiBold;
        _pageTitle.Foreground = _palette.StrongText;
        stack.Children.Add(_pageTitle);

        _pageSubtitle.FontSize = 12;
        _pageSubtitle.Foreground = _palette.DimText;
        _pageSubtitle.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(_pageSubtitle);

        return stack;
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

    // ---- 操作说明 ----

    private FrameworkElement BuildHelpCard()
    {
        var card = new Border
        {
            Width = 540,
            MaxHeight = 540,
            Padding = new Thickness(22, 18, 22, 20),
            Background = _palette.Surface,
            BorderBrush = _palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 28,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.22,
                Color = Colors.Black,
            },
        };
        card.MouseDown += (_, e) => e.Handled = true;

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "操作说明",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.StrongText,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var close = new Button
        {
            Content = "关闭",
            Tag = "ghost",
            MinHeight = 0,
            Padding = new Thickness(10, 4, 10, 4),
            BorderThickness = new Thickness(0),
            FontSize = 12,
        };
        close.Click += (_, _) => CloseHelp();
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        Grid.SetRow(header, 0);
        layout.Children.Add(header);

        var panel = new StackPanel();

        void AddRow(string label, string desc)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var name = new TextBlock
            {
                Text = label,
                Foreground = _palette.DimText,
                FontSize = 12,
                LineHeight = 21,
            };
            Grid.SetColumn(name, 0);
            row.Children.Add(name);

            var detail = new TextBlock
            {
                Text = desc,
                Foreground = _palette.Text,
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

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel,
        };
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);

        card.Child = layout;
        return card;
    }

    private void OpenHelp()
    {
        CloseServerPanel();
        _helpOverlay.Visibility = Visibility.Visible;
    }

    private void CloseHelp() => _helpOverlay.Visibility = Visibility.Collapsed;

    // ---- 服务端徽章与面板 ----

    /// <summary>
    /// 徽章常驻侧栏底部，面板从它上方展开——不是弹窗：
    /// 这个窗口本身就是管理界面，再叠一层模态只会让「改个地址」变成一件要思考的事。
    /// </summary>
    private FrameworkElement BuildServerPanel()
    {
        _serverDot.Width = 8;
        _serverDot.Height = 8;
        _serverDot.VerticalAlignment = VerticalAlignment.Center;

        _serverLabel.VerticalAlignment = VerticalAlignment.Center;
        _serverLabel.Margin = new Thickness(8, 0, 0, 0);
        _serverLabel.FontSize = 12;
        _serverLabel.Foreground = _palette.DimText;

        var badgeContent = new StackPanel { Orientation = Orientation.Horizontal };
        badgeContent.Children.Add(_serverDot);
        badgeContent.Children.Add(_serverLabel);
        _serverBadge.Content = badgeContent;
        _serverBadge.Tag = "nav";
        _serverBadge.HorizontalAlignment = HorizontalAlignment.Stretch;
        _serverBadge.HorizontalContentAlignment = HorizontalAlignment.Left;
        _serverBadge.Padding = new Thickness(10, 8, 10, 8);
        _serverBadge.MinHeight = 0;
        _serverBadge.BorderThickness = new Thickness(0);
        _serverBadge.ToolTip = "Legado 服务端连接状态";
        _serverBadge.Click += (_, _) => ToggleServerPanel();

        _serverDetail.Foreground = _palette.DimText;
        _serverDetail.FontSize = 12;
        _serverDetail.LineHeight = 18;
        _serverDetail.TextWrapping = TextWrapping.Wrap;
        _serverDetail.Margin = new Thickness(0, 4, 0, 0);

        _serverAddress.Foreground = _palette.Text;
        _serverAddress.Margin = new Thickness(0, 12, 0, 0);
        _serverAddress.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                _ = RunServerActionAsync(save: true);
            }
        };

        _serverError.Foreground = _palette.Warning;
        _serverError.FontSize = 12;
        _serverError.TextWrapping = TextWrapping.Wrap;
        _serverError.Margin = new Thickness(0, 8, 0, 0);
        _serverError.Visibility = Visibility.Collapsed;

        _serverTest.Content = "测试连接";
        _serverTest.Margin = new Thickness(0, 0, 8, 0);
        _serverTest.Click += (_, _) => _ = RunServerActionAsync(testDraft: true);

        _serverSave.Content = "保存";
        _serverSave.Tag = "primary";
        _serverSave.Margin = new Thickness(0, 0, 8, 0);
        _serverSave.Click += (_, _) => _ = RunServerActionAsync(save: true);

        _serverRetry.Content = "重连";
        _serverRetry.Click += (_, _) => _ = RunServerActionAsync();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(_serverTest);
        buttons.Children.Add(_serverSave);
        buttons.Children.Add(_serverRetry);

        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = "Legado 服务端",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = _palette.StrongText,
        });
        body.Children.Add(_serverDetail);
        body.Children.Add(_serverAddress);
        body.Children.Add(_serverError);
        body.Children.Add(buttons);
        _serverPanel.Child = body;

        _serverPanel.Width = 360;
        _serverPanel.Padding = new Thickness(18, 16, 18, 18);
        _serverPanel.Background = _palette.Surface;
        _serverPanel.BorderBrush = _palette.Border;
        _serverPanel.BorderThickness = new Thickness(1);
        _serverPanel.CornerRadius = new CornerRadius(12);
        _serverPanel.HorizontalAlignment = HorizontalAlignment.Left;
        _serverPanel.VerticalAlignment = VerticalAlignment.Bottom;
        _serverPanel.Margin = new Thickness(12, 0, 0, 96);
        _serverPanel.Visibility = Visibility.Collapsed;
        _serverPanel.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 24,
            ShadowDepth = 6,
            Direction = 270,
            Opacity = 0.18,
            Color = Colors.Black,
        };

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
