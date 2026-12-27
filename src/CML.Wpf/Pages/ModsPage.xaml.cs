using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CML.Core.Mods;
using CML.Core.Net;

namespace CML.Wpf.Pages;

// 列表项模型。
public sealed record ProjectItem(string Id, string Title, string Description, long Downloads,
    DateTime Published, string IconUrl){
    public string DownloadsText => $"{Downloads:N0} 次下载";
    public string DateText => Published == DateTime.MinValue ? "" : Published.ToLocalTime().ToString("yyyy-MM-dd");
}

// 文件选择窗口数据。
public sealed record FileItem(string VersionLabel, ModrinthFile File, string[] GameVersions,
    string[] Loaders, DateTime Published){
    public string Changelog => File.Changelog;
    public string GameVersionsText => string.Join(", ", GameVersions);
    public string LoadersText => string.Join("/", Loaders);
    public string SizeText => File.Size >= 1024 * 1024
        ? $"{File.Size / 1048576.0:F1} MB"
        : $"{File.Size / 1024.0:F0} KB";
    public string DateText => Published == DateTime.MinValue ? "" : Published.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

// 资源下载页：入口四按钮（Mod / 资源包 / 整合包 / 光影）→ 搜索下载； 文件版本选择弹窗（FilePickWindow）内做版本/加载器二级分类与下载路径分流。
public partial class ModsPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private string _browseType = "mod";   // mod / resourcepack / modpack / shader

    public ModsPage(){
        InitializeComponent();
    }

    public void Attach(MainWindow window){
        _window = window;
        RefreshTargets();
    }

    // ---------- 入口 ----------

    private void ShowEntry(){
        EntryPanel.Visibility = Visibility.Visible;
        BrowsePanel.Visibility = Visibility.Collapsed;
    }

    private void ShowBrowse(string type){
        _browseType = type;
        EntryPanel.Visibility = Visibility.Collapsed;
        BrowsePanel.Visibility = Visibility.Visible;
        BrowseTitleText.Text = type switch
        {
            "resourcepack" => "资源包",
            "modpack" => "整合包",
            "shader" => "光影",
            _ => "Mod",
        };
        DropHintText.Visibility = type == "modpack" ? Visibility.Visible : Visibility.Collapsed;
        RefreshTargets();
        _ = DoSearchAsync(); // 首次进入自动空搜索，展示该类型默认列表
    }

    private void EntryMod_Click(object sender, RoutedEventArgs e) => ShowBrowse("mod");
    private void EntryResourcepack_Click(object sender, RoutedEventArgs e) => ShowBrowse("resourcepack");
    private void EntryModpack_Click(object sender, RoutedEventArgs e) => ShowBrowse("modpack");
    private void EntryShader_Click(object sender, RoutedEventArgs e) => ShowBrowse("shader");
    private void Back_Click(object sender, RoutedEventArgs e) => ShowEntry();

    // ---------- 目标实例 ----------

    private void RefreshTargets(){
        var sel = TargetVersionBox.SelectedItem as string;
        TargetVersionBox.ItemsSource = McVersion.Scan(AppConfig.Current.GameDir).Select(v => v.Name).ToList();
        if(sel is not null && TargetVersionBox.Items.Contains(sel)) TargetVersionBox.SelectedItem = sel;
        else if(TargetVersionBox.Items.Count > 0){
            // 默认选中当前实例，省得每次手动挑
            var last = AppConfig.Current.LastInstanceId;
            TargetVersionBox.SelectedItem = TargetVersionBox.Items.Contains(last) ? last : TargetVersionBox.Items[0];
        }
    }

    // ---------- 搜索 ----------

    private async void Search_Click(object sender, RoutedEventArgs e) => await DoSearchAsync();

    private async void Search_KeyDown(object sender, KeyEventArgs e){
        if(e.Key == Key.Enter) await DoSearchAsync();
    }

    // 列表图标异步加载：成功则覆盖占位图形（Image 无 Source 时透出占位）。
    private async void IconImage_Loaded(object sender, RoutedEventArgs e){
        if(sender is not Image img || img.Tag is not string url || url.Length == 0) return;
        var icon = await ProjectIconCache.GetAsync(url);
        if(icon is not null && (img.Tag as string) == url) img.Source = icon;
    }

    private async Task DoSearchAsync(){
        try{
            _window?.SetStatus("正在搜索…");
            var results = await ModrinthApi.SearchAsync(SearchBox.Text, _browseType);
            var items = results.Select(p => new ProjectItem(p.Id, p.Title, p.Description, p.Downloads,
                p.Published, p.IconUrl)).ToList();
            ProjectList.ItemsSource = items;
            EmptyResultText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ProjectList.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _window?.SetStatus($"搜索完成（{items.Count} 条结果）");
        }
        catch(Exception ex){
            _window?.SetStatus("搜索失败");
            Toast.Error($"搜索失败：{ex.Message}", ex.ToString());
        }
    }

    // ---------- 下载 ----------

    private async void PickFile_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: string id }) return;
        try{
            _window?.SetStatus("正在获取文件列表…");
            var versions = await ModrinthApi.GetVersionsAsync(id);
            var files = versions
                .Select(v => new FileItem(v.VersionName, v.Primary, v.GameVersions, v.Loaders, v.Published))
                .ToList();
            // 光影的二级分类按 OptiFine → Iris 排列
            var loaderOrder = _browseType == "shader" ? new[] { "optifine", "iris" } : null;
            var picked = FilePickWindow.Pick(files, _window, loaderOrder);
            if(picked is null){
                _window?.SetStatus("已取消选择");
                return;
            }
            if(_browseType == "mod")
                await DownloadModAsync(picked.File);
            else if (_browseType == "resourcepack")
                await DownloadResourcepackAsync(picked.File);
            else if (_browseType == "shader")
                await DownloadShaderAsync(picked.File);
            else
                await DownloadPackAsync(picked.File);
        }
        catch(Exception ex){
            _window?.SetStatus("获取文件列表失败");
            Toast.Error($"获取文件列表失败：{ex.Message}", ex.ToString());
        }
    }

    // 下载目标目录：mod → 实例 mods/；资源包 → 实例 resourcepacks/；光影 → 实例 shaderpacks/。未选实例时返回 null。
    private (string? Dir, string Sub) DownloadTarget(){
        var versionName = TargetVersionBox.SelectedItem as string;
        if(versionName is null){
            Toast.Warning("请先在右上角选择安装到哪个实例");
            return (null, "");
        }
        var sub = _browseType switch
        {
            "resourcepack" => "resourcepacks",
            "shader" => "shaderpacks",
            _ => "mods",
        };
        var dir = Path.Combine(AppConfig.Current.GameDir, "versions", versionName, sub);
        Directory.CreateDirectory(dir);
        return (dir, sub);
    }

    private async Task DownloadModAsync(ModrinthFile file){
        var (dir, _) = DownloadTarget();
        if(dir is null) return;
        await DownloadToDirAsync(file, dir, $"下载 Mod：{file.FileName}", "Mod 下载已取消");
    }

    private async Task DownloadResourcepackAsync(ModrinthFile file){
        var (dir, _) = DownloadTarget();
        if(dir is null) return;
        await DownloadToDirAsync(file, dir, $"下载资源包：{file.FileName}", "资源包下载已取消");
    }

    private async Task DownloadShaderAsync(ModrinthFile file){
        var (dir, _) = DownloadTarget();
        if(dir is null) return;
        await DownloadToDirAsync(file, dir, $"下载光影：{file.FileName}", "光影下载已取消");
    }

    private async Task DownloadToDirAsync(ModrinthFile file, string dir, string taskName, string cancelText){
        var destPath = Path.Combine(dir, file.FileName);
        var task = DownloadManager.Start(taskName);
        try{
            _window?.SetStatus($"正在下载 {file.FileName}…", 0.2);
            await DownloadManager.RunAsync(task, ct => ModrinthApi.DownloadAsync(file, dir, ct));
            _window?.SetStatus($"{file.FileName} 下载完成 → {dir}");
            Toast.Success($"已下载到：{dir}");
        }
        catch(OperationCanceledException){
            DeletePartialFile(destPath);
            _window?.SetStatus(cancelText + "，已清理未完成文件");
        }
        catch(Exception ex){
            _window?.SetStatus("下载失败");
            Toast.Error($"下载失败：{ex.Message}", ex.ToString());
        }
    }

    private async Task DownloadPackAsync(ModrinthFile file){
        var tempDir = Path.Combine(CmlPaths.TempDir, "modpacks");
        Directory.CreateDirectory(tempDir);
        var packPath = Path.Combine(tempDir, file.FileName);
        var task = DownloadManager.Start($"下载整合包：{file.FileName}");
        try{
            _window?.SetStatus($"正在下载整合包 {file.FileName}…", 0.1);
            await DownloadManager.RunAsync(task, async ct =>{
                await ModrinthApi.DownloadAsync(file, tempDir, ct);
                await InstallPackCoreAsync(packPath, task, ct);
            });
        }
        catch(OperationCanceledException){
            DeletePartialFile(packPath);
            _window?.SetStatus("整合包下载已取消，已清理未完成文件");
        }
        catch(Exception ex){
            _window?.SetStatus("整合包安装失败");
            Toast.Error($"整合包安装失败：{ex.Message}", ex.ToString());
        }
    }

    // ---------- 整合包导入（拖拽） ----------

    private void Page_DragOver(object sender, DragEventArgs e){
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Page_Drop(object sender, DragEventArgs e){
        if(e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        var pack = files.FirstOrDefault(f =>
            f.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) ||
            f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if(pack is null){
            Toast.Warning("请拖入 .mrpack 或 .zip 整合包文件");
            return;
        }
        await InstallPackAsync(pack);
    }

    private async Task InstallPackAsync(string packPath){
        var task = DownloadManager.Start($"安装整合包：{Path.GetFileName(packPath)}");
        try{
            await DownloadManager.RunAsync(task, ct => InstallPackCoreAsync(packPath, task, ct));
        }
        catch(OperationCanceledException){
            _window?.SetStatus("整合包安装已取消，未完成文件已清理");
        }
        catch(Exception ex){
            _window?.SetStatus("整合包安装失败");
            Toast.Error($"整合包安装失败：{ex.Message}", ex.ToString());
        }
    }

    // 整合包安装核心流程（悬浮窗任务由调用方管理）。
    private async Task InstallPackCoreAsync(string packPath, ActiveDownload task, CancellationToken ct){
        _window?.SetStatus($"正在安装整合包 {Path.GetFileName(packPath)}…", 0);
        task.Name = $"安装整合包：{Path.GetFileName(packPath)}";
        var progress = DownloadManager.ProgressFor(task);
        var result = await ModpackInstaller.InstallAsync(packPath, progress, ct);
        _window?.SetStatus($"整合包安装完成：{result.VersionName}");
        RefreshTargets();
        if(AppConfig.Current.LastInstanceId != result.VersionName){
            AppConfig.Current.LastInstanceId = result.VersionName;
            AppConfig.Current.Save();
        }
        Toast.Success($"整合包安装完成！实例：{result.VersionName} · {result.LoaderType} {result.LoaderVersion}");
    }

    private static void DeletePartialFile(string path){
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
        try { if (File.Exists(path + ".CML-dl")) File.Delete(path + ".CML-dl"); } catch { /* ignore */ }
    }

    private void RefreshTarget_Click(object sender, RoutedEventArgs e) => RefreshTargets();
}
