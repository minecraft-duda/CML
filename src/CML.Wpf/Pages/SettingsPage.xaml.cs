using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CML.Core.Auth;
using CML.Wpf.Theme;

namespace CML.Wpf.Pages;

public partial class SettingsPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private bool _loading; // 加载配置期间不触发「即时应用」

    public SettingsPage(){
        InitializeComponent();
        Loaded += (_, _) => LoadConfig();
    }

    public void Attach(MainWindow window) => _window = window;

    // 账号行视图模型（类型标签供 chip 展示）。
    public sealed class AccountRow{
        public Account Account { get; init; } = new();
        public string TypeLabel => Account.IsMicrosoft ? "微软" : "离线";
    }

    // 背景主题色卡行视图模型。
    private sealed class ThemeRow{
        public string Key { get; init; } = "";
        public string Name { get; init; } = "";
        public Brush Preview { get; init; } = Brushes.Transparent;
        public bool IsSelected { get; set; }
    }

    private void LoadConfig(){
        _loading = true;
        try{
            var config = AppConfig.Current;
            GameDirBox.Text = config.GameDir;
            MemMinBox.Text = config.MemoryMinMb.ToString();
            MemMaxBox.Text = config.MemoryMaxMb.ToString();
            JavaPathBox.Text = config.JavaPath;
            //ClientIdBox.Text = config.MsClientId;
            if(config.PreferBmclapi) SourceAuto.IsChecked = true;
            else SourceOfficial.IsChecked = true;
            UpdateDebugToggle();
            ReloadThemes();
            ReloadAccounts();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ReloadThemes(){
        var current = AppConfig.Current.BackgroundTheme;
        ThemeItems.ItemsSource = BackgroundThemes.All.Select(t => new ThemeRow{
            Key = t.Key,
            Name = t.Name,
            Preview = BackgroundThemes.PreviewBrush(t),
            IsSelected = t.Key == current,
        }).ToList();
    }

    // 点击色卡：即时应用并持久化（ApplyBackground 内部保存 config.json）。
    private void Theme_Checked(object sender, RoutedEventArgs e){
        if(_loading) return;
        if(sender is RadioButton { Tag: string key } && AppConfig.Current.BackgroundTheme != key){
            _window?.ApplyBackground(key);
            _window?.SetStatus($"背景已切换：{BackgroundThemes.Find(key).Name}");
        }
    }

    private void ReloadAccounts(){
        var rows = AccountManager.LoadAll().Select(a => new AccountRow { Account = a }).ToList();
        AccountItems.ItemsSource = rows;
        EmptyAccountsText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoginAdd_Click(object sender, RoutedEventArgs e) => _window?.OpenLoginChoice();

    private void Picker_Click(object sender, RoutedEventArgs e) => _window?.OpenAccountPicker();

    private void UseAccount_Click(object sender, RoutedEventArgs e){
        if((sender as FrameworkElement)?.Tag is AccountRow row){
            _window?.UseAccount(row.Account);
            ReloadAccounts();
        }
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs e){
        if((sender as FrameworkElement)?.Tag is AccountRow row){
            _window?.RemoveAccount(row.Account);
            ReloadAccounts();
        }
    }

    private void ApplyGameDir_Click(object sender, RoutedEventArgs e){
        var dir = GameDirBox.Text.Trim();
        if(dir.Length == 0){
            Toast.Warning("请先输入游戏目录路径");
            return;
        }
        if(!Directory.Exists(dir)){
            // 目录不存在：用玻璃确认弹层询问是否创建
            _window?.ShowConfirm("更改游戏目录", $"目录不存在：\n{dir}\n\n是否创建？", "创建",
                () => CreateAndApplyGameDir(dir));
            return;
        }
        ApplyGameDir(dir);
    }

    private void CreateAndApplyGameDir(string dir){
        try { Directory.CreateDirectory(dir); }
        catch(Exception ex){
            Toast.Error($"目录无效：{ex.Message}", ex.ToString());
            return;
        }
        ApplyGameDir(dir);
    }

    private void ApplyGameDir(string dir){
        AppConfig.Current.GameDir = dir;
        AppConfig.Current.Save();
        _window?.SetStatus($"游戏目录已更改：{dir}");
    }

    private void ScanJava_Click(object sender, RoutedEventArgs e){
        JavaFinder.InvalidateCache();
        var javas = JavaFinder.FindAll();
        JavaScanResult.Text = javas.Count == 0
            ? "未在本机找到 Java。启动时 CML 会自动下载对应版本的 Mojang 运行时。"
            : "找到：\n" + string.Join("\n", javas.Select(j => j.ToString()));
    }

    private void Save_Click(object sender, RoutedEventArgs e){
        var config = AppConfig.Current;
        var newGameDir = GameDirBox.Text.Trim();
        if(Directory.Exists(newGameDir) == false){
            try { Directory.CreateDirectory(newGameDir); }
            catch(Exception ex){
                Toast.Error($"游戏目录无效：{ex.Message}", ex.ToString());
                return;
            }
        }
        config.GameDir = newGameDir;
        config.MemoryMinMb = Math.Max(512, int.TryParse(MemMinBox.Text, out var min) ? min : 1024);
        config.MemoryMaxMb = Math.Max(config.MemoryMinMb, int.TryParse(MemMaxBox.Text, out var max) ? max : 4096);
        config.JavaPath = JavaPathBox.Text.Trim();
        //config.MsClientId = ClientIdBox.Text.Trim();
        config.DownloadSource = SourceOfficial.IsChecked == true ? "official" : "auto";
        config.Save();
        _window?.SetStatus("设置已保存");
    }

    private void Reset_Click(object sender, RoutedEventArgs e){
        var defaults = new AppConfig();
        GameDirBox.Text = defaults.GameDir;
        MemMinBox.Text = defaults.MemoryMinMb.ToString();
        MemMaxBox.Text = defaults.MemoryMaxMb.ToString();
        JavaPathBox.Text = "";
        //ClientIdBox.Text = "";
        SourceAuto.IsChecked = true;
        // 背景还原为默认并立即生效
        AppConfig.Current.BackgroundTheme = "aurora";
        _window?.ApplyBackground("aurora");
        ReloadThemes();
    }

    private void OpenLogDir_Click(object sender, RoutedEventArgs e){
        var dir = CmlPaths.LogsDir;
        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void UpdateDebugToggle(){
        DebugToggleBtn.Content = AppConfig.Current.DebugMode ? "调试模式：已开启（点击关闭）" : "调试模式：已关闭（点击开启）";
    }

    private void DebugToggle_Click(object sender, RoutedEventArgs e){
        AppConfig.Current.DebugMode = !AppConfig.Current.DebugMode;
        AppConfig.Current.Save();
        UpdateDebugToggle();
        _window?.SetStatus(AppConfig.Current.DebugMode
            ? "调试模式已开启：启动游戏时将显示实时日志控制台"
            : "调试模式已关闭：启动游戏后仅弹窗提示");
    }
}
