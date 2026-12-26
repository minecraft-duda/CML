using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace CML.Wpf.Pages;

// 模组/整合包/资源包文件版本选择窗口（玻璃风格）。 二级分类：先按游戏版本（一级，倒序），Mod/整合包再按加载器（二级，Fabric→Forge→NeoForge 固定顺序， 空分类不显示），列表按发布日期倒序（最新在前）；资源包只有版本一级分类。
public static class FilePickWindow{
    // 展示选择窗口。返回用户选中的项；取消返回 null。loaderOrder 指定加载器分类顺序（null = Fabric→Forge→NeoForge）。
    public static FileItem? Pick(IReadOnlyList<FileItem> items, Window? owner, string[]? loaderOrder = null){
        if(items.Count == 0){
            Toast.Warning("该项目没有可用的版本文件");
            return null;
        }

        FileItem? picked = null;
        var winRef = new Window[1];
        var order = loaderOrder ?? new[] { "fabric", "forge", "neoforge" };

        // 加载器分类显示名
        string LoaderLabel(string l) => l switch
        {
            "optifine" => "OptiFine",
            _ => char.ToUpperInvariant(l[0]) + l[1..],
        };

        // ---------- 分类数据 ----------
        string? selVersion = null;
        string? selLoader = null;
        var hasLoaders = items.Any(i => i.Loaders.Length > 0);

        List<string> AllVersions(){
            var vs = items.SelectMany(i => i.GameVersions).Distinct().ToList();
            vs.Sort((a, b) =>{
                var pa = a.Split('.').Select(s => int.TryParse(s, out var x) ? x : 0).ToArray();
                var pb = b.Split('.').Select(s => int.TryParse(s, out var x) ? x : 0).ToArray();
                for(var i = 0; i < Math.Max(pa.Length, pb.Length); i++){
                    var c = (i < pa.Length ? pa[i] : 0).CompareTo(i < pb.Length ? pb[i] : 0);
                    if(c != 0) return -c; // 新版本在前
                }
                return string.Compare(b, a, StringComparison.Ordinal);
            });
            return vs;
        }

        var chipToggleStyle = Application.Current.Resources["ChipToggle"] as Style;
        var primaryStyle = Application.Current.Resources["PrimaryButton"] as Style;
        var ghostStyle = Application.Current.Resources["GhostButton"] as Style;
        var winBtnStyle = Application.Current.Resources["WindowButton"] as Style;
        var winCloseStyle = Application.Current.Resources["WindowCloseButton"] as Style;
        var cardStyle = Application.Current.Resources["CardLift"] as Style;

        // ---------- 控件 ----------
        var versionChips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var loaderRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var loaderChips = new WrapPanel();
        var fileList = new StackPanel();
        var countText = new TextBlock { Style = R<Style>("TtMeta"), Margin = new Thickness(0, 2, 0, 0) };

        RadioButton MakeChip(string content, object tag, string group, bool isChecked,
            RoutedEventHandler onChecked){
            var rb = new RadioButton
            {
                Content = content, Tag = tag, GroupName = group,
                Style = chipToggleStyle, Margin = new Thickness(0, 0, 6, 6),
            };
            if(isChecked) rb.IsChecked = true; // 先选中再挂事件，避免初始化时重复刷新
            rb.Checked += onChecked;
            return rb;
        }

        void BuildVersionChips(Window win){
            versionChips.Children.Clear();
            var versions = AllVersions();
            if(selVersion is null || !versions.Contains(selVersion)) selVersion = versions.FirstOrDefault();
            foreach(var v in versions)
                versionChips.Children.Add(MakeChip(v, v, "fpv", v == selVersion,
                    (_, _) => { selVersion = v; selLoader = null; BuildLoaderChips(); RefreshList(); }));
        }

        void BuildLoaderChips(){
            loaderChips.Children.Clear();
            if(!hasLoaders || selVersion is null){
                loaderRow.Visibility = Visibility.Collapsed;
                selLoader = null;
                return;
            }
            var present = items.Where(i => i.GameVersions.Contains(selVersion))
                .SelectMany(i => i.Loaders).Distinct().ToList();
            if(present.Count == 0){
                loaderRow.Visibility = Visibility.Collapsed; // 空分类不显示
                selLoader = null;
                return;
            }
            loaderRow.Visibility = Visibility.Visible;
            var ordered = order.Where(present.Contains)
                .Concat(present.Except(order)).ToList();
            if(selLoader is null || !present.Contains(selLoader)) selLoader = ordered.FirstOrDefault();
            foreach(var l in ordered)
                loaderChips.Children.Add(MakeChip(
                    LoaderLabel(l), l, "fpl", l == selLoader,
                    (_, _) => { selLoader = l; RefreshList(); }));
        }

        void RefreshList(){
            fileList.Children.Clear();
            var selected = items
                .Where(i => selVersion is null || i.GameVersions.Contains(selVersion))
                .Where(i => selLoader is null || i.Loaders.Contains(selLoader))
                .OrderByDescending(i => i.Published) // 发布日期倒序（最新在前）
                .ToList();
            countText.Text = $"共 {selected.Count} 个文件";
            foreach(var f in selected) fileList.Children.Add(MakeRow(f));
        }

        Border MakeRow(FileItem f){
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(new TextBlock
            {
                Text = f.VersionLabel, FontSize = 13, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            });
            title.Children.Add(new TextBlock
            {
                Style = R<Style>("TtMeta"), Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Text = f.SizeText,
            });

            var left = new StackPanel();
            left.Children.Add(title);
            left.Children.Add(new TextBlock
            {
                Style = R<Style>("TtMeta"), Margin = new Thickness(0, 2, 0, 0),
                Text = f.File.FileName, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            // 版本描述（changelog）：完整展示，超高可滚动
            if(!string.IsNullOrWhiteSpace(f.Changelog)){
                var changelog = new TextBlock
                {
                    Style = R<Style>("TtCaption"), Margin = new Thickness(0, 4, 0, 0),
                    Text = f.Changelog,
                };
                left.Children.Add(new ScrollViewer
                {
                    MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Margin = new Thickness(0, 0, 4, 0), Content = changelog,
                });
            }

            var date = new TextBlock
            {
                Style = R<Style>("TtMeta"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0), Text = f.DateText,
            };
            var btn = new Button
            {
                Style = primaryStyle, Content = "下载", Padding = new Thickness(16, 6, 16, 6),
                FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Tag = f,
            };
            btn.Click += (_, _) => { picked = f; winRef[0].DialogResult = true; };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(left, 0);
            Grid.SetColumn(date, 1);
            Grid.SetColumn(btn, 2);
            grid.Children.Add(left);
            grid.Children.Add(date);
            grid.Children.Add(btn);

            return new Border { Style = cardStyle, Padding = new Thickness(14, 10, 14, 10), Child = grid };
        }

        // ---------- 窗口组装 ----------
        var closeBtn = new Button { Style = winCloseStyle, Content = "\xE8BB", ToolTip = "关闭" };
        closeBtn.Click += (_, _) => winRef[0].Close();
        var titleBar = new Grid();
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = "选择文件版本", Style = R<Style>("TtH2"), VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(closeBtn, 1);
        titleBar.Children.Add(title);
        titleBar.Children.Add(closeBtn);
        titleBar.MouseLeftButtonDown += (_, e) =>{
            if(e.ClickCount == 1) winRef[0].DragMove();
        };

        // 版本行：label + 左箭头 + 可横向滚动 chips + 右箭头（版本太多时左右滑动）
        var versionChipsHost = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = versionChips,
        };
        var btnLeft = MakeArrowButton("\uE76B", winBtnStyle);
        var btnRight = MakeArrowButton("\uE76C", winBtnStyle);
        btnLeft.Click += (_, _) => versionChipsHost.ScrollToHorizontalOffset(
            Math.Max(0, versionChipsHost.HorizontalOffset - 240));
        btnRight.Click += (_, _) => versionChipsHost.ScrollToHorizontalOffset(
            Math.Min(versionChipsHost.ScrollableWidth, versionChipsHost.HorizontalOffset + 240));
        void UpdateArrows(){
            btnLeft.IsEnabled = versionChipsHost.HorizontalOffset > 0.5;
            btnRight.IsEnabled = versionChipsHost.HorizontalOffset < versionChipsHost.ScrollableWidth - 0.5;
        }
        versionChipsHost.ScrollChanged += (_, _) => UpdateArrows();
        versionChipsHost.SizeChanged += (_, _) => UpdateArrows();

        var versionRow = new Grid();
        versionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        versionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        versionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        versionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var versionLabel = new TextBlock
        {
            Style = R<Style>("TtLabel"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 8, 0), Text = "游戏版本",
        };
        Grid.SetColumn(versionLabel, 0);
        Grid.SetColumn(btnLeft, 1);
        Grid.SetColumn(versionChipsHost, 2);
        Grid.SetColumn(btnRight, 3);
        versionRow.Children.Add(versionLabel);
        versionRow.Children.Add(btnLeft);
        versionRow.Children.Add(versionChipsHost);
        versionRow.Children.Add(btnRight);

        var loaderLabel = new TextBlock
        {
            Style = R<Style>("TtLabel"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0), Text = "加载器",
        };
        loaderRow.Children.Add(loaderLabel);
        loaderRow.Children.Add(loaderChips);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 12, 0, 0),
        };
        scroll.Content = fileList;

