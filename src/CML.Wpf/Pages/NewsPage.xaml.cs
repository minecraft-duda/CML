using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CML.Wpf.Pages;

// 资讯页：Minecraft 官网新闻列表（筛选 + 刷新），点任意一条在启动器内置网页窗口打开。
public partial class NewsPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private List<NewsItem> _all = [];
    private bool _loaded;

    public NewsPage(){
        InitializeComponent();
        Loaded += async (_, _) =>{
            if(!_loaded) await LoadAsync(false);
        };
    }

    public void Attach(MainWindow window) => _window = window;

    private async Task LoadAsync(bool force){
        EmptyText.Visibility = Visibility.Collapsed;
        NewsStatusText.Text = "正在获取 Minecraft 官方新闻…";
        try{
            var list = await MinecraftNews.FetchAsync(force);
            _all = list;
            _loaded = true;
            NewsStatusText.Text = $"共 {list.Count} 条 · 来源 minecraft.net";
            ApplyFilter();
        }
        catch(Exception ex){
            CMLLog.Warn($"资讯页加载失败：{ex.Message}");
            NewsStatusText.Text = "";
            EmptyText.Text = "无法获取 Minecraft 新闻，请检查网络后点「刷新」重试";
            EmptyText.Visibility = Visibility.Visible;
            NewsItems.ItemsSource = null;
        }
    }

    private void ApplyFilter(){
        IEnumerable<NewsItem> list = _all;
        if(JavaToggle.IsChecked == true) list = list.Where(n => n.CategoryLabel == "Java 版");
        else if(BedrockToggle.IsChecked == true) list = list.Where(n => n.CategoryLabel == "基岩版");
        else if(DungeonToggle.IsChecked == true) list = list.Where(n => n.CategoryLabel == "地下城");

        // 关键词搜索：多个词用空格分隔，全部命中才显示（标题 / 摘要 / 分类 / 日期都可搜）
        var query = SearchBox.Text.Trim();
        if(query.Length > 0){
            var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            list = list.Where(n => tokens.All(t =>
                n.Title.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                n.Text.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                n.CategoryLabel.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                n.DateText.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }

        var rows = list.ToList();
        NewsItems.ItemsSource = rows;
        ClearSearchBtn.Visibility = query.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewsStatusText.Text = query.Length > 0
            ? $"找到 {rows.Count} 条"
            : $"共 {_all.Count} 条 · 来源 minecraft.net";
        EmptyText.Text = query.Length > 0 ? $"没有找到包含「{query}」的新闻，换个关键词试试" : "该分类下暂时没有新闻";
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e){
        if(!IsLoaded || !_loaded) return;
        ApplyFilter();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e){
        if(!IsLoaded || !_loaded) return;
        ApplyFilter();
    }

    private void Search_KeyDown(object sender, KeyEventArgs e){
        if(e.Key != Key.Escape) return;
        SearchBox.Text = "";
        e.Handled = true;
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e){
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(true);

    private async void NewsImage_Loaded(object sender, RoutedEventArgs e){
        if(sender is not Image img || img.Tag is not string url || url.Length == 0) return;
        var source = await NewsImageCache.GetAsync(url, 480);
        if(source is not null && (img.Tag as string) == url) img.Source = source;
    }

    private void NewsCard_Click(object sender, MouseButtonEventArgs e){
        if((sender as FrameworkElement)?.Tag is NewsItem item)
            NewsWebWindow.Open(this, item.Title, item.Link);
    }
}
