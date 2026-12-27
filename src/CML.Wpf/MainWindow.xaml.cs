using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using CML.Core.Common;
using CML.Core.Net;
using CML.Wpf.Pages;
using CML.Wpf.Theme;

namespace CML.Wpf;

// 「液态玻璃」主窗口（界面设计：clean，自 CML.App 的 Avalonia 设计转换而来）。 自带：无边框圆角窗口、侧边栏导航、页头、状态条、弹层宿主（登录/确认/错误）与下载悬浮窗。
public partial class MainWindow : Window{
    private readonly LaunchPage _launch = new();
    private readonly NewsPage _news = new();
    private readonly InstancePickerPage _instances = new();
    private readonly LaunchSettingsPage _launchSettings = new();
    private readonly DownloadPage _download = new();
    private readonly ModsPage _mods = new();
    private readonly InstanceManagePage _instanceManage = new();
    private readonly StoragePage _storage = new();
    private readonly ToolsPage _tools = new();
    private readonly SettingsPage _settings = new();
    private readonly AboutPage _about = new();

    private bool _navigating;
    private string _lastError = "";
    private Action? _confirmAction;

    // 左下角浮动提示条（PCL 风格）：每条 toast 的自动消失计时器 + 当前进度条 toast 引用
    private readonly System.Collections.Generic.Dictionary<Border, System.Windows.Threading.DispatcherTimer> _hintTimers = new();
    private Border? _progressHint;
    private ProgressBar? _progressBar;

    // 微软设备码登录状态
    private MicrosoftAuth.DeviceCodeInfo? _deviceCode;
    private CancellationTokenSource? _msCts;

    public MainWindow(){
        InitializeComponent();
        Toast.Attach(this); // 注册全局提示条宿主
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        BrandVersionText.Text = $"v{ver?.ToString(3) ?? "0.0.2"} Beta";
        HeaderDateText.Text = DateTime.Now.ToString("M月d日 dddd", new System.Globalization.CultureInfo("zh-CN"));
        ClipRootCorner();
        SizeChanged += (_, _) => ClipRootCorner();
        RestoreWindowSize();
        Closing += (_, _) => SaveWindowSize();

        ApplyBackground(AppConfig.Current.BackgroundTheme, save: false); // 恢复上次选择的背景

        DownloadManager.Changed += RefreshDownloadPanel;
        RefreshDownloadPanel();

        RefreshAccountArea();
        NavLaunch.IsChecked = true; // 触发 Nav_Checked → Navigate("launch")
    }

    // ==================== 窗口尺寸记忆 ====================

    // 恢复上次窗口尺寸（不超出当前屏幕工作区）
    private void RestoreWindowSize(){
        var w = AppConfig.Current.WindowWidth;
        var h = AppConfig.Current.WindowHeight;
        if(w < MinWidth || h < MinHeight) return;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(w, area.Width);
        Height = Math.Min(h, area.Height);
    }

    private void SaveWindowSize(){
        if(WindowState != WindowState.Normal) return;
        AppConfig.Current.WindowWidth = (int)ActualWidth;
        AppConfig.Current.WindowHeight = (int)ActualHeight;
        AppConfig.Current.Save();
    }

    // ==================== 背景选择 ====================

    // 用指定主题键整体换肤：替换 AppBgBrush 与 4 个光斑刷（DynamicResource 引用处即时刷新）。
    // save=false 用于启动恢复（避免无谓写盘）；设置页调用默认保存到 config.json。
    public void ApplyBackground(string key, bool save = true){
        var theme = BackgroundThemes.Find(key);
        var res = Application.Current.Resources;
        res["AppBgBrush"] = new SolidColorBrush(theme.Base);
        res["BlobCyanBrush"] = theme.BlobBrush(0);
        res["BlobBlueBrush"] = theme.BlobBrush(1);
        res["BlobTealBrush"] = theme.BlobBrush(2);
        res["BlobVioletBrush"] = theme.BlobBrush(3);
        if(save){
            AppConfig.Current.BackgroundTheme = theme.Key;
            AppConfig.Current.Save();
        }
    }

    private void ClipRootCorner(){
        // 圆角窗口：把整个外壳按 14px 圆角裁剪，极光/内容不会溢出圆角
        RootBorder.Clip = new RectangleGeometry(
            new Rect(0, 0, ActualWidth, ActualHeight), 16, 16);
    }

    // ==================== 导航 ====================

