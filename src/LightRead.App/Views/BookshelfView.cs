using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightRead.App.Services;
using LightRead.Core.Legado;

namespace LightRead.App.Views;

/// <summary>书架页：只读地列出服务端书架，按书名或作者本地过滤，点一本就开始读。</summary>
internal sealed class BookshelfView : Grid
{
    // 这几个是调色板里的共享画刷实例：换主题时它们自己变色，这里不用管。
    private readonly Brush Text;
    private readonly Brush Dim;
    private readonly Brush CoverBack;
    private readonly Brush _surface;
    private readonly Brush _border;

    private readonly AppHost _host;
    private readonly TextBox _search = new();
    private readonly TextBlock _placeholder = new();
    private readonly TextBlock _status = new();
    private readonly StackPanel _rows = new();

    private IReadOnlyList<Book> _books = [];
    private bool _loading;
    private readonly Button _refresh = new();
    private readonly Button _goToSettings = new();

    public BookshelfView(AppHost host, ManagePalette palette)
    {
        _host = host;
        Text = palette.Text;
        Dim = palette.DimText;
        CoverBack = palette.CoverPlaceholder;
        _surface = palette.Surface;
        _border = palette.Border;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _search.Padding = new Thickness(6, 4, 6, 4);
        _search.TextChanged += (_, _) =>
        {
            // 提示字只在空着的时候现身，所以跟着文字一起更新。
            _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RenderRows();
        };

        // 空搜索框就是个白框，说不出自己是干什么的。补一句提示字，顺便把
        // "按什么搜"讲明白——这里的过滤确实书名和作者都认。
        _placeholder.Text = "搜索书名或作者";
        _placeholder.Foreground = Dim;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        // 窗口窄到放不下这句时收成省略号，而不是溢出搜索框。
        _placeholder.TextTrimming = TextTrimming.CharacterEllipsis;
        // 只负责看：不接鼠标，点在提示字上照样聚焦到输入框。
        _placeholder.IsHitTestVisible = false;
        // 左沿对齐输入框里文字的起点：1 的边框 + 6 的内边距。
        _placeholder.Margin = new Thickness(7, 0, 0, 0);

        // 提示字叠在输入框上，两者共用同一格。
        var searchLayer = new Grid();
        searchLayer.Children.Add(_search);
        searchLayer.Children.Add(_placeholder);
        SetColumn(searchLayer, 0);
        header.Children.Add(searchLayer);

        _refresh.Content = "刷新";
        _refresh.Margin = new Thickness(6, 0, 0, 0);
        _refresh.Click += (_, _) => _ = RefreshAsync();
        SetColumn(_refresh, 1);
        header.Children.Add(_refresh);

        SetRow(header, 0);
        Children.Add(header);

        _status.Foreground = Dim;
        _status.Margin = new Thickness(0, 0, 0, 6);
        SetRow(_status, 1);
        Children.Add(_status);

        // 「前往设置」属于那条提示，所以跟在提示下面，而不是挤在搜索栏旁边。
        _goToSettings.Content = "前往设置";
        _goToSettings.HorizontalAlignment = HorizontalAlignment.Left;
        _goToSettings.Margin = new Thickness(0, 2, 0, 8);
        _goToSettings.Visibility = Visibility.Collapsed;
        _goToSettings.Click += (_, _) => _host.OpenManage(ManagePage.Settings);
        SetRow(_goToSettings, 2);
        Children.Add(_goToSettings);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Content = _rows;
        SetRow(scroll, 3);
        Children.Add(scroll);
    }

