using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace CML.Wpf.Pages;

// 启动器内置网页窗口：用 WebView2 直接打开 minecraft.net 文章，不离开启动器。
public partial class NewsWebWindow : Window{
    private readonly string _url;
    private bool _ready;

    public NewsWebWindow(string title, string url){
        InitializeComponent();
        _url = url;
        TitleText.Text = title;
        LoadingUrlText.Text = url;
        Title = title;
        Loaded += async (_, _) => await InitAsync();
        Closed += (_, _) =>{
            try { Browser.Dispose(); } catch { /* 已释放时忽略 */ }
        };
        PreviewKeyDown += (_, e) =>{
            if(e.Key == Key.Escape) Close();
        };
    }

    // 从任意页面打开一篇文章（统一入口）。
    public static void Open(FrameworkElement from, string title, string url){
        var win = new NewsWebWindow(title, url){ Owner = Window.GetWindow(from) };
        win.Show();
    }

    private async Task InitAsync(){
        try{
            var dataDir = Path.Combine(CmlPaths.DataDir, "webview2");
            Directory.CreateDirectory(dataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            await Browser.EnsureCoreWebView2Async(env);

            var core = Browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.NewWindowRequested += (_, e) =>{
                // 站内新窗口链接：直接在当前视图打开，保持在启动器内浏览
                e.Handled = true;
                core.Navigate(e.Uri);
            };
            core.NavigationCompleted += (_, e) =>{
                LoadingOverlay.Visibility = Visibility.Collapsed;
                if(!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled){
                    ErrorText.Text = $"无法加载页面（{e.WebErrorStatus}），请检查网络连接后重试。";
                    ErrorOverlay.Visibility = Visibility.Visible;
                }
                else{
                    ErrorOverlay.Visibility = Visibility.Collapsed;
                }
            };
            try { Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 10, 14, 26); }
            catch { /* 旧版运行时没有该属性时忽略 */ }

            _ready = true;
            LoadingOverlay.Visibility = Visibility.Visible;
            ErrorOverlay.Visibility = Visibility.Collapsed;
            core.Navigate(_url);
        }
        catch(Exception ex){
            CMLLog.Warn($"内置浏览器初始化失败：{ex.Message}");
            LoadingOverlay.Visibility = Visibility.Collapsed;
            ErrorText.Text = "未能启动内置浏览器（可能缺少 WebView2 运行时）。可以改用系统浏览器打开这篇文章。";
            ErrorOverlay.Visibility = Visibility.Visible;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e){
        if(_ready && Browser.CoreWebView2.CanGoBack) Browser.CoreWebView2.GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e){
        if(_ready && Browser.CoreWebView2.CanGoForward) Browser.CoreWebView2.GoForward();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e){
        if(!_ready) return;
        ErrorOverlay.Visibility = Visibility.Collapsed;
        LoadingOverlay.Visibility = Visibility.Visible;
        if(Browser.CoreWebView2.Source is { Length: > 0 })
            Browser.CoreWebView2.Reload();
        else
            Browser.CoreWebView2.Navigate(_url);
    }

    private void OpenExternal_Click(object sender, RoutedEventArgs e){
        var target = _ready && Browser.CoreWebView2.Source is { Length: > 0 } src ? src : _url;
        try{
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch{
            Toast.Warning("无法打开系统浏览器");
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