    private void Nav_Checked(object sender, RoutedEventArgs e){
        if(_navigating) return;
        if(sender is RadioButton { Tag: string key }) Navigate(key);
    }

    // 切换页面（页 key：launch/instances/launchsettings/download/mods/storage/settings/about）。
    public void Navigate(string key){
        if(_navigating) return;
        _navigating = true;
        try{
            var (page, title, subtitle, navKey) = key switch
            {
                "launch" => ((UserControl)_launch, "启动", "从这里进入你的世界", "launch"),
                "news" => ((UserControl)_news, "资讯", "Minecraft 官方新闻与更新动态", "news"),
                "instances" => ((UserControl)_instances, "实例选择", "管理已安装的游戏实例", ""),
                "launchsettings" => ((UserControl)_launchSettings, "版本设置", "Java、分辨率与游戏目录", ""),
                "download" => ((UserControl)_download, "下载游戏", "获取 Minecraft 版本与加载器", "download"),
                "mods" => ((UserControl)_mods, "资源下载", "Mod 与整合包", "mods"),
                "instancemanage" => ((UserControl)_instanceManage, "实例管理", "查看 Mod、修改加载器与实例设置", ""),
                "storage" => ((UserControl)_storage, "存储", "数据目录占用统计与清理", "storage"),
                "tools" => ((UserControl)_tools, "工具箱", "服务器查询 · 玩家查询 · 存档备份", "tools"),
                "settings" => ((UserControl)_settings, "设置", "全局配置与账号", "settings"),
                _ => ((UserControl)_about, "关于", "CML · Cat Minecraft Launcher", "about"),
            };

            PageHost.Content = page;
            PageTitleText.Text = title;
            PageSubtitleText.Text = subtitle;

            // 页面切换过渡：淡入 + 轻微上移（220ms）
            var translate = new System.Windows.Media.TranslateTransform(0, 10);
            page.RenderTransform = translate;
            page.Opacity = 0;
            var duration = TimeSpan.FromMilliseconds(220);
            var ease = new System.Windows.Media.Animation.CubicEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut,
            };
            page.BeginAnimation(UIElement.OpacityProperty,
                new System.Windows.Media.Animation.DoubleAnimation(0, 1, duration) { EasingFunction = ease });
            translate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                new System.Windows.Media.Animation.DoubleAnimation(10, 0, duration) { EasingFunction = ease });

            foreach(var radio in new[] { NavLaunch, NavNews, NavDownload, NavMods, NavStorage, NavTools, NavSettings, NavAbout }){
                var shouldBeChecked = radio.Tag as string == navKey && navKey.Length > 0;
                if(radio.IsChecked != shouldBeChecked) radio.IsChecked = shouldBeChecked;
            }

