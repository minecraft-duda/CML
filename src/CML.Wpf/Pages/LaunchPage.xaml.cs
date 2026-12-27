using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CML.Core.Minecraft;

namespace CML.Wpf.Pages;

// 首页仪表盘（v0.0.2）：当前实例启动 + 数据概览 + Minecraft 新闻 + 日历 + 最新版本 + 每日小贴士。
public partial class LaunchPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private List<McVersion> _versions = [];
    private LogWindow? _logWindow;

    // 新闻 / 版本数据加载状态（只在首次或手动刷新时请求网络）
    private bool _newsLoaded;
    private bool _versionsLoaded;
    private bool _versionsLoading;
    private bool _firstLoaded;
    private CancellationTokenSource? _statsCts;

    // 日历状态
    private DateTime _calMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime? _calSelected;
    private Dictionary<DateTime, List<ManifestEntry>> _releasesByDate = new();
    private List<ManifestEntry> _manifest = [];

    private static readonly string[] Tips =
    {
        "按 F3 打开调试屏幕，可以查看坐标、生物群系与光照等级。",
        "床在下界和末地会爆炸——想睡一觉只能回主世界。",
        "给工具附上「精准采集」后，钻石矿、冰和草方块都能原样带回家。",
        "村民职业由工作方块决定，拆掉工作方块后它会变回无业游民。",
        "水与岩浆源方块相邻会生成圆石，适合前期刷石机。",
        "按住 Shift 搭桥不会掉下去，前提是脚下有方块。",
        "信标需要下界之星，而凋灵需要四个灵魂沙和三个凋灵骷髅头。",
        "钓鱼不仅能钓到鱼，还可能钓到附魔书、弓和命名牌。",
        "潜影盒被破坏后里面的物品不会掉落，是搬家神器。",
        "铁傀儡会主动攻击附近玩家，除非是村庄里生成的。",
        "用剪刀剪树叶可以获得树叶方块，还能掉落树苗。",
        "末影箱的内容在全世界共享，带上一只就能随处取物。",
        "按 F2 截图，按 F1 隐藏界面，拍风景照很方便。",
        "地狱交通：在下界走 1 格等于主世界 8 格。",
        "给靴子附上「冰霜行者」，可以在水面上行走。",
        "烈焰人掉落的烈焰棒是酿造台的核心材料。",
        "创建世界时选择「超平坦」，适合测试红石与建筑。",
        "鞘翅配合烟花火箭可以滑翔飞行，记得带够烟花。",
        "潜行时放置方块会贴合到相邻方块的侧面，方便搭桥。",
        "在村庄里放一张床，可以设置重生点并跳过夜晚。",
        "村民交易可以刷新：升级成大师后部分交易会重新出现。",
        "基岩版里的蜂蜜块可以减缓下落，Java 版里它也能减少摔落伤害。",
    };

    public LaunchPage(){
        InitializeComponent();
        Loaded += (_, _) =>{
            if(_window is null) Reload(); // 未经 Navigate 直接加载时兜底
            if(_firstLoaded) return;
            _firstLoaded = true;
            InitDailyTip();
            _ = LoadNewsAsync(false);
            _ = LoadVersionsAsync();
        };
    }

    public void Attach(MainWindow window){
        _window = window;
        Reload();
    }

    private McVersion? Selected =>
        _versions.FirstOrDefault(v => v.Name == AppConfig.Current.LastInstanceId)
        ?? _versions.FirstOrDefault();

    public void Reload(){
        _versions = McVersion.Scan(AppConfig.Current.GameDir);
        var v = Selected;
        var has = v is not null;
        EmptyPanel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        MainPanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if(has){
            VersionHeroText.Text = v!.Name;
            LoaderChipText.Text = v.LoaderLabel;
            NameChipText.Text = v.Name;
            HeroDirText.Text = v.VersionDir;
            // 记住选中实例，下次打开回到这里
            if(AppConfig.Current.LastInstanceId != v.Name){
                AppConfig.Current.LastInstanceId = v.Name;
                AppConfig.Current.Save();
            }
        }
        _ = RefreshStatsAsync();
    }

    // ==================== 数据概览 ====================

    private async Task RefreshStatsAsync(){
        var dir = AppConfig.Current.GameDir;
        // 连续切换页面时取消上一轮统计，避免多个全目录扫描互相拖慢
        _statsCts?.Cancel();
        var cts = new CancellationTokenSource();
        _statsCts = cts;
        var token = cts.Token;
        try{
            var (instances, mods, saves, bytes) = await Task.Run(() =>{
                var versions = McVersion.Scan(dir);
                var modCount = 0;
                foreach(var v in versions){
                    var modDir = Path.Combine(v.VersionDir, "mods");
                    try{
                        if(Directory.Exists(modDir)) modCount += Directory.GetFiles(modDir, "*.jar").Length;
                    }
                    catch { /* 单个实例目录不可读时跳过 */ }
                }
                var saveCount = 0;
                try{
                    var saveDir = Path.Combine(dir, "saves");
                    if(Directory.Exists(saveDir)) saveCount = Directory.GetDirectories(saveDir).Length;
                }
                catch { /* 忽略 */ }
                long total = 0;
                try{
                    if(Directory.Exists(dir))
                        foreach(var fi in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)){
                            token.ThrowIfCancellationRequested();
                            total += fi.Length;
                        }
                }
                catch(OperationCanceledException){ throw; }
                catch { /* 目录不可读时忽略 */ }
                return (versions.Count, modCount, saveCount, total);
            }, token);
            if(token.IsCancellationRequested) return;
            StatInstancesText.Text = instances.ToString();
            StatModsText.Text = mods.ToString();
            StatSavesText.Text = saves.ToString();
            StatSizeText.Text = FormatSize(bytes);
        }
        catch(OperationCanceledException){
            // 已被新一轮统计取代
        }
        catch(Exception ex){
            CMLLog.Warn($"首页统计计算失败：{ex.Message}");
        }
    }

    private static string FormatSize(long bytes){
        if(bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):F1} GB";
        if(bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):F0} MB";
        return $"{bytes / 1024.0:F0} KB";
    }

    // ==================== Minecraft 新闻 ====================

    private async Task LoadNewsAsync(bool force){
        if(!force && _newsLoaded) return;
        NewsErrorText.Visibility = Visibility.Collapsed;
        if(HomeNewsItems.ItemsSource is null)
            NewsLoadingText.Visibility = Visibility.Visible;
        try{
            var list = await MinecraftNews.FetchAsync(force);
            _newsLoaded = true;
            NewsLoadingText.Visibility = Visibility.Collapsed;
            HomeNewsItems.ItemsSource = list.Take(3).ToList();
        }
        catch(Exception ex){
            CMLLog.Warn($"首页新闻加载失败：{ex.Message}");
            NewsLoadingText.Visibility = Visibility.Collapsed;
            NewsErrorText.Visibility = Visibility.Visible;
        }
    }

    private void RefreshNews_Click(object sender, RoutedEventArgs e) => _ = LoadNewsAsync(true);

    private void ViewAllNews_Click(object sender, RoutedEventArgs e) => _window?.Navigate("news");

    private async void HomeNewsImage_Loaded(object sender, RoutedEventArgs e){
        if(sender is not Image img || img.Tag is not string url || url.Length == 0) return;
        var source = await NewsImageCache.GetAsync(url, 360);
        if(source is not null && (img.Tag as string) == url) img.Source = source;
    }

    private void HomeNews_Click(object sender, MouseButtonEventArgs e){
        if((sender as FrameworkElement)?.Tag is NewsItem item)
            NewsWebWindow.Open(this, item.Title, item.Link);
    }

    // ==================== 最新版本 + 日历 ====================

    private async Task LoadVersionsAsync(){
        if(_versionsLoaded || _versionsLoading) return;
        _versionsLoading = true;
        try{
            _manifest = await VersionManifest.FetchAsync();
            _versionsLoaded = true;
            var release = _manifest.FirstOrDefault(v => v.Type == "release");
            var snapshot = _manifest.FirstOrDefault(v => v.Type == "snapshot");
            LatestLoadingText.Visibility = Visibility.Collapsed;
            LatestPanel.Visibility = Visibility.Visible;
            LatestReleaseText.Text = release?.Id ?? "—";
            LatestReleaseDateText.Text = release is null ? "" : "发布于 " + release.ReleaseTime.LocalDateTime.ToString("yyyy-MM-dd");
            LatestSnapshotText.Text = snapshot?.Id ?? "—";
            LatestSnapshotDateText.Text = snapshot is null ? "" : "发布于 " + snapshot.ReleaseTime.LocalDateTime.ToString("yyyy-MM-dd");

            _releasesByDate = new Dictionary<DateTime, List<ManifestEntry>>();
            foreach(var e in _manifest){
                if(e.ReleaseTime == default) continue;
                var day = e.ReleaseTime.LocalDateTime.Date;
                if(!_releasesByDate.TryGetValue(day, out var l)){
                    l = [];
                    _releasesByDate[day] = l;
                }
                l.Add(e);
            }
            BuildCalendar();
        }
        catch(Exception ex){
            CMLLog.Warn($"首页版本信息加载失败：{ex.Message}");
            LatestLoadingText.Text = "获取失败（请检查网络）";
            BuildCalendar();
        }
        finally
        {
            _versionsLoading = false;
        }
    }

    private void PrevMonth_Click(object sender, RoutedEventArgs e){
        _calMonth = _calMonth.AddMonths(-1);
        _calSelected = null;
        BuildCalendar();
    }

    private void NextMonth_Click(object sender, RoutedEventArgs e){
        _calMonth = _calMonth.AddMonths(1);
        _calSelected = null;
        BuildCalendar();
    }

    private void TodayMonth_Click(object sender, RoutedEventArgs e){
        _calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        _calSelected = DateTime.Today;
        BuildCalendar();
    }

    // 重绘月历：周一开头，今天高亮，有 Minecraft 版本发布的日期带圆点。
    private void BuildCalendar(){
        CalendarMonthText.Text = _calMonth.ToString("yyyy年M月");
        CalendarGrid.Children.Clear();

        var first = _calMonth;
        var offset = ((int)first.DayOfWeek + 6) % 7; // 周一 = 0
        var today = DateTime.Today;
        var accent = (Brush)FindResource("AccentBrush");
        var textMain = (Brush)FindResource("TextBrush");
        var text3 = (Brush)FindResource("Text3Brush");
        var primary = (Brush)FindResource("PrimaryFillBrush");
        var accentGlass = (Brush)FindResource("AccentGlassBrush");
        var accentLine = (Brush)FindResource("AccentLineBrush");

        for(var i = 0; i < 42; i++){
            var day = first.AddDays(i - offset);
            var inMonth = day.Month == _calMonth.Month;
            var hasRelease = _releasesByDate.TryGetValue(day, out var releases) && releases.Count > 0;

            var cell = new Grid { Width = 38, Height = 40, Margin = new Thickness(1, 2, 1, 2) };
            var bg = new Border { CornerRadius = new CornerRadius(999), Width = 32, Height = 32 };
            if(day == today){
                bg.Background = primary;
                cell.Children.Add(bg);
            }
            else if(_calSelected == day){
                bg.Background = accentGlass;
                bg.BorderBrush = accentLine;
                bg.BorderThickness = new Thickness(1);
                cell.Children.Add(bg);
            }
            else if(inMonth){
                bg.Background = Brushes.Transparent;
                cell.Children.Add(bg);
            }

            var num = new TextBlock
            {
                Text = day.Day.ToString(),
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = day == today || hasRelease ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = day == today ? Brushes.White : inMonth ? textMain : text3,
                Opacity = inMonth ? 1 : 0.35,
            };
            if(day != today && _calSelected == day) num.Foreground = accent;
            cell.Children.Add(num);

            if(hasRelease && inMonth){
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 4, Height = 4, Fill = day == today ? Brushes.White : accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 2),
                };
                cell.Children.Add(dot);
                ToolTipService.SetToolTip(cell, string.Join("\n",
                    releases!.Select(r => $"Minecraft {r.Id}（{TypeLabel(r.Type)}）发布")));
            }

            if(inMonth){
                cell.Cursor = Cursors.Hand;
                cell.MouseLeftButtonUp += (_, _) =>{
                    _calSelected = day;
                    BuildCalendar();
                };
            }
            CalendarGrid.Children.Add(cell);
        }

        // 底部说明：优先显示选中日期，否则显示本月发布概览
        if(_calSelected is { } sel){
            if(_releasesByDate.TryGetValue(sel, out var list) && list.Count > 0)
                CalendarFootText.Text = $"{sel:M月d日}：" + string.Join("、",
                    list.Select(r => $"Minecraft {r.Id}（{TypeLabel(r.Type)}）")) + " 发布";
            else
                CalendarFootText.Text = $"{sel:M月d日} 没有版本发布";
        }
        else{
            var monthReleases = _manifest
                .Where(e => e.ReleaseTime != default && e.ReleaseTime.LocalDateTime.Year == _calMonth.Year
                            && e.ReleaseTime.LocalDateTime.Month == _calMonth.Month)
                .OrderByDescending(e => e.ReleaseTime)
                .ToList();
            if(monthReleases.Count == 0)
                CalendarFootText.Text = "本月没有 Minecraft 版本发布";
            else
                CalendarFootText.Text = $"本月发布 {monthReleases.Count} 个版本：" +
                    string.Join("、", monthReleases.Take(3).Select(r => $"{r.Id}（{r.ReleaseTime.LocalDateTime:M-d}）")) +
                    (monthReleases.Count > 3 ? " …" : "");
        }
    }

    private static string TypeLabel(string type) => type switch
    {
        "release" => "正式版",
        "snapshot" => "快照",
        "old_beta" => "旧测试版",
        "old_alpha" => "旧版",
        _ => type,
    };

    private void GoDownload_Click(object sender, RoutedEventArgs e) => _window?.Navigate("download");

    // ==================== 每日小贴士 ====================

    private void InitDailyTip(){
        var today = DateTime.Today;
        TipDateText.Text = today.ToString("M月d日", CultureInfo.GetCultureInfo("zh-CN"));
        var index = (today.DayOfYear + today.Year * 3) % Tips.Length;
        TipText.Text = Tips[index];
    }

    // ==================== 快捷入口 ====================

    private void QuickStart_Click(object sender, RoutedEventArgs e) => _window?.Navigate("download");

    private void GoPicker_Click(object sender, RoutedEventArgs e) => _window?.Navigate("instances");

    private void GoSettings_Click(object sender, RoutedEventArgs e) => _window?.Navigate("launchsettings");

    private void GoManage_Click(object sender, RoutedEventArgs e){
        if(Selected is not { } v){
            Toast.Warning("请先选择或下载一个游戏版本");
            return;
        }
        _window?.OpenInstanceManage(v);
    }

    // ==================== 启动游戏 ====================

    private async void Launch_Click(object sender, RoutedEventArgs e){
        var version = Selected;
        if(version is null){
            Toast.Warning("请先选择或下载一个游戏版本");
            return;
        }
        var account = AccountManager.LoadLastOrDefault();
        if(account.Name.Length == 0){
            _window?.OpenLoginChoice();
            return;
        }

        LaunchBtn.IsEnabled = false;
        Toast.Info($"开始启动游戏：{version.Name}");
        // 调试模式才显示实时日志控制台；非调试模式仅提示条提示（后台文件日志始终完整记录）
        var debugMode = AppConfig.Current.DebugMode;
        LogWindow? logWindow;
        if(debugMode){
            if(_logWindow is null || !_logWindow.IsLoaded)
                _logWindow = new LogWindow { Owner = Window.GetWindow(this) };
            logWindow = _logWindow;
            logWindow.Show();
            logWindow.Append($"========== CML 启动 {version.Name} ==========");
        }
        else{
            logWindow = null;
        }

        try{
            var progress = new Progress<(int done, int total, string current, long db, long tb)>(p =>{
                var ratio = p.total > 0 ? (double)p.done / p.total : 0;
                _window?.SetStatus($"启动前文件检查：{p.current}（{p.done}/{p.total}）", ratio);
            });

            // 微软账户先刷新 token
            account = await MicrosoftAuth.EnsureValidTokenAsync(account);

            var w = AppConfig.Current.LaunchWindowWidth;
            var h = AppConfig.Current.LaunchWindowHeight;
            var options = new LaunchOptions
            {
                Account = account,
                WindowSize = w > 0 && h > 0 ? (w, h) : null,
            };

            await GameLauncher.LaunchAsync(version, progress,
                line => logWindow?.Append(line), options);
            _window?.SetStatus($"游戏 {version.Name} 已启动");
            if(!debugMode)
                Toast.Success("游戏已启动，请等待窗口出现");
        }
        catch(OperationCanceledException){
            _window?.SetStatus("已取消");
        }
        catch(Exception ex){
            CMLLog.Error("启动失败", ex);
            logWindow?.Append("[CML] 启动失败：" + ex.Message);
            _window?.SetStatus("启动失败");
            _window?.ReportError(ex.ToString());
        }
        finally
        {
            LaunchBtn.IsEnabled = true;
        }
    }
}
