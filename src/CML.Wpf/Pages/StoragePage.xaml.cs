using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace CML.Wpf.Pages;

public partial class StoragePage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private bool _scanning;

    public StoragePage(){
        InitializeComponent();
        Loaded += (_, _) => _ = RefreshAsync();
    }

    public void Attach(MainWindow window) => _window = window;

    public sealed class SizeRow{
        public string Label { get; init; } = "";
        public long Bytes { get; init; }
        public string SizeText => FormatSize(Bytes);
        public double Share { get; init; }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / 1073741824.0:F2} GB",
        >= 1L << 20 => $"{bytes / 1048576.0:F1} MB",
        >= 1L << 10 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes} B",
    };

    private static long DirSize(DirectoryInfo dir){
        try{
            long sum = 0;
            foreach(var f in dir.EnumerateFiles("*", SearchOption.AllDirectories)){
                try { sum += f.Length; } catch { /* 单个文件失败不阻断统计 */ }
            }
            return sum;
        }
        catch { return 0; }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private async Task RefreshAsync(){
        if(_scanning) return;
        _scanning = true;
        try{
            var gameDir = AppConfig.Current.GameDir;
            var dataRoot = CmlPaths.DataDir;

            var (versions, libraries, assets, others, instances, tempBytes) =
                await Task.Run(() => Compute(gameDir, dataRoot));

            var total = versions + libraries + assets + others;
            HeroTotalText.Text = FormatSize(total);
            TotalChipText.Text = $"游戏数据 {FormatSize(total)} · 可清理缓存 {FormatSize(tempBytes)}";

            double Share(long v) => total > 0 ? Math.Max(2, v * 100.0 / total) : 0;
            CategoryItems.ItemsSource = new[]
            {
                new SizeRow { Label = "版本（versions）", Bytes = versions, Share = Share(versions) },
                new SizeRow { Label = "库文件（libraries）", Bytes = libraries, Share = Share(libraries) },
                new SizeRow { Label = "资源（assets）", Bytes = assets, Share = Share(assets) },
                new SizeRow { Label = "其他", Bytes = others, Share = Share(others) },
            };
            CategoryEmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

            InstanceSizeItems.ItemsSource = instances;
            InstanceEmptyText.Visibility = instances.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _scanning = false;
        }
    }

    private static (long versions, long libraries, long assets, long others, List<SizeRow> instances, long tempBytes)
        Compute(string gameDir, string dataRoot){
        long Ver(DirectoryInfo? d) => d is { Exists: true } ? DirSize(d) : 0;

        var root = new DirectoryInfo(gameDir);
        var versionsDir = new DirectoryInfo(Path.Combine(gameDir, "versions"));
        var librariesDir = new DirectoryInfo(Path.Combine(gameDir, "libraries"));
        var assetsDir = new DirectoryInfo(Path.Combine(gameDir, "assets"));
        var totalGame = Ver(root);
        var versions = Ver(versionsDir);
        var libraries = Ver(librariesDir);
        var assets = Ver(assetsDir);
        var others = Math.Max(0, totalGame - versions - libraries - assets);

        // 各实例占用：versions 下的每个子目录
        var instances = new List<SizeRow>();
        if(versionsDir.Exists){
            foreach(var d in versionsDir.EnumerateDirectories()){
                try { instances.Add(new SizeRow { Label = d.Name, Bytes = DirSize(d) }); }
                catch { /* 目录访问失败跳过 */ }
            }
            instances.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        }

        // 可清理缓存：%TEMP%\CML + 7 天前的日志
        var tempRoot = new DirectoryInfo(CmlPaths.TempDir);
        var tempBytes = Ver(tempRoot);
        var logsDir = new DirectoryInfo(Path.Combine(dataRoot, "logs"));
        if(logsDir.Exists){
            var cutoff = DateTime.UtcNow.AddDays(-7);
            foreach(var f in logsDir.EnumerateFiles()){
                try { if (f.LastWriteTimeUtc < cutoff) tempBytes += f.Length; }
                catch { /* 忽略 */ }
            }
        }

        return (versions, libraries, assets, others, instances, tempBytes);
    }

    private void CleanCache_Click(object sender, RoutedEventArgs e){
        _window?.ShowConfirm("清理缓存",
            "将删除下载临时文件（%TEMP%\\CML）与 7 天前的日志文件。\n游戏数据（版本 / 库 / 资源）不受影响。",
            "确认清理", () =>{
                try{
                    var tempRoot = CmlPaths.TempDir;
                    if(Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);

                    var logsDir = CmlPaths.LogsDir;
                    var cutoff = DateTime.Now.AddDays(-7);
                    if(Directory.Exists(logsDir))
                        foreach(var f in new DirectoryInfo(logsDir).EnumerateFiles())
                            if(f.LastWriteTime < cutoff)
                                f.Delete();

                    _window?.SetStatus("缓存已清理");
                    _ = RefreshAsync();
                }
                catch(Exception ex){
                    _window?.ReportError($"清理缓存失败：{ex}");
                }
            });
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e){
        var dir = CmlPaths.DataDir;
        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }
}