            if(page is IStatusConsumer consumer) consumer.Attach(this);
        }
        finally
        {
            _navigating = false;
        }
    }

    // 打开实例管理页（启动页与实例列表共用）。
    public void OpenInstanceManage(McVersion v){
        _instanceManage.Load(v);
        Navigate("instancemanage");
    }

    // ==================== 左下角浮动提示条（PCL 风格 toast） ====================

    // 与旧状态条 API 兼容：全项目都在调 SetStatus / ReportError。
    public void SetStatus(string text, double? progress = null){
        if(!Dispatcher.CheckAccess()){ Dispatcher.Invoke(() => SetStatus(text, progress)); return; }
        if(progress is { } p){
            UpdateProgressHint(text, p);
            return;
        }
        DismissProgressHint();
        ShowHint(text, ToastKind.Info);
    }

    // 记录错误详情：红色提示条，点击可查看完整错误。
    public void ReportError(string detail){
        if(!Dispatcher.CheckAccess()){ Dispatcher.Invoke(() => ReportError(detail)); return; }
        _lastError = detail;
        DismissProgressHint();
        ShowHint("操作失败，点击查看详情", ToastKind.Error, clickable: true);
    }

    // 全局提示条入口（Toast 门面转发到这里）；带 detail 的错误条可点击查看详情。
    public void ShowToast(string text, ToastKind kind, string? detail = null){
        if(!Dispatcher.CheckAccess()){ Dispatcher.Invoke(() => ShowToast(text, kind, detail)); return; }
        if(detail is not null) _lastError = detail;
        ShowHint(text, kind, clickable: kind == ToastKind.Error && _lastError.Length > 0);
    }

    private static Brush StripeBrush(ToastKind type){
        var res = Application.Current.Resources;
        return type switch
        {
            ToastKind.Info => (Brush)res["AccentBrush"],
            ToastKind.Success => new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
            ToastKind.Error => (Brush)res["DangerBrush"],
            _ => new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
        };
    }

    // 构建一条 toast 外壳（左侧彩色竖条 + 玻璃底 + 右侧圆角），返回壳与内部文本块。
    private (Border Toast, TextBlock Label) BuildHintBorder(ToastKind type){
        var stripe = StripeBrush(type);
        var toast = new Border
        {
            Background = (Brush)FindResource("GlassBrush"),
            BorderBrush = stripe,
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(0, 7, 7, 0),
            Padding = new Thickness(14, 9, 16, 9),
            Margin = new Thickness(0, 0, 0, 8),
            MaxWidth = 380,
            HorizontalAlignment = HorizontalAlignment.Left,
            SnapsToDevicePixels = true,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 0.16, Color = Colors.Black },
        };
        var label = new TextBlock
        {
            Text = "", FontSize = 12.5, Foreground = stripe,
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap,
            MaxWidth = 340,
        };
        var panel = new StackPanel();
        panel.Children.Add(label);
        toast.Child = panel;
        return (toast, label);
    }

    private void ShowHint(string text, ToastKind type = ToastKind.Info, bool clickable = false){
        if(!IsLoaded || text.Length == 0) return;
        // 相同文本仍在显示：重置其消失计时，不重复堆叠
        foreach(var c in HintStack.Children.OfType<Border>().ToList()){
            if(ReferenceEquals(c, _progressHint)) continue;
            if(c.Tag is string t && t == text && _hintTimers.TryGetValue(c, out var old)){
                old.Stop(); old.Start();
                return;
            }
        }
        // 超过上限先移除最旧的
        while(HintStack.Children.Count >= 5){
            var oldest = HintStack.Children[0] as Border;
            if(oldest is null) break;
            RemoveHint(oldest);
        }

        var (toast, label) = BuildHintBorder(type);
        label.Text = text;
        toast.Tag = text;
        if(clickable){
            toast.Cursor = Cursors.Hand;
            toast.MouseLeftButtonDown += (_, _) =>{ ShowLastError(); DismissHint(toast); };
        }
        HintStack.Children.Add(toast);
        AnimateHintIn(toast);

        var ms = 2000 + Math.Clamp(text.Length, 4, 24) * 90;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>{ timer.Stop(); DismissHint(toast); };
        timer.Start();
        _hintTimers[toast] = timer;
    }

    private void UpdateProgressHint(string text, double p){
        if(!IsLoaded) return;
        if(_progressHint is null || _progressBar is null){
            var (toast, label) = BuildHintBorder(ToastKind.Info);
            label.Text = text;
            var panel = (StackPanel)toast.Child;
            var pb = new ProgressBar
            {
                Minimum = 0, Maximum = 1, Height = 4, Margin = new Thickness(0, 7, 0, 0),
                Value = Math.Clamp(p, 0, 1),
            };
            panel.Children.Add(pb);
            toast.Tag = "__progress__";
            HintStack.Children.Add(toast);
            AnimateHintIn(toast);
            _progressHint = toast;
            _progressBar = pb;
            return;
        }
        var label2 = (TextBlock)((StackPanel)_progressHint.Child).Children[0];
        label2.Text = text;
        _progressBar.Value = Math.Clamp(p, 0, 1);
        _progressBar.Visibility = p >= 1 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DismissProgressHint(){
        if(_progressHint is not null){ DismissHint(_progressHint); _progressHint = null; _progressBar = null; }
    }

    private void AnimateHintIn(Border toast){
        var tt = new TranslateTransform(-50, 0);
        toast.RenderTransform = tt;
        toast.Opacity = 0;
        var dur = TimeSpan.FromMilliseconds(180);
        toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
        tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-50, 0, dur));
    }

    // 动画淡出后移除；若进度条 toast 也一并清引用。
    private void DismissHint(Border toast){
        if(_hintTimers.Remove(toast, out var t)) t.Stop();
        var isProgress = ReferenceEquals(toast, _progressHint);
        var fade = new DoubleAnimation(toast.Opacity, 0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>{
            if(HintStack.Children.Contains(toast)) HintStack.Children.Remove(toast);
        };
        toast.BeginAnimation(OpacityProperty, fade);
        if(toast.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, -50, TimeSpan.FromMilliseconds(180)));
        if(isProgress){ _progressHint = null; _progressBar = null; }
    }

    // 立即移除（无动画），用于替换进度条或超限裁剪。
    private void RemoveHint(Border toast){
        if(_hintTimers.Remove(toast, out var t)) t.Stop();
        if(ReferenceEquals(toast, _progressHint)){ _progressHint = null; _progressBar = null; }
        if(HintStack.Children.Contains(toast)) HintStack.Children.Remove(toast);
    }

    // ==================== 错误 / 日志 ====================

    private void ShowLastError(){
        LastErrorText.Text = _lastError;
        ShowOverlayPanel(ErrorPanel);
    }

    // ==================== 下载悬浮窗 ====================

    // 右下角悬浮窗：同步全局下载任务列表（事件可能在后台线程触发）。
    private void RefreshDownloadPanel(){
        try{
            if(!Dispatcher.CheckAccess()){
                Dispatcher.Invoke(RefreshDownloadPanel);
                return;
            }
            if(!IsLoaded) return;
            var list = DownloadManager.Active;
            DownloadItems.ItemsSource = list;
            DownloadPanel.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            // 窗口关闭过程中触发的事件直接忽略
        }
    }

    private void DownloadCancel_Click(object sender, RoutedEventArgs e){
        if(sender is Button { Tag: string id }){
            DownloadManager.Cancel(id);
            SetStatus("已请求取消下载任务");
        }
    }

    // ==================== 弹层宿主 ====================

    private void ShowOverlayPanel(UIElement panel){
        foreach(var p in new UIElement[]
                 {
                     LoginChoicePanel, OfflinePanel, BrowserPanel, DeviceCodePanel,
                     AccountPickerPanel, ConfirmPanel, ErrorPanel,
                 }){
            p.Visibility = p == panel ? Visibility.Visible : Visibility.Collapsed;
        }
        OverlayScrim.Visibility = Visibility.Visible;
    }

    private void HideOverlay(){
        OverlayScrim.Visibility = Visibility.Collapsed;
        _confirmAction = null;
        if(DeviceCodePanel.Visibility == Visibility.Visible)
            _msCts?.Cancel(); // 设备码弹层被关掉就停止轮询
    }

    private void HideOverlay_Click(object sender, RoutedEventArgs e) => HideOverlay();

    private void Scrim_MouseDown(object sender, MouseButtonEventArgs e){
        if(ReferenceEquals(e.OriginalSource, OverlayScrim)) HideOverlay();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e){
        if(e.Key == Key.Escape && OverlayScrim.Visibility == Visibility.Visible){
            HideOverlay();
            e.Handled = true;
        }
    }

    // 通用确认弹窗（删除实例 / 清理缓存等）。确认后回调 action。
    public void ShowConfirm(string title, string message, string okText, Action onOk){
        ConfirmTitleText.Text = title;
        ConfirmMessageText.Text = message;
        ConfirmOkBtn.Content = okText;
        _confirmAction = onOk;
        ShowOverlayPanel(ConfirmPanel);
    }

    private void ConfirmOk_Click(object sender, RoutedEventArgs e){
        var action = _confirmAction;
        HideOverlay();
        action?.Invoke();
    }

    // ==================== 账号 ====================

    private void RefreshAccountArea(){
        var account = AccountManager.LoadLastOrDefault();
        var has = account.Name.Length > 0;
        AccountRowBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        LoginCtaBtn.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if(has){
            AccountNameText.Text = account.Name;
            AccountTypeText.Text = account.IsMicrosoft ? "微软正版" : "离线";
        }
    }

    // 打开登录方式选择弹层（设置页等也会调用）。
    public void OpenLoginChoice() => ShowOverlayPanel(LoginChoicePanel);

    private void OpenLoginChoice_Click(object sender, RoutedEventArgs e) => OpenLoginChoice();

    private void ChooseMicrosoft_Click(object sender, RoutedEventArgs e) => StartBrowserLogin();

    private void ChooseDeviceCode_Click(object sender, RoutedEventArgs e) => StartMicrosoftLogin();

    private void ChooseOffline_Click(object sender, RoutedEventArgs e){
        OfflineErrorText.Visibility = Visibility.Collapsed;
        OfflineNameBox.Focus();
        ShowOverlayPanel(OfflinePanel);
    }

    private void ConfirmOffline_Click(object sender, RoutedEventArgs e) => ConfirmOfflineLogin();

    private void OfflineName_KeyDown(object sender, KeyEventArgs e){
        if(e.Key == Key.Enter) ConfirmOfflineLogin();
    }

    private void ConfirmOfflineLogin(){
        var name = OfflineNameBox.Text.Trim();
        if(name.Length < 2 || name.Length > 16 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')){
            OfflineErrorText.Text = "角色名需为 2-16 位字母、数字或下划线";
            OfflineErrorText.Visibility = Visibility.Visible;
            return;
        }
        var account = OfflineAuth.CreateAccount(name);
        AccountManager.Upsert(account);
        AccountManager.SetLastUsed(account);
        CMLLog.Info($"离线账户已添加：{name}（UUID {account.Uuid}）");
        HideOverlay();
        OfflineNameBox.Text = "";
        RefreshAccountArea();
        SetStatus($"离线账户 {name} 已添加");
    }

    // 浏览器登录（推荐）：打开微软登录页，用户登录后把地址栏网址粘贴回来完成登录。
    private void StartBrowserLogin(){
        _deviceCode = null;
        BrowserCodeBox.Text = "";
        BrowserErrorText.Visibility = Visibility.Collapsed;
        ShowOverlayPanel(BrowserPanel);
    }

    private void OpenBrowserLogin_Click(object sender, RoutedEventArgs e){
        try{
            Process.Start(new ProcessStartInfo(MicrosoftAuth.BrowserAuthorizeUrl) { UseShellExecute = true });
            SetStatus("浏览器已打开，请登录微软账号");
        }
        catch
        {
            // 打不开时把链接给用户，手动复制到浏览器
            SetStatus("无法自动打开浏览器");
            try { Clipboard.SetText(MicrosoftAuth.BrowserAuthorizeUrl); } catch { /* 剪贴板失败忽略 */ }
            Toast.Info("无法自动打开浏览器，登录链接已复制到剪贴板，请手动粘贴到浏览器打开");
        }
    }

    private async void CompleteBrowserLogin_Click(object sender, RoutedEventArgs e){
        var code = MicrosoftAuth.ParseAuthCode(BrowserCodeBox.Text);
        if(code is null){
            BrowserErrorText.Text = "粘贴的内容里没有找到授权码（code），请确认复制的是登录后地址栏的完整网址";
            BrowserErrorText.Visibility = Visibility.Visible;
            return;
        }
        BrowserErrorText.Visibility = Visibility.Collapsed;
        CompleteBtnEnable(false);
        _msCts = new CancellationTokenSource();
        var ct = _msCts.Token;
        try{
            var tokens = await Task.Run(() => MicrosoftAuth.ExchangeBrowserCodeAsync(code, ct), ct);
            var clientId = AppConfig.Current.EffectiveMsClientId;
            var account = await Task.Run(
                () => MicrosoftAuth.LoginFullAsync(clientId, tokens.AccessToken, tokens.RefreshToken, ct), ct);
            AccountManager.Upsert(account);
            AccountManager.SetLastUsed(account);
            CMLLog.Info($"微软账户（浏览器登录）登录成功：{account.Name}");
            HideOverlay();
            RefreshAccountArea();
            SetStatus($"欢迎，{account.Name}");
        }
        catch(OperationCanceledException){
            HideOverlay();
            SetStatus("已取消登录");
        }
        catch(Exception ex){
            SetStatus("登录失败");
            Toast.Error($"微软登录失败：{ex.Message}", ex.ToString());
        }
        finally
        {
            CompleteBtnEnable(true);
        }
    }

    private void CompleteBtnEnable(bool enabled){
        if(CompleteBrowserBtn is not null) CompleteBrowserBtn.IsEnabled = enabled;
    }

    private async void StartMicrosoftLogin(){
        var clientId = AppConfig.Current.EffectiveMsClientId;
        try{
            _deviceCode = await MicrosoftAuth.StartDeviceCodeAsync(clientId);
            DeviceCodeHint.Text = "在浏览器打开下面的地址，输入设备码完成验证。验证期间这个窗口可以留在后台。";
            DeviceCodeArea.Visibility = Visibility.Visible;
            DeviceCodeActions.Visibility = Visibility.Visible;
            DeviceCodeText.Text = _deviceCode.UserCode;
            DeviceCodeUrlText.Text = _deviceCode.VerificationUri;
            DeviceStatusText.Text = "正在等待授权确认…";
            ShowOverlayPanel(DeviceCodePanel);
            try{
                Process.Start(new ProcessStartInfo(_deviceCode.VerificationUri) { UseShellExecute = true });
            }
            catch { /* 打开失败时用户可手动复制链接 */ }
            _msCts = new CancellationTokenSource();
            _ = Task.Run(() => PollMicrosoftLoginAsync(clientId, _msCts.Token));
        }
        catch(Exception ex){
            Toast.Error($"获取设备码失败：{ex.Message}", ex.ToString());
        }
    }

    private async Task PollMicrosoftLoginAsync(string clientId, CancellationToken ct){
        try{
            (string, string)? tokens = null;
            var deadline = DateTime.UtcNow.AddSeconds(Math.Min(_deviceCode!.ExpiresIn, 300));
            while(DateTime.UtcNow < deadline){
                tokens = await MicrosoftAuth.PollDeviceCodeAsync(clientId, _deviceCode.DeviceCode, ct);
                if(tokens is not null) break;
                await Task.Delay(_deviceCode.Interval * 1000, ct);
            }
            if(tokens is null){
                SetDeviceStatus("等待授权超时，请重新获取设备码。");
                return;
            }

            SetDeviceStatus("OAuth 成功，正在获取 Minecraft 账户信息…");
            var account = await MicrosoftAuth.LoginFullAsync(clientId, tokens.Value.Item1, tokens.Value.Item2);
            AccountManager.Upsert(account);
            AccountManager.SetLastUsed(account);
            CMLLog.Info($"微软账户 {account.Name} 登录成功");
            await Dispatcher.InvokeAsync(() =>{
                HideOverlay();
                RefreshAccountArea();
                SetStatus($"微软账户 {account.Name} 登录成功");
            });
        }
        catch(OperationCanceledException){
            SetDeviceStatus("已取消");
        }
        catch(Exception ex){
            SetDeviceStatus("登录失败：" + ex.Message);
        }
    }

    private void SetDeviceStatus(string text){
        _ = Dispatcher.InvokeAsync(() => DeviceStatusText.Text = text);
    }

    private void CopyDeviceCode_Click(object sender, RoutedEventArgs e){
        try { Clipboard.SetText(DeviceCodeText.Text); SetDeviceStatus("已复制到剪贴板"); }
        catch { /* 剪贴板偶发占用，忽略 */ }
    }

    private void OpenVerifyPage_Click(object sender, RoutedEventArgs e){
        if(_deviceCode is null) return;
        try{
            Process.Start(new ProcessStartInfo(_deviceCode.VerificationUri) { UseShellExecute = true });
        }
        catch { /* 用户可手动打开地址 */ }
    }

    private void CancelMsLogin_Click(object sender, RoutedEventArgs e){
        _msCts?.Cancel();
        HideOverlay();
    }

    // 打开账号切换弹层（侧边栏账号行 / 设置页调用）。
    public void OpenAccountPicker(){
        ReloadAccountList();
        ShowOverlayPanel(AccountPickerPanel);
    }

    private void OpenAccountPicker_Click(object sender, RoutedEventArgs e) => OpenAccountPicker();

    private void ReloadAccountList(){
        var accounts = AccountManager.LoadAll();
        AccountItems.ItemsSource = accounts;
        EmptyAccountsText.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // 切换当前账号（弹层与设置页共用）。
    public void UseAccount(Account account){
        AccountManager.SetLastUsed(account);
        SetStatus($"已切换到账户 {account.Name}");
        RefreshAccountArea();
    }

    // 移除账号（弹层与设置页共用）。
    public void RemoveAccount(Account account){
        AccountManager.Remove(account);
        SetStatus($"已移除账户 {account.Name}");
        RefreshAccountArea();
    }

    private void UseAccount_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: Account account }) return;
        UseAccount(account);
        ReloadAccountList();
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: Account account }) return;
        RemoveAccount(account);
        ReloadAccountList();
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e){
        var dir = CmlPaths.LogsDir;
        System.IO.Directory.CreateDirectory(dir);
        try{
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    // ==================== 窗口键 ====================

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

// 页面实现该接口以访问主窗口（状态条、导航、弹层）。
public interface IStatusConsumer{
    void Attach(MainWindow window);
}
