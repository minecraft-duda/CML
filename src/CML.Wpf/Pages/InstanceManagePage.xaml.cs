using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CML.Core.Net;

namespace CML.Wpf.Pages;

// 实例管理页：mod 卡片列表（含版本号）、查看在线信息/更新、重命名、修改加载器、删除实例。
public partial class InstanceManagePage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private McVersion? _version;

    public InstanceManagePage(){
        InitializeComponent();
    }

    public void Attach(MainWindow window){
        _window = window;
        Reload();
    }

    // 指定要管理的实例（MainWindow 导航前调用，实际渲染在 Attach）。
    public void Load(McVersion v) => _version = v;

    private void Reload(){
        var v = _version;
        if(v is null) return;
        if(!Directory.Exists(v.VersionDir)){
            _window?.SetStatus("该实例已不存在");
            _window?.Navigate("instances");
            return;
        }

        NameText.Text = v.Name;
        LoaderText.Text = v.LoaderLabel;
        var baseVer = v.BaseVersion;
        BaseChip.Visibility = baseVer is not null && baseVer != v.Name ? Visibility.Visible : Visibility.Collapsed;
        BaseText.Text = baseVer is null ? "" : $"基础 {baseVer}";
        DirText.Text = v.VersionDir;

        var modsDir = Path.Combine(v.VersionDir, "mods");
        var mods = Directory.Exists(modsDir) ? ModScanner.Scan(modsDir) : [];
        ModItems.ItemsSource = mods.Select(m => new ModManageRow(m)).ToList();
        ModCountText.Text = mods.Count == 0
            ? "该实例没有安装 Mod（mods 目录为空或不存在）"
            : $"共 {mods.Count} 个 Mod";
        ModItems.Visibility = mods.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Visibility = mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _window?.Navigate("launch");

    // ---------- 查看在线信息 / 更新 ----------
    private async void ViewInfo_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: ModManageRow row } btn) return;
        var mod = row.Mod;
        var owner = Window.GetWindow(this);
        btn.IsEnabled = false;
        btn.Content = "加载中…";
        try{
            var sha1 = await ComputeSha1Async(mod.FilePath);
            var projectId = sha1 is null ? null : await ModrinthApi.FindProjectIdBySha1Async(sha1);
            if(projectId is null){
                Toast.Warning($"{mod.Name} 不是来自 Modrinth，无法查看在线信息");
                return;
            }
            var versions = await ModrinthApi.GetVersionsAsync(projectId);
            var files = versions
                .Select(x => new FileItem(x.VersionName, x.Primary, x.GameVersions, x.Loaders, x.Published))
                .ToList();
            if(files.Count == 0){
                Toast.Warning("该项目在 Modrinth 上没有版本文件");
                return;
            }
            var picked = FilePickWindow.Pick(files, owner);
            if(picked is null) return;
            await ModrinthApi.DownloadAsync(picked.File, Path.GetDirectoryName(mod.FilePath)!);
            _window?.SetStatus($"已下载 {picked.File.FileName}，重启游戏后生效");
        }
        catch(Exception ex){
            Toast.Error($"加载 mod 信息失败：{ex.Message}", ex.ToString());
        }
        finally{
            btn.IsEnabled = true;
            btn.Content = "查看信息";
        }
    }

    // ---------- 重命名实例 ----------
    private void Rename_Click(object sender, RoutedEventArgs e){
        var v = _version;
        if(v is null) return;
        if(IsRunning(v)) return;
        var newName = PromptName(Window.GetWindow(this), v.Name);
        if(newName is null || newName == v.Name) return;
        if(Directory.Exists(Path.Combine(Path.GetDirectoryName(v.VersionDir)!, newName))){
            Toast.Warning($"已存在名为 {newName} 的实例目录");
            return;
        }
        try{
            RenameInstance(v, newName);
            if(AppConfig.Current.LastInstanceId == v.Name){
                AppConfig.Current.LastInstanceId = newName;
                AppConfig.Current.Save();
            }
            CMLLog.Info($"实例 {v.Name} 已重命名为 {newName}：{v.VersionDir}");
            _window?.SetStatus($"实例 {v.Name} 已重命名为 {newName}");
            var latest = McVersion.Scan(AppConfig.Current.GameDir).FirstOrDefault(x => x.Name == newName);
            if(latest is not null){
                _version = latest;
                Reload();
            }
        }
        catch(Exception ex){
            Toast.Error($"重命名失败：{ex.Message}", ex.ToString());
        }
    }

    // ---------- 删除实例 ----------
    private void Delete_Click(object sender, RoutedEventArgs e){
        var v = _version;
        if(v is null) return;
        if(IsRunning(v)) return;
        _window?.ShowConfirm("删除实例",
            $"将删除实例「{v.Name}」及其游戏目录（含 mods、config、存档）。该操作不可撤销。\n\n目录：{v.VersionDir}",
            "确认删除", () =>{
                try{
                    Directory.Delete(v.VersionDir, true);
                    CMLLog.Info($"实例 {v.Name} 已删除：{v.VersionDir}");
                    if(AppConfig.Current.LastInstanceId == v.Name){
                        AppConfig.Current.LastInstanceId = "";
                        AppConfig.Current.Save();
                    }
                    _window?.SetStatus($"实例 {v.Name} 已删除");
                }
                catch(Exception ex){
                    Toast.Error($"删除失败：{ex.Message}", ex.ToString());
                    return;
                }
                _window?.Navigate("instances");
            });
    }

    // ---------- 修改加载器 ----------
    private void ModifyLoader_Click(object sender, RoutedEventArgs e){
        var v = _version;
        if(v is null) return;
        if(IsRunning(v)) return;
        var owner = Window.GetWindow(this);
        var baseVer = v.BaseVersion;
        if(baseVer is null){
            Toast.Warning("无法确定该实例的基础 MC 版本，暂不支持修改加载器");
            return;
        }
        var pick = PickLoader(owner, v, baseVer);
        if(pick is null) return;
        RunChangeLoader(owner, v, baseVer, pick.Value.Type, pick.Value.Version);
    }

    private bool IsRunning(McVersion v){
        if(!GameLauncher.RunningGames.Any(g => g.Version.Name == v.Name)) return false;
        Toast.Warning($"游戏 {v.Name} 正在运行，请先退出游戏再操作");
        return true;
    }

    // 后台执行加载器修改（全局下载任务），成功后刷新本页。
    private async void RunChangeLoader(Window owner, McVersion v, string baseVer, string type, string version){
        var label = type == "vanilla" ? "原版" : $"{type} {version}";
        var task = DownloadManager.Start($"修改加载器：{v.Name} → {label}");
        try{
            var progress = DownloadManager.ProgressFor(task);
            await DownloadManager.RunAsync(task, ct =>
                ModpackInstaller.ChangeLoaderAsync(AppConfig.Current.GameDir, v.Name, v.VersionDir,
                    baseVer, type, version, progress, ct));
        }
        catch(OperationCanceledException){
            Toast.Info("修改已取消，实例保持原样");
            return;
        }
        catch(Exception ex){
            Toast.Error($"修改加载器失败：{ex.Message}", ex.ToString());
            return;
        }
        _window?.SetStatus($"实例 {v.Name} 的加载器已改为 {label}");
        var latest = McVersion.Scan(AppConfig.Current.GameDir).FirstOrDefault(x => x.Name == v.Name);
        if(latest is not null){
            _version = latest;
            Reload();
        }
    }

    // ---------- 辅助 ----------
    private static async Task<string?> ComputeSha1Async(string path){
        try{
            await using var fs = File.OpenRead(path);
            return Convert.ToHexString(await SHA1.HashDataAsync(fs)).ToLowerInvariant();
        }
        catch{
            return null;
        }
    }

    // 重命名实例目录，并同步改名 json/jar 文件、更新 json 内的 id。
    private static void RenameInstance(McVersion v, string newName){
        var newDir = Path.Combine(Path.GetDirectoryName(v.VersionDir)!, newName);
        Directory.Move(v.VersionDir, newDir);

        var oldJson = Path.Combine(newDir, v.Name + ".json");
        var oldJar = Path.Combine(newDir, v.Name + ".jar");
        var newJson = Path.Combine(newDir, newName + ".json");
        var newJar = Path.Combine(newDir, newName + ".jar");

        if(File.Exists(oldJson)){
            var json = JsonNode.Parse(File.ReadAllText(oldJson)) as JsonObject;
            if(json is not null){
                json["id"] = newName;
                File.WriteAllText(newJson, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Delete(oldJson);
            }
            else{
                File.Move(oldJson, newJson);
            }
        }
        if(File.Exists(oldJar)) File.Move(oldJar, newJar);
    }

    private static string? PromptName(Window owner, string current){
        var box = new TextBox { Text = current, Margin = new Thickness(12, 12, 12, 4) };
        var ok = new Button { Content = "确定", Width = 80, Height = 26, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", Width = 80, Height = 26, IsCancel = true };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 12, 12),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var tip = new TextBlock
        {
            Margin = new Thickness(12, 0, 12, 0),
            Foreground = Brushes.Gray,
            FontSize = 11,
            Text = "新名称将同时用作目录名、json id 与主 jar 文件名",
        };

        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = "输入新的实例名称：",
            Margin = new Thickness(12, 10, 12, 0),
            FontWeight = FontWeights.Bold,
        });
        root.Children.Add(box);
        root.Children.Add(tip);
        root.Children.Add(buttons);

        var dlg = new Window
        {
            Title = "重命名实例",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Content = root,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
        };

        var result = new string?[1];
        ok.Click += (_, _) =>{
            var name = box.Text.Trim();
            if(name.Length == 0){
                Toast.Warning("名称不能为空");
                return;
            }
            if(name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0){
                Toast.Warning("名称包含非法字符");
                return;
            }
            result[0] = name;
            dlg.DialogResult = true;
        };
        cancel.Click += (_, _) => dlg.Close();

        dlg.ShowDialog();
        return result[0];
    }

    // 修改加载器：选择目标加载器与版本（原版无需版本）。返回 null 表示取消。
    private static (string Type, string Version)? PickLoader(Window owner, McVersion v, string baseVer){
        var typeBox = new ComboBox { MinWidth = 240, Height = 30 };
        foreach(var (label, tag) in new[]{
            ("原版（移除加载器）", "vanilla"), ("Fabric", "fabric"),
            ("Forge", "forge"), ("NeoForge（无法通过启动器下载）", "neoforge"), ("OptiFine", "optifine") }){
            if(tag == "neoforge"){
                typeBox.Items.Add(new ComboBoxItem
                {
                    Tag = tag,
                    Content = new TextBlock { Text = label, TextDecorations = TextDecorations.Strikethrough },
                });
            }
            else{
                typeBox.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
            }
        }
        typeBox.SelectedIndex = 0;
        var verBox = new ComboBox { MinWidth = 240, Height = 30, Margin = new Thickness(0, 8, 0, 0), IsEnabled = false };
        var status = new TextBlock
        {
            Margin = new Thickness(0, 8, 0, 0), Foreground = Brushes.Gray, FontSize = 11,
            Text = $"当前：{v.LoaderLabel} · 基础版本 {baseVer}",
        };

        typeBox.SelectionChanged += async (_, _) =>{
            var tag = (typeBox.SelectedItem as ComboBoxItem)?.Tag as string;
            verBox.Items.Clear();
            verBox.IsEnabled = false;
            if(tag is null or "vanilla") return;
            if(tag == "neoforge"){
                status.Text = "NeoForge 无法通过启动器修改，请前往官网手动安装";
                return;
            }
            status.Text = "正在获取版本列表…";
            try{
                List<string> subs = tag switch
                {
                    "fabric" => await FabricInstaller.GetLoaderVersionsAsync(baseVer),
                    "forge" => await ForgeInstaller.GetVersionsAsync(baseVer),
                    "neoforge" => (await NeoForgeInstaller.GetVersionsAsync(baseVer)).Select(x => x.Display).ToList(),
                    "optifine" => await OptiFineInstaller.GetVersionsAsync(baseVer),
                    _ => [],
                };
                foreach(var s in subs) verBox.Items.Add(s);
                if(subs.Count > 0){
                    verBox.IsEnabled = true;
                    verBox.SelectedIndex = 0;
                    status.Text = $"共 {subs.Count} 个可用版本";
                }
                else{
                    status.Text = "该 MC 版本没有可用的加载器版本";
                }
            }
            catch(Exception ex){
                status.Text = $"获取版本列表失败：{ex.Message}";
            }
        };

        var ok = new Button { Content = "开始修改", Width = 90, Height = 28, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "取消", Width = 80, Height = 28, IsCancel = true };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 12, 12),
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(14, 12, 14, 0) };
        root.Children.Add(new TextBlock
        {
            Text = "选择新的加载器（mods、存档等实例数据会保留）",
            FontWeight = FontWeights.Bold,
        });
        root.Children.Add(new TextBlock
        {
            Text = "加载器类型：", Margin = new Thickness(0, 10, 0, 4), FontSize = 11.5,
        });
        root.Children.Add(typeBox);
        root.Children.Add(new TextBlock
        {
            Text = "加载器版本：", Margin = new Thickness(0, 8, 0, 4), FontSize = 11.5,
        });
        root.Children.Add(verBox);
        root.Children.Add(status);
        root.Children.Add(buttons);

        var dlg = new Window
        {
            Title = "修改加载器",
            Width = 340,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Content = root,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
        };

        var result = new (string, string)?[1];
        ok.Click += (_, _) =>{
            var tag = (typeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "vanilla";
            if(tag == "neoforge"){
                Toast.Warning("NeoForge 无法通过启动器修改，请前往 NeoForge 官网下载安装器手动安装");
                return;
            }
            if(tag != "vanilla"){
                if(verBox.SelectedItem is not string ver || ver.Length == 0){
                    Toast.Warning("请先选择加载器版本");
                    return;
                }
                result[0] = (tag, ver);
            }
            else{
                result[0] = ("vanilla", "");
            }
            dlg.DialogResult = true;
        };
        cancel.Click += (_, _) => dlg.Close();

        dlg.ShowDialog();
        return result[0];
    }
}

// mod 行视图模型（图标从 jar 内置图片解码而来，没有则回退占位）。
public sealed class ModManageRow{
    public ModManageRow(ModInfo mod){
        Mod = mod;
        if(mod.Icon is { Length: > 0 } bytes){
            try{
                var bmp = new BitmapImage();
                using var ms = new MemoryStream(bytes);
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                IconSource = bmp;
            }
            catch{
                IconSource = null;
            }
        }
    }

    public ModInfo Mod { get; }
    public ImageSource? IconSource { get; }
    public Visibility IconVisibility => IconSource is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility FallbackVisibility => IconSource is null ? Visibility.Visible : Visibility.Collapsed;
    public string Name => Mod.Name;
    public string VersionLabel => $"v{Mod.Version}";
    public Visibility VersionVisibility => Mod.Version.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Meta => string.Join(" · ",
        new[] { Mod.Authors, Mod.Loader, Mod.FileName }.Where(s => s.Length > 0));
    public string Description => Mod.Description;
    public Visibility DescVisibility => Mod.Description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}
