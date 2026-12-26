using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CML.Core.Minecraft;

namespace CML.Wpf.Pages;

// Java 选项（下拉项）。
public sealed record JavaOption(string Label, string? Path);

// 版本设置页：Java 运行时、启动窗口分辨率、实例游戏目录（对应 CML 的 LaunchSettingsPage 设计）。
public partial class LaunchSettingsPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private List<JavaOption> _options = [];

    public LaunchSettingsPage(){
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    public void Attach(MainWindow window){
        _window = window;
        Reload();
    }

    private void Reload(){
        var current = AppConfig.Current.LastInstanceId;
        var version = McVersion.Scan(AppConfig.Current.GameDir)
            .FirstOrDefault(v => v.Name == current);
        CurrentChipText.Text = string.IsNullOrEmpty(current) ? "未选择实例" : $"当前实例：{current}";
        InstanceDirBox.Text = version?.VersionDir ?? "";

        FillJavas();

        var w = AppConfig.Current.LaunchWindowWidth;
        var h = AppConfig.Current.LaunchWindowHeight;
        LaunchWBox.Text = w > 0 ? w.ToString() : "";
        LaunchHBox.Text = h > 0 ? h.ToString() : "";
    }

    private void FillJavas(){
        _options = [new JavaOption("自动选择（推荐）", null)];
        _options.AddRange(JavaFinder.FindAll()
            .Select(j => new JavaOption($"Java {j.Major} — {j.Path}", j.Path)));
        // 手动指定的路径即使探测不到也显示出来，便于改回
        var manual = AppConfig.Current.JavaPath;
        if(manual.Length > 0 && _options.All(o => o.Path != manual))
            _options.Add(new JavaOption($"手动指定 — {manual}", manual));

        JavaBox.ItemsSource = _options;
        JavaCountMeta.Text = $"本机探测到 {_options.Count - 1} 个 Java 运行时";
        var selected = _options.FindIndex(o => o.Path == AppConfig.Current.JavaPath);
        JavaBox.SelectedIndex = selected < 0 ? 0 : selected;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _window?.Navigate("launch");

    private void Java_SelectionChanged(object sender, SelectionChangedEventArgs e){
        // XAML 解析阶段提前触发时直接忽略
        if(!IsLoaded) return;
        if(JavaBox.SelectedItem is not JavaOption option) return;
        AppConfig.Current.JavaPath = option.Path ?? "";
        AppConfig.Current.Save();
        _window?.SetStatus(option.Path is null
            ? "Java：自动选择（按实例需求匹配）"
            : $"Java：{option.Path}");
    }

    private void RescanJava_Click(object sender, RoutedEventArgs e){
        JavaFinder.InvalidateCache();
        FillJavas();
        _window?.SetStatus($"重新探测完成，找到 {JavaFinder.FindAll().Count} 个 Java 运行时");
    }

    private void OpenDir_Click(object sender, RoutedEventArgs e){
        var dir = InstanceDirBox.Text;
        if(dir.Length == 0 || !Directory.Exists(dir)){
            Toast.Warning("尚未选择实例或目录不存在");
            return;
        }
        try{
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { /* ignore */ }
    }

    private void Save_Click(object sender, RoutedEventArgs e){
        var config = AppConfig.Current;
        config.LaunchWindowWidth = ParseSize(LaunchWBox.Text);
        config.LaunchWindowHeight = ParseSize(LaunchHBox.Text);
        config.Save();
        _window?.SetStatus(config.LaunchWindowWidth > 0 && config.LaunchWindowHeight > 0
            ? $"已保存：启动窗口 {config.LaunchWindowWidth} x {config.LaunchWindowHeight}"
            : "已保存：启动窗口使用游戏默认大小");
    }

    private static int ParseSize(string text) =>
        int.TryParse(text.Trim(), out var v) ? Math.Clamp(v, 0, 7680) : 0;
}
