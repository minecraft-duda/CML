using System.IO;
using System.Windows;
using System.Windows.Controls;
using CML.Core.Minecraft;

namespace CML.Wpf.Pages;

// 启动页：大版本号 + 一键启动（对应 CML 的 LaunchPage 设计）。
public partial class LaunchPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private List<McVersion> _versions = [];
    private LogWindow? _logWindow;

    public LaunchPage(){
        InitializeComponent();
        Loaded += (_, _) => Reload();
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
        if(!has) return;

        VersionHeroText.Text = v!.Name;
        LoaderChipText.Text = v.LoaderLabel;
        NameChipText.Text = v.Name;
        //DirMetaText.Text = v.VersionDir;

        // 记住选中实例，下次打开回到这里
        if(AppConfig.Current.LastInstanceId != v.Name){
            AppConfig.Current.LastInstanceId = v.Name;
            AppConfig.Current.Save();
        }
    }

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
        Toast.Info($"开始启动游戏：{version.Name}"); // 启动流程已进入
        // 调试模式才显示实时日志控制台；非调试模式仅提示条提示（后台文件日志始终完整记录）
        var debugMode = AppConfig.Current.DebugMode;
        LogWindow? logWindow;
        if(debugMode){
            // 上次的日志窗口可能已被用户关闭（窗口关闭后不能再 Show），需要时重建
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
