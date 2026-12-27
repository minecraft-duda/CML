using System.IO;
using System.Windows;
using System.Windows.Controls;
using CML.Core.Minecraft;
using CML.Core.Net;

namespace CML.Wpf.Pages;

// 版本列表行。
public sealed record VersionRow(string Id, string Type, DateTimeOffset ReleaseTime){
    public Visibility ReleaseChipVisibility => Type == "release" ? Visibility.Visible : Visibility.Collapsed;
    public string DateText => ReleaseTime == default ? "" : ReleaseTime.LocalDateTime.ToString("yyyy-MM-dd");
}

// 下载游戏页：版本列表 + 三步创建实例（对应 CML 的 DownloadPage 设计）。
public partial class DownloadPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private List<ManifestEntry> _manifest = [];
    private string _autoName = ""; // 上次自动填入实例名框的版本号（用户改过就不再覆盖）

    private string Loader => (LoaderBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "vanilla";

    public DownloadPage(){
        InitializeComponent();
        Loaded += async (_, _) => await LoadMcVersionsAsync();
    }

    public void Attach(MainWindow window) => _window = window;

    private string? SelectedId => (VersionItems.SelectedItem as VersionRow)?.Id;

    private async Task LoadMcVersionsAsync(){
        try{
            _window?.SetStatus("正在获取 Minecraft 版本列表…");
            _manifest = await VersionManifest.FetchAsync();
            ApplyFilter();
            _window?.SetStatus($"版本列表已加载（{_manifest.Count} 个版本）");
        }
        catch(Exception ex){
            _window?.SetStatus("版本列表获取失败");
            Toast.Error($"版本列表获取失败：{ex.Message}", ex.ToString());
        }
    }

    private void ApplyFilter(){
        var keyword = VersionFilterBox.Text.Trim();
        IEnumerable<ManifestEntry> list = _manifest;
        if(ReleaseToggle.IsChecked == true)
            list = list.Where(v => v.Type == "release");
        if(keyword.Length > 0)
            list = list.Where(v => v.Id.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var rows = list.Take(300).Select(v => new VersionRow(v.Id, v.Type, v.ReleaseTime)).ToList();
        var keep = SelectedId;
        VersionItems.ItemsSource = rows;
        if(rows.Count > 0)
            VersionItems.SelectedIndex = Math.Max(0, rows.FindIndex(r => r.Id == keep));
    }

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void TypeToggle_Changed(object sender, RoutedEventArgs e){
        if(!IsLoaded) return;
        ApplyFilter();
    }

    private async void Version_SelectionChanged(object sender, SelectionChangedEventArgs e){
        if(!IsLoaded) return;
        if(SelectedId is string id){
            SelectedVersionText.Text = id;
            SyncInstanceName(id);
            if(Loader != "vanilla") await LoadSubVersionsAsync(id);
        }
    }

    // 切换版本时同步默认实例名：用户手动改过则保留，不改动
    private void SyncInstanceName(string id){
        var current = InstanceNameBox.Text.Trim();
        if(current.Length == 0 || current == _autoName){
            _autoName = id;
            InstanceNameBox.Text = id;
        }
    }

    private async void Loader_SelectionChanged(object sender, SelectionChangedEventArgs e){
        // XAML 解析阶段 IsSelected="True" 会提前触发本事件
        if(!IsLoaded) return;
        if(Loader == "neoforge"){
            Toast.Warning("NeoForge 无法通过启动器下载安装，请前往 NeoForge 官网下载安装器手动安装");
            foreach(var item in LoaderBox.Items.OfType<ComboBoxItem>()){
                if(item.Tag as string == "vanilla"){ LoaderBox.SelectedItem = item; break; }
            }
            return;
        }
        var isVanilla = Loader == "vanilla";
        SubVersionBox.Visibility = isVanilla ? Visibility.Collapsed : Visibility.Visible;
        if(!isVanilla && SelectedId is string id) await LoadSubVersionsAsync(id);
    }

    private async Task LoadSubVersionsAsync(string mc){
        // 先清空：防止切换加载器后、新列表加载完成前残留上一个加载器的选中项（会把 Forge 版本号传给 NeoForge）
        SubVersionBox.ItemsSource = null;
        try{
            _window?.SetStatus($"正在获取 {Loader} 版本列表…");
            var subs = Loader switch
            {
                "fabric" => await FabricInstaller.GetLoaderVersionsAsync(mc),
                "forge" => await ForgeInstaller.GetVersionsAsync(mc),
                "neoforge" => (await NeoForgeInstaller.GetVersionsAsync(mc)).Select(v => v.Display).ToList(),
                "optifine" => await OptiFineInstaller.GetVersionsAsync(mc),
                _ => [],
            };
            SubVersionBox.ItemsSource = subs;
            if(subs.Count > 0) SubVersionBox.SelectedIndex = 0;
            _window?.SetStatus($"{Loader} 版本列表已加载（{subs.Count} 个）");
        }
        catch(Exception ex){
            _window?.SetStatus($"{Loader} 版本列表获取失败");
            Toast.Warning($"{Loader} 版本列表获取失败：{ex.Message}");
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadMcVersionsAsync();

    private void AutoLatest_Click(object sender, RoutedEventArgs e){
        if(VersionItems.ItemsSource is not List<VersionRow> rows) return;
        var latest = rows.FirstOrDefault(r => r.Type == "release");
        if(latest is null) return;
        VersionItems.SelectedItem = latest;
        SelectedVersionText.Text = latest.Id;
    }

    private async void Install_Click(object sender, RoutedEventArgs e){
        if(SelectedId is not string id){
            Toast.Warning("请先在左侧选择一个游戏版本");
            return;
        }
        if(Loader != "vanilla"){
            if(SubVersionBox.SelectedItem is not string sub){
                Toast.Warning("请先选择加载器版本");
                return;
            }
            await InstallLoaderAsync(id, sub);
            return;
        }
        await InstallVanillaAsync(id);
    }

    // 安装完成后把「最后实例」指向本次新出现的实例目录，并按用户填写的实例名重命名。
    // excludeName：加载器安装时顺带创建的原版基础版本目录，不算本次新建的实例。
    private void RememberNewInstance(HashSet<string> before, string? excludeName = null){
        var added = McVersion.Scan(AppConfig.Current.GameDir)
            .FirstOrDefault(v => !before.Contains(v.Name) && v.Name != excludeName);
        if(added is null) return;

        var finalName = added.Name;
        var wanted = InstanceNameBox.Text.Trim();
        if(wanted.Length > 0 && wanted != added.Name){
            var invalid = McVersion.ValidateName(wanted);
            if(invalid is not null){
                Toast.Warning($"{invalid}，已保留默认名称 {added.Name}");
            }
            else if(Directory.Exists(Path.Combine(Path.GetDirectoryName(added.VersionDir)!, wanted))){
                Toast.Warning($"已存在名为「{wanted}」的实例，已保留默认名称 {added.Name}");
            }
            else{
                try{
                    McVersion.Rename(added, wanted);
                    finalName = wanted;
                    CMLLog.Info($"新建实例已重命名为 {wanted}");
                }
                catch(Exception ex){
                    Toast.Warning($"实例重命名为「{wanted}」失败，已保留名称 {added.Name}：{ex.Message}");
                }
            }
        }

        AppConfig.Current.LastInstanceId = finalName;
        AppConfig.Current.Save();
    }

    // 取消安装后清理本次新建的半成品实例目录（差集 = 新出现的 versions 子目录）。
    private void CleanupPartialInstances(HashSet<string> before){
        try{
            foreach(var v in McVersion.Scan(AppConfig.Current.GameDir)){
                if(before.Contains(v.Name)) continue;
                try{
                    Directory.Delete(v.VersionDir, true);
                    CMLLog.Info($"安装已取消，已删除未完成实例目录：{v.VersionDir}");
                }
                catch { /* 目录被占用时跳过 */ }
            }
        }
        catch { /* 扫描失败忽略 */ }
    }

    private async Task InstallVanillaAsync(string id){
        var before = McVersion.Scan(AppConfig.Current.GameDir).Select(v => v.Name).ToHashSet();
        var task = DownloadManager.Start($"下载版本：{id}");
        try{
            _window?.SetStatus($"正在安装 {id}…", 0);
            var entry = await VersionManifest.FindAsync(id)
                        ?? throw new IOException($"版本 {id} 不在列表中");
            var progress = DownloadManager.ProgressFor(task);
            await DownloadManager.RunAsync(task, ct => VanillaInstaller.InstallVanillaAsync(entry, progress, ct));
            _window?.SetStatus($"{id} 安装完成");
            RememberNewInstance(before);
            Toast.Success($"{id} 安装完成，可到「启动」页开始游戏");
        }
        catch(OperationCanceledException){
            CleanupPartialInstances(before);
            _window?.SetStatus("安装已取消");
        }
        catch(Exception ex){
            CleanupPartialInstances(before); // 失败同样清理半成品，不留残留目录
            _window?.SetStatus("安装失败");
            Toast.Error($"安装失败：{ex.Message}", ex.ToString());
        }
    }

    private async Task InstallLoaderAsync(string mc, string sub){
        var before = McVersion.Scan(AppConfig.Current.GameDir).Select(v => v.Name).ToHashSet();
        var task = DownloadManager.Start($"下载版本：{mc} {Loader} {sub}");
        try{
            _window?.SetStatus($"正在安装 {mc} {Loader} {sub}…", 0);
            var progress = DownloadManager.ProgressFor(task);
            await DownloadManager.RunAsync(task, ct => Loader switch
            {
                "fabric" => FabricInstaller.InstallAsync(mc, sub, progress, ct),
                "forge" => ForgeInstaller.InstallAsync(mc, sub, progress, ct),
                "neoforge" => NeoForgeInstaller.InstallAsync(mc, sub, progress, ct),
                "optifine" => OptiFineInstaller.InstallAsync(mc, sub, progress, ct),
                _ => Task.CompletedTask,
            });
            _window?.SetStatus($"{mc} {Loader} {sub} 安装完成");
            RememberNewInstance(before, mc);
            Toast.Success("安装完成，可到「启动」页开始游戏");
        }
        catch(OperationCanceledException){
            CleanupPartialInstances(before);
            _window?.SetStatus("安装已取消");
        }
        catch(Exception ex){
            CleanupPartialInstances(before); // 失败同样清理半成品，不留残留目录
            _window?.SetStatus("安装失败");
            Toast.Error($"安装失败：{ex.Message}", ex.ToString());
        }
    }
}
