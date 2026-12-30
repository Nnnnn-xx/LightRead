using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LightRead.App.Services;
using LightRead.Core.Legado;
using LightRead.Core.Sources;

namespace LightRead.App.Views;

/// <summary>书架页：列出 web 书架与本地书，按书名或作者本地过滤，点一本就开始读。</summary>
internal sealed class BookshelfView : Grid
{
    /// <summary>封面格子的尺寸。</summary>
    private const double CoverWidth = 52;
    private const double CoverHeight = 72;

    // 这几个是调色板里的共享画刷实例：换主题时它们自己变色，这里不用管。
    private readonly Brush Text;
    private readonly Brush Dim;
    private readonly Brush Strong;
    private readonly Brush CoverBack;
    private readonly Brush Badge;
    private readonly Brush _surface;
    private readonly Brush _border;
    private readonly Brush _accent;

    private readonly AppHost _host;
    private readonly TextBox _search = new();
    private readonly TextBlock _placeholder = new();
    /// <summary>搜索输入去抖：连续敲字时只在停顿后重建一次行控件。</summary>
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly TextBlock _status = new();
    private readonly StackPanel _rows = new();

    private IReadOnlyList<ShelfEntry> _books = [];
    /// <summary>这一次刷新的取消牌。新的刷新会把它按掉，于是旧的那一腿不再往界面上写。</summary>
    private CancellationTokenSource? _refreshCancellation;
    private readonly Button _refresh = new();
    private readonly Button _import = new();

    private readonly Brush _warning;

    private readonly StackPanel _tabs = new();
    // 标签只往里加、只整条遍历，从不按键取，所以是列表不是字典。
    private readonly List<(BookSourceKind? Kind, Button Button, Border Underline)> _tabButtons = [];
    /// <summary>当前来源过滤；null 表示不过滤，与「全部」那个标签对应。</summary>
    private BookSourceKind? _filter;
    private readonly Button _goToSettings = new();

