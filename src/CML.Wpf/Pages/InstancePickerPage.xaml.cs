using System.IO;
using System.Windows;
using System.Windows.Controls;
using CML.Core.Minecraft;

namespace CML.Wpf.Pages;

// 列表行视图模型。
public sealed class InstanceRow{
    public required McVersion Version { get; init; }
    public bool IsCurrent { get; init; }

    public string Name => Version.Name;
    public string LoaderLabel => Version.LoaderLabel;
    public string Dir => Version.VersionDir;
    public string TypeText => Version.VersionType;
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TypeVisibility => Version.VersionType is "unknown" or "" ? Visibility.Collapsed : Visibility.Visible;
    public string UseText => IsCurrent ? "当前" : "使用";
    public bool IsUsable => !IsCurrent;
}

// 实例选择页：浏览 / 使用 / 管理 / 删除实例（对应 CML 的 InstancePickerPage 设计）。
public partial class InstancePickerPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private List<McVersion> _versions = [];

    public InstancePickerPage(){
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    public void Attach(MainWindow window){
        _window = window;
        Reload();
    }

    private void Reload(){
        _versions = McVersion.Scan(AppConfig.Current.GameDir);
        ApplyFilter();
    }

    private void ApplyFilter(){
        var keyword = FilterBox.Text.Trim();
        var current = AppConfig.Current.LastInstanceId;
        IEnumerable<McVersion> list = _versions;
        if(keyword.Length > 0)
            list = list.Where(v => v.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        var rows = list.Select(v => new InstanceRow
        {
            Version = v,
            IsCurrent = v.Name == current,
        }).ToList();
        InstanceItems.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InstanceItems.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Back_Click(object sender, RoutedEventArgs e) => _window?.Navigate("launch");

    private void NewInstance_Click(object sender, RoutedEventArgs e) => _window?.Navigate("download");

    private void Use_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: InstanceRow row }) return;
        AppConfig.Current.LastInstanceId = row.Version.Name;
        AppConfig.Current.Save();
        _window?.SetStatus($"已选择实例 {row.Version.Name}");
        _window?.Navigate("launch");
    }

    private void Manage_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: InstanceRow row }) return;
        _window?.OpenInstanceManage(row.Version);
    }

    private void Delete_Click(object sender, RoutedEventArgs e){
        if(sender is not Button { Tag: InstanceRow row }) return;
        var v = row.Version;
        if(GameLauncher.RunningGames.Any(g => g.Version.Name == v.Name)){
            Toast.Warning($"游戏 {v.Name} 正在运行，请先退出游戏再删除实例");
            return;
        }
        _window?.ShowConfirm("删除实例",
            $"将删除实例「{v.Name}」及其游戏目录（含 mods、config、存档）。该操作不可撤销。\n\n目录：{v.VersionDir}",
            "确认删除", () =>{
                try{
                    Directory.Delete(v.VersionDir, true);
                    CMLLog.Info($"实例 {v.Name} 已删除：{v.VersionDir}");
                    _window?.SetStatus($"实例 {v.Name} 已删除");
                    if(AppConfig.Current.LastInstanceId == v.Name){
                        AppConfig.Current.LastInstanceId = "";
                        AppConfig.Current.Save();
                    }
                }
                catch(Exception ex){
                    Toast.Error($"删除失败：{ex.Message}", ex.ToString());
                }
                Reload();
            });
    }
}
