using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using LightRead.App.Interop;
using LightRead.App.Services;
using LightRead.Core.Config;
using LightRead.Core.Rules;

namespace LightRead.App.Views;

/// <summary>目录里的一行。放在顶层是因为它要参与数据绑定，绑定要求属性公开可见。</summary>
internal sealed record ChapterRow(int Index, string Title, bool IsCurrent);

/// <summary>目录规则弹层里的一行。</summary>
internal sealed record RuleRow(long? Id, string Title, bool IsCurrent);

/// <summary>
/// 目录层：覆盖整个阅读窗的章节列表，从阅读页菜单进入。
///
/// 它长在阅读窗里而不是管理窗里，所以配色走<b>外观配置</b>（跟正文一致，才不破坏伪装），
/// 不是管理窗那套调色板。
///
/// 列表用 ListBox + ItemsSource 走虚拟化：一本书可能有一千多章，逐行建控件会卡。
/// 行模板里的颜色是注入进去的一次性字面量，换配色时整块重建模板——不这么做的话，
/// 画刷一旦进了模板就会被 WPF 冻住（和隐式样式那次是同一个坑）。
/// </summary>
internal sealed class ChapterListOverlay : Grid
{
    /// <summary>
    /// 列表行的模板，章节列表与规则弹层共用。两处只有一处差别：标题长过一行时
    /// 收成省略号（章节）还是换行（规则——规则名后面跟着示例，收起就看不到该看的部分）。
    /// </summary>
    private const string RowTemplateSource = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Row" Background="Transparent" CornerRadius="6" Padding="12,7">
            <TextBlock Text="{Binding Title}"
                       Foreground="__FG__"
                       __OVERFLOW__ />
          </Border>
          <DataTemplate.Triggers>
            <DataTrigger Binding="{Binding IsCurrent}" Value="True">
              <Setter TargetName="Row" Property="Background" Value="__CURRENT__" />
            </DataTrigger>
          </DataTemplate.Triggers>
        </DataTemplate>
        """;

    private readonly AppHost _host;
    private readonly Action _onClose;
    private readonly TextBox _search = new();
    private readonly TextBlock _status = new();
    private readonly ListBox _list = new();
    private readonly Button _close = new();
    private readonly Button _locate = new();
    private readonly Button _rule = new();

    private Grid? _ruleLayer;
    private ResourceDictionary? _controls;

    private readonly SolidColorBrush _background = new();
    private readonly SolidColorBrush _foreground = new();
    private readonly SolidColorBrush _dim = new();
    private readonly SolidColorBrush _current = new();
    private readonly SolidColorBrush _input = new();
    private readonly SolidColorBrush _hover = new();

    private List<ChapterRow> _rows = [];

    /// <summary>
    /// 搜索框与「返回」按钮的模板。颜色用占位符注入：模板里的画刷会被 WPF 冻结、之后改不动，
    /// 所以每次换配色都重建一份（与章节行模板同一套路子）。
    /// </summary>
    private const string ControlsSource = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <ControlTemplate x:Key="SearchBox" TargetType="TextBox">
            <Border x:Name="Bd" CornerRadius="8"
                    Background="__INPUT__" BorderBrush="__DIM__" BorderThickness="1">
              <!-- 不在这里接 Padding：TextBoxBase 自己会把 Padding 给内容宿主，
                   再接一次就是上下左右各叠两倍（搜索框会被撑得比同排按钮高一截）。 -->
              <ScrollViewer x:Name="PART_ContentHost"
                            VerticalAlignment="Center" />
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="Bd" Property="BorderBrush" Value="__FG__" />
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>

          <ControlTemplate x:Key="FlatButton" TargetType="Button">
            <Border x:Name="Bd" CornerRadius="8"
                    Background="__BG__" BorderBrush="__DIM__" BorderThickness="1">
              <ContentPresenter Margin="{TemplateBinding Padding}"
                                HorizontalAlignment="Center"
                                VerticalAlignment="Center" />
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="__HOVER__" />
              </Trigger>
              <Trigger Property="IsPressed" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="__CURRENT__" />
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>

          <Style x:Key="RowItem" TargetType="ListBoxItem">
            <Setter Property="Foreground" Value="__FG__" />
            <Setter Property="Padding" Value="0" />
            <Setter Property="Margin" Value="0,1" />
            <Setter Property="HorizontalContentAlignment" Value="Stretch" />
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="ListBoxItem">
                  <Border x:Name="Bd" CornerRadius="6" Background="Transparent">
                    <ContentPresenter />
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True">
                      <Setter TargetName="Bd" Property="Background" Value="__HOVER__" />
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
        </ResourceDictionary>
        """;