    public BookshelfView(AppHost host, ManagePalette palette)
    {
        _host = host;
        Text = palette.Text;
        Dim = palette.DimText;
        Strong = palette.StrongText;
        CoverBack = palette.CoverPlaceholder;
        Badge = palette.Badge;
        _surface = palette.Surface;
        _border = palette.Border;
        _warning = palette.Warning;
        _accent = palette.Accent;

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            RenderRows();
        };
        _search.TextChanged += (_, _) =>
        {
            // 提示字只在空着的时候现身，所以跟着文字一起更新。
            _placeholder.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        // 左侧给放大镜图标让出位置。
        _search.Padding = new Thickness(30, 6, 10, 6);

        var searchIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 10.5 6 A 4.5 4.5 0 1 1 1.5 6 A 4.5 4.5 0 1 1 10.5 6 M 9.4 9.4 L 12.6 12.6"),
            Stroke = Dim,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.None,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, 9, 0, 0),
            IsHitTestVisible = false,
        };

        // 空搜索框就是个白框，说不出自己是干什么的。补一句提示字，顺便把
        // "按什么搜"讲明白——这里的过滤确实书名和作者都认。
        _placeholder.Text = "搜索书名或作者";
        _placeholder.Foreground = Dim;
        _placeholder.FontSize = 13;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.TextTrimming = TextTrimming.CharacterEllipsis;
        _placeholder.IsHitTestVisible = false;
        // 左沿对齐输入框里文字的起点：1 的边框 + 30 的左内边距。
        _placeholder.Margin = new Thickness(31, 0, 0, 0);

        // 提示字与图标叠在输入框上，共用同一格。
        var searchLayer = new Grid();
        searchLayer.Children.Add(_search);
        searchLayer.Children.Add(searchIcon);
        searchLayer.Children.Add(_placeholder);

        // 搜索框下面挂一行来源标签。只有一类书源时整行收起来——没有可筛的东西。
        var searchColumn = new StackPanel();
        searchColumn.Children.Add(searchLayer);
        searchColumn.Children.Add(BuildFilterTabs());
        SetColumn(searchColumn, 0);
        header.Children.Add(searchColumn);

        _refresh.Content = "刷新";
        _refresh.Margin = new Thickness(8, 0, 0, 0);
        _refresh.Click += (_, _) => _ = RefreshAsync();

        _import.Content = "导入";
        _import.Tag = "primary";
        _import.Margin = new Thickness(8, 0, 0, 0);
        _import.Click += (_, _) => _ = ImportAsync();

        // 按钮默认纵向拉伸，而这一行的行高由「搜索框 + 过滤标签条」共同决定：标签条一出现，
        // 两个按钮就会被拉得比输入框高出一截。顶部对齐让它们保持自身高度，与搜索框齐平。
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
        };
        actions.Children.Add(_import);
        actions.Children.Add(_refresh);
        SetColumn(actions, 1);
        header.Children.Add(actions);

        // 拖文件到书架页就能导入，和「导入」按钮走同一条路。
        AllowDrop = true;
        DragOver += OnDragOver;
        Drop += OnDrop;

        SetRow(header, 0);
        Children.Add(header);

        _status.Foreground = Dim;
        _status.FontSize = 12;
        _status.Margin = new Thickness(2, 10, 2, 8);
        _status.TextWrapping = TextWrapping.Wrap;
        SetRow(_status, 1);
        Children.Add(_status);

        // 「前往设置」属于那条提示，所以跟在提示下面，而不是挤在搜索栏旁边。
        _goToSettings.Content = "配置服务端";
        _goToSettings.FontSize = 12;
        _goToSettings.Padding = new Thickness(12, 6, 12, 6);
        _goToSettings.MinHeight = 0;
        _goToSettings.HorizontalAlignment = HorizontalAlignment.Left;
        _goToSettings.Margin = new Thickness(0, 0, 0, 10);
        _goToSettings.Visibility = Visibility.Collapsed;
        // 服务端地址住在侧栏底部那颗徽章的面板里，展开在管理窗那一层。
        _goToSettings.Click += (_, _) => _host.Manage?.OpenServerPanel();
        SetRow(_goToSettings, 2);
        Children.Add(_goToSettings);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _rows.Margin = new Thickness(0, 12, 0, 0);
        scroll.Content = _rows;
        SetRow(scroll, 3);
        Children.Add(scroll);
    }

    public async Task RefreshAsync()
    {
        // 这一次刷新顶掉上一次。地址刚换过时，在途的那一腿取的是旧地址的书；
        // 让它把结果追加进来，就是把两个服务端的书架混在一起。
        _refreshCancellation?.Cancel();
        _refreshCancellation = new CancellationTokenSource();
        var token = _refreshCancellation.Token;

        _search.IsEnabled = true;
        _refresh.Visibility = Visibility.Visible;

        try
        {
            // 本地这一路永远是内存里的事，先把它画出来。
            _status.Text = "正在读取本地书……";
            var local = await _host.FetchLocalShelfAsync();
            _books = local;
            UpdateStatus();
            RenderRows();

            // web 那一路慢，而且可能失败。失败归徽章，不归这个列表——
            // 列表永远是「实际拿到了什么」，不必替服务端道歉。
            var (web, _) = await _host.FetchWebShelfAsync(token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _books = [.. local, .. web];
            UpdateStatus();
            RenderRows();
            await LoadCoversAsync(token);
        }
        catch (OperationCanceledException)
        {
            // 被更新的一次刷新顶掉了，正常收场。
        }
    }

    /// <summary>后台落盘结果变化时由管理窗调进来，只刷状态行。</summary>
    public void UpdateSaveStatus() => UpdateStatus();

    /// <summary>
    /// 状态行只说「列表本身」的事。服务端好不好由徽章负责。
    /// </summary>
    private void UpdateStatus()
    {
        // 配置或阅读记录写不进去排在最前面：那是唯一一种「界面一切正常、但你改什么都不会留下」的状态。
        var saveFailed = _host.LastSaveFailed;

        if (saveFailed)
        {
            _status.Text = $"写入失败：{_host.LastSaveError}";
        }
        // 其次是索引重建那句话：用户刚经历「书全不见了」，这一句是他唯一能看到的解释。
        else if (_host.LibraryNote.Length > 0)
        {
            _status.Text = _host.LibraryNote;
        }
        else if (_books.Count > 0)
        {
            // 书就摆在眼前，再写一句「书架上有 N 本书」是噪音。
            _status.Text = string.Empty;
        }
        else
        {
            _status.Text = "书架为空。可通过「导入」添加本地书，或在侧栏底部配置服务端。";
        }

        _status.Foreground = saveFailed ? _warning : Dim;

        _status.Visibility = string.IsNullOrEmpty(_status.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        // 只在书架空着的时候摆这条入口，免得挤在列表上方。
        _goToSettings.Visibility = _books.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RenderRows()
    {
        _rows.Children.Clear();
        UpdateTabs();
        var visible = ShelfQuery.Apply(_books, _filter, _search.Text);
        if (visible.Count == 0)
        {
            // 空着也分几种「空」，该说什么由 ShelfQuery 定：书架本来就没书时它给空串
            // （为什么没书，上面那行状态已经讲了），不再一律说「没有匹配的书」。
            var message = ShelfQuery.EmptyMessage(_books, _search.Text);
            if (message.Length > 0)
            {
                _rows.Children.Add(new TextBlock
                {
                    Text = message,
                    Foreground = Dim,
                    FontSize = 13,
                    Margin = new Thickness(4, 24, 4, 24),
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            return;
        }

        foreach (var entry in visible)
        {
            _rows.Children.Add(BuildRow(entry));
        }
    }

    private UIElement BuildRow(ShelfEntry entry)
    {
        var book = entry.Book;

        // 做成卡片：有底色、细描边、圆角、行间留白；悬停时描边收紧。
        var row = new Button
        {
            Background = _surface,
            BorderBrush = _border,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14),
            Margin = new Thickness(0, 0, 0, 8),
            Tag = "card",
        };

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 没有封面的书拿书名当图标：前几个字、断成几行。取舍在 CoverLabel 里（那边有测试）。
        var caption = CoverLabel.Lines(book.Name);

        var cover = new Border
        {
            Width = CoverWidth,
            Height = CoverHeight,
            Background = CoverBack,
            CornerRadius = new CornerRadius(4),
            Child = new TextBlock
            {
                Text = string.Join('\n', caption),
                Foreground = Text,
                // 一行三个字时是 14；两个字、一个字的书名也按这个排会在格子里缩成一小团，
                // 所以按最长那行反推字号，上限 20。
                FontSize = Math.Min(20, 44.0 / Math.Max(1, caption.Max(line => line.Length))),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Tag = book,
        };
        SetColumn(cover, 0);
        layout.Children.Add(cover);

        var info = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        // 标题行用 Grid 而不是横向 StackPanel：星号列会把宽度让给省略号，
        // 超长书名不会把标签顶出卡片。
        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = book.Name,
            Foreground = Strong,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetColumn(title, 0);
        titleRow.Children.Add(title);

        var badge = new Border
        {
            // 单色体系里不再用色相分来源：中性的小标签，文字自己说清楚。
            Background = Badge,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = entry.Kind == BookSourceKind.Local ? "本地" : "web",
                Foreground = Dim,
                FontSize = 10.5,
            },
        };
        SetColumn(badge, 1);
        titleRow.Children.Add(badge);
        info.Children.Add(titleRow);

        info.Children.Add(new TextBlock
        {
            Text = book.Author,
            Foreground = Dim,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = $"读到 {book.DurChapterTitle}（{book.DurChapterIndex + 1}/{book.TotalChapterNum}）",
            Foreground = Text,
            FontSize = 12,
            Margin = new Thickness(0, 4, 0, 0),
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

        if (entry.Kind == BookSourceKind.Local)
        {
            var remove = new Button
            {
                Content = "移除",
                Tag = "ghost",
                Foreground = Dim,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                MinHeight = 0,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
            };

            remove.Click += (_, e) =>
            {
                // 别让这次点击继续冒泡到整行——那样会顺手把这本书打开。
                e.Handled = true;
                _ = RemoveAsync(entry.Book);
            };

            SetColumn(remove, 2);
            layout.Children.Add(remove);
        }

        row.Content = layout;
        row.Click += (_, _) => _ = _host.OpenBookAsync(entry);
        return row;
    }

    private async Task ImportAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入本地书",
            Filter = "文本与电子书|*.txt;*.epub|所有文件|*.*",
            Multiselect = true,
        };

        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
        {
            return;
        }

        await ImportPathsAsync(dialog.FileNames);
    }

    /// <summary>「全部 / web / 本地」。两类书源都在时才显示。</summary>
    private StackPanel BuildFilterTabs()
    {
        _tabs.Orientation = Orientation.Horizontal;
        _tabs.Margin = new Thickness(0, 8, 0, 0);
        _tabs.Visibility = Visibility.Collapsed;

        AddTab("全部", null);
        AddTab("web", BookSourceKind.Web);
        AddTab("本地", BookSourceKind.Local);

        return _tabs;
    }

    private void AddTab(string text, BookSourceKind? kind)
    {
        var button = new Button
        {
            Content = text,
            Tag = "tab",
            Padding = new Thickness(10, 5, 10, 5),
            MinHeight = 0,
            FontSize = 12,
            Margin = new Thickness(0, 0, 2, 0),
        };

        // 选中态用一条下划线标出来，和设置页的标签是同一套语言。
        var underline = new Border
        {
            Height = 2,
            Background = _accent,
            CornerRadius = new CornerRadius(1),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 10, 1),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        button.Click += (_, _) =>
        {
            _filter = kind;
            RenderRows();
        };

        var cell = new Grid();
        cell.Children.Add(button);
        cell.Children.Add(underline);
        _tabButtons.Add((kind, button, underline));
        _tabs.Children.Add(cell);
    }

    /// <summary>
    /// 标签条的显隐与高亮。只有一类书源时顺手把过滤收回「全部」——
    /// 否则服务端一断，还停在「本地」标签上的人会看到一个莫名其妙的空书架。
    /// </summary>
    private void UpdateTabs()
    {
        var show = ShelfQuery.HasBothKinds(_books);
        if (!show)
        {
            _filter = null;
        }

        _tabs.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (kind, button, underline) in _tabButtons)
        {
            var selected = kind == _filter;
            // 选中态交给样式里的 Tag 触发器，悬停反馈才不会被本地值盖掉。
            button.Tag = selected ? "tab-selected" : "tab";
            underline.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 移除一本本地书。**只删书库里那份拷贝**——原始文件从头到尾没被程序写过；
    /// 这一点要写在确认框里，否则没人敢点。
    /// </summary>
    private async Task RemoveAsync(Book book)
    {
        var answer = MessageBox.Show(
            Window.GetWindow(this),
            $"从书库移除《{book.Name}》？" + Environment.NewLine + Environment.NewLine +
            "只删除书库中的拷贝，原始文件不受影响。",
            "移除本地书",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.OK)
        {
            return;
        }

        _host.RemoveLocalBook(book.BookUrl);
        await RefreshAsync();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        _ = ImportPathsAsync(paths);
    }

    /// <summary>导入的共用入口：文件选择器与拖拽走同一条路，结果也照同一套报。</summary>
    private async Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        _status.Visibility = Visibility.Visible;
        _status.Text = "正在导入……";

        var outcome = await _host.ImportLocalBooksAsync(paths);

        ReportImportOutcome(outcome);
        await RefreshAsync();
    }

    /// <summary>
    /// 逐条报。已经存在的不算失败，格式不支持也不是出错——三种结果要分得开，
    /// 否则「已存在」会被说成「没进来」。
    /// </summary>
    private void ReportImportOutcome(ImportOutcome outcome)
    {
        var imported = outcome.Results.Count(r => r.Status == ImportStatus.Imported);
        var present = outcome.Results.Count(r => r.Status == ImportStatus.AlreadyPresent);
        var problems = outcome.Results
            .Where(r => r.Status is ImportStatus.Failed or ImportStatus.Rejected)
            .ToList();

        var parts = new List<string>();
        if (imported > 0)
        {
            parts.Add($"已导入 {imported} 本");
        }

        if (present > 0)
        {
            parts.Add($"{present} 本已存在");
        }

        if (problems.Count > 0)
        {
            parts.Add($"{problems.Count} 本没进来：" +
                string.Join("；", problems.Select(f => $"{f.Title}（{f.Message}）")));
        }

        var noted = outcome.Results.Count(r => r.Note.Length > 0);
        if (noted > 0)
        {
            parts.Add($"{noted} 本没识别到章节，已按固定长度切分");
        }

        _status.Visibility = Visibility.Visible;
        _status.Text = string.Join("，", parts);
    }

    private async Task LoadCoversAsync(CancellationToken cancellationToken)
    {
        // 先抄一份快照再进循环。这一趟要跨越几十次 await，而 _rows 随时会被重画——
        // 下一次刷新、搜索框敲一个字、切一下标签，都会走 RenderRows() → Children.Clear()。
        // 直接枚举 _rows.Children，await 回来那一步的 MoveNext 就撞上「集合已更改」；
        // 而 RefreshAsync 是 fire-and-forget 起来的，异常没人观察，最后只能以未观察异常的
        // 身份写进 crash.log（2026-09-18 那条就是这个）。
        // 快照里的行即使已经被换掉也不要紧：往一个已经脱离视觉树的 Border 上贴封面，
        // 结果只是那张图没人看得见。
        var rows = _rows.Children.OfType<Button>().ToList();

        // 串行取封面：那个服务本来就脆，别一下子并发几十个请求。
        foreach (var child in rows)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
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