    public async Task RefreshAsync()
    {
        if (_loading)
        {
            return;
        }

        // 没填地址就别去请求了——那只会换回一条"还没有设置 web 地址"的错误，
        // 不如直接告诉人去哪儿填，并给一个跳过去的按钮。
        if (string.IsNullOrWhiteSpace(_host.Behavior.ServerAddress))
        {
            _books = [];
            _rows.Children.Clear();
            _status.Text = "尚未配置服务端地址。";
            _search.IsEnabled = false;
            _refresh.Visibility = Visibility.Collapsed;
            _goToSettings.Visibility = Visibility.Visible;

            return;
        }

        _search.IsEnabled = true;
        _refresh.Visibility = Visibility.Visible;
        _goToSettings.Visibility = Visibility.Collapsed;

        _loading = true;
        try
        {
            _status.Text = "正在读取书架……";
            var result = await _host.FetchBookshelfAsync();

            if (!result.IsSuccess || result.Value is null)
            {
                // 和"没填地址"用同一套表达：说清楚原因，并给一个去设置页的入口。
                // 区别是这里保留「刷新」——地址可能是对的，只是服务暂时没开。
                _books = [];
                _rows.Children.Clear();
                _status.Text = $"读不到书架：{result.ErrorMessage}";
                _search.IsEnabled = false;
                _refresh.Visibility = Visibility.Visible;
                _goToSettings.Visibility = Visibility.Visible;
                return;
            }

            _books = result.Value;
            // 装载成功就不报数了：书就摆在眼前，再写一句"书架上有 N 本书"是噪音。
            // 空书架那句要留——否则整页空白，看不出是"没有书"还是"没加载"。
            // 空着就把整行收起来。原来只清文字、行还在，它自己的 margin
            // 加上表头的下边距，就在搜索框和卡片之间留出一道空隙。
            _status.Text = _books.Count == 0 ? "服务端书架上还没有书" : string.Empty;
            _status.Visibility = string.IsNullOrEmpty(_status.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;
            RenderRows();
            await LoadCoversAsync();
        }
        finally
        {
            _loading = false;
        }
    }

    private void RenderRows()
    {
        _rows.Children.Clear();
        var keyword = _search.Text.Trim();
        var visible = keyword.Length == 0
            ? _books
            : _books.Where(b =>
                b.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                b.Author.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();

        if (visible.Count == 0)
        {
            _rows.Children.Add(new TextBlock { Text = "没有匹配的书", Foreground = Dim, Margin = new Thickness(4) });
            return;
        }

        foreach (var book in visible)
        {
            _rows.Children.Add(BuildRow(book));
        }
    }

    private UIElement BuildRow(Book book)
    {
        // 做成卡片：有底色、细描边、圆角（按钮模板自带）、行间留白。
        // 之前是一排紧贴的无底色按钮，整页看起来就是一大片挤在一起的文字。
        var row = new Button
        {
            Background = _surface,
            BorderBrush = _border,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8),
        };

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cover = new Border
        {
            Width = 48,
            Height = 64,
            Background = CoverBack,
            CornerRadius = new CornerRadius(6),
            Child = new TextBlock
            {
                Text = book.Name.Length > 0 ? book.Name[..1] : "?",
                Foreground = Text,
                FontSize = 21,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Tag = book,
        };
        SetColumn(cover, 0);
        layout.Children.Add(cover);

        var info = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = book.Name,
            Foreground = Text,
            FontSize = 15,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = book.Author,
            Foreground = Dim,
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = $"读到 {book.DurChapterTitle}（{book.DurChapterIndex + 1}/{book.TotalChapterNum}）",
            Foreground = Dim,
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = $"最新 {book.LatestChapterTitle}",
            Foreground = Dim,
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        SetColumn(info, 1);
        layout.Children.Add(info);

        row.Content = layout;
        row.Click += (_, _) => _ = _host.OpenBookAsync(book);
        return row;
    }

    private async Task LoadCoversAsync()
    {
        // 串行取封面：那个服务本来就脆，别一下子并发几十个请求。
        foreach (var child in _rows.Children.OfType<Button>())
        {
            if (child.Content is not Grid layout ||
                layout.Children.OfType<Border>().FirstOrDefault() is not { } cover ||
                cover.Tag is not Book book ||
                string.IsNullOrWhiteSpace(book.CoverUrl))
            {
                continue;
            }

            var result = await _host.FetchCoverAsync(book.CoverUrl);
            if (!result.IsSuccess || result.Value is null || result.Value.Length == 0)
            {
                continue;
            }

            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(result.Value);
                image.EndInit();
                image.Freeze();
                // 用 ImageBrush 当背景而不是塞一个 Image 子元素：这样圆角才裁得到图。
                cover.Child = null;
                cover.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            }
            catch (NotSupportedException)
            {
                // 拿不到封面就继续显示书名首字方块，不出现破图。
            }
        }
    }
}