    public ChapterListOverlay(AppHost host, Action onClose)
    {
        _host = host;
        _onClose = onClose;

        Background = _background;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Margin = new Thickness(18, 16, 18, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _search.Padding = new Thickness(10, 6, 10, 6);
        _search.FontSize = 13;
        _search.BorderThickness = new Thickness(1);
        _search.TextChanged += (_, _) => ApplyFilter();
        SetColumn(_search, 0);
        header.Children.Add(_search);

        _rule.Content = "目录规则";
        _rule.Padding = new Thickness(12, 6, 12, 6);
        _rule.Margin = new Thickness(8, 0, 0, 0);
        _rule.FontSize = 13;
        _rule.BorderThickness = new Thickness(1);
        _rule.Visibility = Visibility.Collapsed;
        _rule.Click += (_, _) => ShowRulePicker();

        _close.Content = "返回";
        _close.Padding = new Thickness(12, 6, 12, 6);
        _close.Margin = new Thickness(8, 0, 0, 0);
        _close.FontSize = 13;
        _close.BorderThickness = new Thickness(1);
        _close.Click += (_, _) => _onClose();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(_rule);
        actions.Children.Add(_close);
        SetColumn(actions, 1);
        header.Children.Add(actions);

        SetRow(header, 0);
        Children.Add(header);

        _status.FontSize = 11;
        _status.Margin = new Thickness(20, 0, 20, 10);
        SetRow(_status, 1);
        Children.Add(_status);

        _list.BorderThickness = new Thickness(0);
        _list.Background = Brushes.Transparent;
        _list.Margin = new Thickness(12, 0, 12, 0);
        _list.SelectionChanged += OnSelectionChanged;
        SetRow(_list, 2);
        Children.Add(_list);

        // 右下角悬浮的「回到当前章」：目录拖得很远时一点就回来。
        // 与列表同格、加在它之后，所以浮在列表上面。
        _locate.Content = "回到当前章";
        _locate.Padding = new Thickness(14, 7, 14, 7);
        // 右边距让开列表的竖向滚动条（列表右边距 12 + 滚动条 8），按钮不压住轨道。
        _locate.Margin = new Thickness(0, 0, 32, 20);
        _locate.HorizontalAlignment = HorizontalAlignment.Right;
        _locate.VerticalAlignment = VerticalAlignment.Bottom;
        _locate.Click += (_, _) => ScrollToCurrent();
        SetRow(_locate, 2);
        Children.Add(_locate);
    }

    /// <summary>按当前外观配置上色。换配色时行模板也一并重建。</summary>
    public void ApplyAppearance(AppearanceProfile profile)
    {
        var background = ScreenColor.FromHex(profile.Background, Colors.Black);
        var foreground = ScreenColor.FromHex(profile.Foreground, Colors.Gainsboro);

        _background.Color = background;
        _foreground.Color = foreground;
        _input.Color = Blend(background, foreground, 0.10);
        _hover.Color = Blend(background, foreground, 0.18);
        _dim.Color = Blend(background, foreground, 0.55);

        // 当前章那一层浅阴影：取文字颜色压到很低的不透明度。
        _current.Color = Color.FromArgb(0x2E, foreground.R, foreground.G, foreground.B);

        _search.Foreground = _foreground;
        _search.CaretBrush = _foreground;
        _close.Foreground = _foreground;
        _rule.Foreground = _foreground;
        ApplyControlTemplates();
        _status.Foreground = _dim;
        _list.Foreground = _foreground;

        _list.ItemTemplate = BuildTemplate();
        _list.ItemContainerStyle = _controls?["RowItem"] as Style;
    }

    /// <summary>按当前这本书重建章节列表。</summary>
    public void Refresh()
    {
        var catalog = _host.Session.Catalog;
        if (catalog is null)
        {
            _rows = [];
            _list.ItemsSource = null;
            _status.Text = "还没有打开任何书";
            return;
        }

        var current = _host.Session.ChapterIndex;
        _rows = catalog.Chapters
            .Select((chapter, index) => new ChapterRow(index, chapter.Title, index == current))
            .ToList();

        _rule.Visibility = _host.CanChangeTocRule ? Visibility.Visible : Visibility.Collapsed;
        _status.Text = _host.CanChangeTocRule
            ? $"共 {catalog.Count} 章 · 当前第 {current + 1} 章 · 目录规则：{DescribeRule()}"
            : $"共 {catalog.Count} 章 · 当前第 {current + 1} 章";
        ApplyFilter();
    }


    /// <summary>把当前章那一行滚回视野里。</summary>
    private void ScrollToCurrent()
    {
        var current = _rows.FirstOrDefault(row => row.IsCurrent);

        // 搜索关键字把当前章滤掉了：先清掉关键字，ApplyFilter 重建列表时会自动定位。
        if (current is null && !string.IsNullOrEmpty(_search.Text))
        {
            _search.Text = string.Empty;
            return;
        }

        if (current is not null)
        {
            _list.ScrollIntoView(current);
        }
    }

    private void ApplyFilter()
    {
        // 空格分词：输入「739 将残暴」能同时命中这两个词。
        var terms = _search.Text
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var visible = terms.Length == 0
            ? _rows
            : _rows.Where(row => terms.All(term => row.Title.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .ToList();

        _list.ItemsSource = visible;

        var current = visible.FirstOrDefault(row => row.IsCurrent);
        if (current is not null)
        {
            _list.ScrollIntoView(current);
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_list.SelectedItem is not ChapterRow row)
        {
            return;
        }

        _list.SelectedItem = null;
        _onClose();
        _ = _host.GoToChapterAsync(row.Index);
    }

    /// <summary>把当前配色注入模板并套到搜索框与「返回」按钮上。</summary>
    private void ApplyControlTemplates()
    {
        var dictionary = (ResourceDictionary)XamlReader.Parse(
            ControlsSource
                .Replace("__BG__", ScreenColor.ToHex(_background.Color))
                .Replace("__INPUT__", ScreenColor.ToHex(_input.Color))
                .Replace("__DIM__", ScreenColor.ToHex(_dim.Color))
                .Replace("__FG__", ScreenColor.ToHex(_foreground.Color))
                .Replace("__HOVER__", ScreenColor.ToHex(_hover.Color))
                .Replace("__CURRENT__", ScreenColor.ToHex(_current.Color)));

        _controls = dictionary;
        _search.Template = (ControlTemplate)dictionary["SearchBox"];
        _close.Template = (ControlTemplate)dictionary["FlatButton"];
        _locate.Template = (ControlTemplate)dictionary["FlatButton"];
        _rule.Template = (ControlTemplate)dictionary["FlatButton"];
    }

    /// <summary>当前用的目录规则：说清是自动挑的还是手挑的。</summary>
    private string DescribeRule() =>
        _host.CurrentTocRuleName is { Length: > 0 } name
            ? (_host.CurrentTocRuleChoice is null ? $"{name}（自动）" : $"{name}（手动）")
            : "没识别到章节，按固定长度切分";

    /// <summary>
    /// 规则弹层：「自动挑选」加全部内置规则，点一条就换过去。
    /// 换完目录立即重切，阅读位置按全书偏移迁过去。
    /// </summary>
    private void ShowRulePicker()
    {
        RemoveRuleLayer();

        var title = new TextBlock
        {
            Text = "目录规则",
            Foreground = _foreground,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, 0, 0, 6),
        };

        var hint = new TextBlock
        {
            Text = "自动挑选会从「已启用」的规则里挑最合适的一条。换一条之后目录立即重切，阅读位置按全书偏移迁过去。",
            Foreground = _dim,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 10),
        };

        var list = new ListBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = _foreground,
            ItemTemplate = BuildRuleTemplate(),
            ItemContainerStyle = _controls?["RowItem"] as Style,
            ItemsSource = BuildRuleRows(),
        };

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is RuleRow row)
            {
                list.SelectedItem = null;
                _ = ChooseRuleAsync(row.Id);
            }
        };

        var cancel = new Button
        {
            Content = "取消",
            Foreground = _foreground,
            Padding = new Thickness(14, 6, 14, 6),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Template = _controls?["FlatButton"] as ControlTemplate,
        };

        cancel.Click += (_, _) => RemoveRuleLayer();

        var panel = new Grid { Margin = new Thickness(20) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetRow(title, 0);
        SetRow(hint, 1);
        SetRow(list, 2);
        SetRow(cancel, 3);
        panel.Children.Add(title);
        panel.Children.Add(hint);
        panel.Children.Add(list);
        panel.Children.Add(cancel);

        _ruleLayer = new Grid { Background = _background };
        SetRowSpan(_ruleLayer, 3);
        _ruleLayer.Children.Add(panel);
        Children.Add(_ruleLayer);
    }

    /// <summary>「自动挑选」在最前，其余按内置顺序；当前生效的那条标出来。</summary>
    private IReadOnlyList<RuleRow> BuildRuleRows()
    {
        var choice = _host.CurrentTocRuleChoice;

        var rows = new List<RuleRow>
        {
            new(null, "自动挑选", choice is null),
        };

        rows.AddRange(TxtTocRuleSet.BuiltInRules
            .Where(rule => rule.HasPattern)
            .Select(rule => new RuleRow(
                rule.Id,
                rule.Example is { Length: > 0 } example ? $"{rule.Name}　·　{example}" : rule.Name,
                choice == rule.Id)));

        return rows;
    }

    private async Task ChooseRuleAsync(long? ruleId)
    {
        var migrated = await _host.ChangeCurrentTocRuleAsync(ruleId);

        RemoveRuleLayer();
        Refresh();

        if (!migrated)
        {
            _status.Text = "换了目录规则之后原来的位置找不回来了，已经从第 1 章开始";
        }
    }

    private void RemoveRuleLayer()
    {
        if (_ruleLayer is not null)
        {
            Children.Remove(_ruleLayer);
            _ruleLayer = null;
        }
    }

    /// <summary>章节行：一行一章，长标题收成省略号，行高才整齐。</summary>
    private DataTemplate BuildTemplate() => RowTemplate(
        "TextWrapping=\"NoWrap\" TextTrimming=\"CharacterEllipsis\"");

    /// <summary>规则行：换行而不是省略号——规则名后面跟着示例，收起就看不全了。</summary>
    private DataTemplate BuildRuleTemplate() => RowTemplate("TextWrapping=\"Wrap\"");

    private DataTemplate RowTemplate(string overflow) => (DataTemplate)XamlReader.Parse(
        RowTemplateSource
            .Replace("__OVERFLOW__", overflow)
            .Replace("__FG__", ScreenColor.ToHex(_foreground.Color))
            .Replace("__CURRENT__", ScreenColor.ToHex(_current.Color)));

    private static Color Blend(Color background, Color foreground, double amount) => Color.FromRgb(
        (byte)((background.R * (1 - amount)) + (foreground.R * amount)),
        (byte)((background.G * (1 - amount)) + (foreground.G * amount)),
        (byte)((background.B * (1 - amount)) + (foreground.B * amount)));
}
