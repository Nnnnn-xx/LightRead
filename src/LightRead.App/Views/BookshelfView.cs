using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using LightRead.App.Services;
using LightRead.Core.Legado;
using LightRead.Core.Sources;

namespace LightRead.App.Views;

/// <summary>书架页：列出 web 书架与本地书，按书名或作者本地过滤，点一本就开始读。</summary>
internal sealed class BookshelfView : Grid
{
    /// <summary>封面格子的尺寸。</summary>
    private const double CoverWidth = 48;
    private const double CoverHeight = 64;

    // 这几个是调色板里的共享画刷实例：换主题时它们自己变色，这里不用管。
    private readonly Brush Text;
    private readonly Brush Dim;
    private readonly Brush CoverBack;
    private readonly Brush LocalBadge;
    private readonly Brush WebBadge;
    private readonly Brush _surface;
    private readonly Brush _border;

    private readonly AppHost _host;
    private readonly TextBox _search = new();
    private readonly TextBlock _placeholder = new();
    private readonly TextBlock _status = new();
    private readonly StackPanel _rows = new();

    private IReadOnlyList<ShelfEntry> _books = [];
    /// <summary>这一次刷新的取消牌。新的刷新会把它按掉，于是旧的那一腿不再往界面上写。</summary>
    private CancellationTokenSource? _refreshCancellation;
    private readonly Button _refresh = new();
    private readonly Button _import = new();

    private readonly Brush _warning;

    private readonly StackPanel _tabs = new();
    // 三个标签只往里加、只整条遍历，从不按键取，所以是列表不是字典。
    private readonly List<(BookSourceKind? Kind, Button Button)> _tabButtons = [];
    /// <summary>当前来源过滤；null 表示不过滤，与「全部」那个标签对应。</summary>
    private BookSourceKind? _filter;
    private readonly Button _goToSettings = new();

    public BookshelfView(AppHost host, ManagePalette palette)
    {
        _host = host;
        Text = palette.Text;
        Dim = palette.DimText;
        CoverBack = palette.CoverPlaceholder;
        LocalBadge = palette.LocalBadge;
        WebBadge = palette.WebBadge;
        _surface = palette.Surface;
        _border = palette.Border;
        _warning = palette.Warning;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 内边距不在这里另设一份，交给窗口的隐式 TextBox 样式（8,5）：它和「导入 / 刷新」
        // 两个按钮的纵向内边距相同，三者才会落在同一个高度上。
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
        // 左沿对齐输入框里文字的起点：1 的边框 + 8 的内边距。
        _placeholder.Margin = new Thickness(9, 0, 0, 0);

        // 提示字叠在输入框上，两者共用同一格。
        var searchLayer = new Grid();
        searchLayer.Children.Add(_search);
        searchLayer.Children.Add(_placeholder);
        // 搜索框下面挂一行来源标签。只有一类书源时整行收起来——没有可筛的东西。
        var searchColumn = new StackPanel();
        searchColumn.Children.Add(searchLayer);
        searchColumn.Children.Add(BuildFilterTabs());
        SetColumn(searchColumn, 0);
        header.Children.Add(searchColumn);

        _refresh.Content = "刷新";
        _refresh.Margin = new Thickness(6, 0, 0, 0);
        _refresh.Click += (_, _) => _ = RefreshAsync();

        _import.Content = "导入";
        _import.Margin = new Thickness(6, 0, 0, 0);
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
        _status.Margin = new Thickness(0, 0, 0, 6);
        SetRow(_status, 1);
        Children.Add(_status);

        // 「前往设置」属于那条提示，所以跟在提示下面，而不是挤在搜索栏旁边。
        _goToSettings.Content = "配置服务端";
        _goToSettings.HorizontalAlignment = HorizontalAlignment.Left;
        _goToSettings.Margin = new Thickness(0, 2, 0, 8);
        _goToSettings.Visibility = Visibility.Collapsed;
        // 服务端地址住在页面头那颗徽章的面板里，展开在管理窗那一层。
        _goToSettings.Click += (_, _) => _host.Manage?.OpenServerPanel();
        SetRow(_goToSettings, 2);
        Children.Add(_goToSettings);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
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
            // 以前这里得等 web 一起返回，于是「读自己的本地书」被一个远程资源门禁住了：
            // 服务端慢它就白着，服务端没配也得陪着等。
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

    /// <summary>
    /// 状态行只说「列表本身」的事。服务端好不好由徽章负责——这就是把失败从列表里
    /// 拿出来之后得到的简化：以前这一行要同时承担三种意思（索引重建 / 没配地址 / 读不到）。
    /// </summary>
    private void UpdateStatus()
    {
        // 配置或阅读记录写不进去排在最前面：那是唯一一种「界面一切正常、但你改什么都不会留下」的状态。
        // 这条提示原来住在设置页服务端那一栏里，那一栏搬走之后它就没地方待了——
        // 放在书架页比原来更好：这里是人一进来就看得见的地方。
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
            _status.Text = "书架为空。可通过「导入」添加本地书，或在页面头的「服务端」中配置服务端。";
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
                _rows.Children.Add(new TextBlock { Text = message, Foreground = Dim, Margin = new Thickness(4) });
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
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 没有封面的书拿书名当图标：前几个字、断成几行。取舍在 CoverLabel 里（那边有测试）。
        var caption = CoverLabel.Lines(book.Name);

        var cover = new Border
        {
            Width = CoverWidth,
            Height = CoverHeight,
            Background = CoverBack,
            CornerRadius = new CornerRadius(6),
            Child = new TextBlock
            {
                Text = string.Join('\n', caption),
                Foreground = Text,
                // 一行三个字时是 13；两个字、一个字的书名也按这个排会在格子里缩成一小团，
                // 所以按最长那行反推字号，上限 19。（按 char 数算，碰上代理项只会把字号算小
                // 一点，不会溢出。）
                FontSize = Math.Min(19, 40.0 / Math.Max(1, caption.Max(line => line.Length))),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Tag = book,
        };
        SetColumn(cover, 0);
        layout.Children.Add(cover);

        var info = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = book.Name,
            Foreground = Text,
            FontSize = 15,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        titleRow.Children.Add(new Border
        {
            // 两个来源的底色在调色板里（本地偏蓝、web 偏紫），靠色相分开。
            Background = entry.Kind == BookSourceKind.Local ? LocalBadge : WebBadge,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = entry.Kind == BookSourceKind.Local ? "本地" : "web",
                Foreground = Text,
                FontSize = 11,
            },
        });
        info.Children.Add(titleRow);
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

        if (entry.Kind == BookSourceKind.Local)
        {
            var remove = new Button
            {
                Content = "移除",
                Foreground = Dim,
                BorderBrush = _border,
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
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
        _tabs.Margin = new Thickness(0, 6, 0, 0);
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
            Padding = new Thickness(12, 3, 12, 3),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 6, 0),
        };

        button.Click += (_, _) =>
        {
            _filter = kind;
            RenderRows();
        };

        _tabButtons.Add((kind, button));
        _tabs.Children.Add(button);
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

        foreach (var (kind, button) in _tabButtons)
        {
            var selected = kind == _filter;
            button.Background = selected ? _surface : Brushes.Transparent;
            button.BorderBrush = selected ? _border : Brushes.Transparent;
            button.Foreground = selected ? Text : Dim;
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