        var cancel = new Button
        {
            Style = ghostStyle, Content = "取消", Padding = new Thickness(16, 6, 16, 6),
            FontSize = 11.5, IsCancel = true,
        };
        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        bottom.Children.Add(cancel);
        bottom.Children.Add(countText);
        countText.Margin = new Thickness(10, 0, 0, 0);
        countText.VerticalAlignment = VerticalAlignment.Center;

        var body = new Grid { Margin = new Thickness(18, 14, 18, 14) };
        for(var i = 0; i < 5; i++) body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions[3] = new RowDefinition { Height = new GridLength(1, GridUnitType.Star) };
        Grid.SetRow(titleBar, 0);
        Grid.SetRow(versionRow, 1);
        Grid.SetRow(loaderRow, 2);
        Grid.SetRow(scroll, 3);
        Grid.SetRow(bottom, 4);
        body.Children.Add(titleBar);
        body.Children.Add(versionRow);
        body.Children.Add(loaderRow);
        body.Children.Add(scroll);
        body.Children.Add(bottom);

        var card = new Border
        {
            Background = R<Brush>("GlassBrush"),
            BorderBrush = R<Brush>("GlassBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Effect = new DropShadowEffect
            {
                Color = (Color)ColorConverter.ConvertFromString("#0B1220"),
                BlurRadius = 40, ShadowDepth = 12, Direction = 270, Opacity = 0.28,
            },
            Child = body,
        };

        var root = new Grid { Margin = new Thickness(20) };
        root.Children.Add(card);

        var win = new Window
        {
            Title = "选择文件版本",
            Width = 780, Height = 600,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Owner = owner,
            Content = root,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = true,
        };
        winRef[0] = win;

        // 初始化分类与列表（默认选最新版本 + 该版本第一个加载器）
        BuildVersionChips(win);
        BuildLoaderChips();
        RefreshList();

        win.ShowDialog();
        return picked;
    }

    private static T? R<T>(string key) where T : class =>
        Application.Current.Resources[key] as T;

    // 版本列表左右滑动箭头（MDL2 chevron）。
    private static Button MakeArrowButton(string glyph, Style? style) => new(){
        Content = glyph,
        Style = style,
        FontFamily = new FontFamily("Segoe MDL2 Assets"),
        FontSize = 10,
        Padding = new Thickness(5, 2, 5, 2),
        Margin = new Thickness(0, 4, 2, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
