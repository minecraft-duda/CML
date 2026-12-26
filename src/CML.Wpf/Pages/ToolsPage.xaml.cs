using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CML.Core.Net;

namespace CML.Wpf.Pages;

// 工具箱：服务器状态查询 / 玩家 UUID 与头像查询 / 实例存档备份。
public partial class ToolsPage : UserControl, IStatusConsumer{
    private MainWindow? _window;
    private System.Windows.Media.Imaging.BitmapSource? _avatarImage; // 当前查询到的头像（官方皮肤裁剪）
    private string? _playerId;    // 当前查询到的玩家（正版 uuid 或离线名）

    public ToolsPage(){
        InitializeComponent();
    }

    public void Attach(MainWindow window){
        _window = window;
        var versions = McVersion.Scan(AppConfig.Current.GameDir);
        BackupInstanceBox.ItemsSource = versions.Select(x => x.Name).ToList();
        if(BackupInstanceBox.Items.Count > 0) BackupInstanceBox.SelectedIndex = 0;
    }

    // ---------- 三态切换 ----------
    private void ShowEntry(){
        EntryPanel.Visibility = Visibility.Visible;
        ServerPanel.Visibility = Visibility.Collapsed;
        PlayerPanel.Visibility = Visibility.Collapsed;
        BackupPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowPanel(UIElement panel){
        EntryPanel.Visibility = Visibility.Collapsed;
        ServerPanel.Visibility = panel == ServerPanel ? Visibility.Visible : Visibility.Collapsed;
        PlayerPanel.Visibility = panel == PlayerPanel ? Visibility.Visible : Visibility.Collapsed;
        BackupPanel.Visibility = panel == BackupPanel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EntryServer_Click(object sender, RoutedEventArgs e) => ShowPanel(ServerPanel);
    private void EntryPlayer_Click(object sender, RoutedEventArgs e) => ShowPanel(PlayerPanel);
    private void EntryBackup_Click(object sender, RoutedEventArgs e) => ShowPanel(BackupPanel);
    private void Back_Click(object sender, RoutedEventArgs e) => ShowEntry();

    // ---------- 服务器状态 ----------
    private void ServerBox_KeyDown(object sender, KeyEventArgs e){
        if(e.Key == Key.Enter) _ = QueryServerAsync();
    }

    private async void ServerQuery_Click(object sender, RoutedEventArgs e) => await QueryServerAsync();

    private async Task QueryServerAsync(){
        var address = ServerBox.Text.Trim();
        if(address.Length == 0){
            Toast.Warning("请输入服务器地址");
            return;
        }
        ServerQueryBtn.IsEnabled = false;
        ServerQueryBtn.Content = "查询中…";
        try{
            var status = await ServerPing.QueryAsync(address);
            ServerMotdText.Text = string.IsNullOrWhiteSpace(status.Motd) ? "（无 MOTD）" : status.Motd;
            ServerMetaText.Text = $"版本 {status.Version} · 延迟 {status.LatencyMs} ms";
            ServerPlayersText.Text = $"在线 {status.Online} / {status.Max}";
            ServerIcon.Source = status.Favicon is null ? null : ToBitmap(status.Favicon);
            ServerResult.Visibility = Visibility.Visible;
            _window?.SetStatus($"服务器 {address} 查询成功");
        }
        catch(Exception ex){
            ServerResult.Visibility = Visibility.Collapsed;
            _window?.ReportError($"服务器查询失败：{address}\n{ex}");
        }
        finally{
            ServerQueryBtn.IsEnabled = true;
            ServerQueryBtn.Content = "查询";
        }
    }

    private static BitmapImage ToBitmap(byte[] bytes){
        var img = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    // ---------- 玩家查询 ----------
    private void PlayerBox_KeyDown(object sender, KeyEventArgs e){
        if(e.Key == Key.Enter) _ = QueryPlayerAsync();
    }

    private async void PlayerQuery_Click(object sender, RoutedEventArgs e) => await QueryPlayerAsync();

    private async Task QueryPlayerAsync(){
        var name = PlayerBox.Text.Trim();
        if(name.Length == 0){
            Toast.Warning("请输入玩家名");
            return;
        }
        PlayerQueryBtn.IsEnabled = false;
        PlayerQueryBtn.Content = "查询中…";
        try{
            string uuid;
            bool offline;
            BitmapSource? avatar = null;
            try{
                // 正版查询：Mojang profile API（uuid 无连字符）
                var text = await HttpUtil.GetStringAsync($"https://api.mojang.com/users/profiles/minecraft/{name}");
                if(System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject profile
                   || profile["id"]?.GetValue<string>() is not { Length: 32 } id)
                    throw new IOException("未找到");
                uuid = FormatUuid(id);
                offline = false;
                _playerId = id;
                avatar = await PlayerAvatar.GetAsync(id); // 官方皮肤裁脸，失败时显示占位图标
            }
            catch{
                // 查不到 = 离线 UUID：MD5("OfflinePlayer:" + name) 构造 v3
                uuid = OfflineUuid(name);
                offline = true;
                _playerId = name;
            }

            PlayerNameText.Text = name;
            PlayerTypeText.Text = offline ? "离线 UUID（仅本机有效）" : "正版账号";
            PlayerUuidText.Text = uuid;
            PlayerResult.Visibility = Visibility.Visible;
            SaveAvatarBtn.IsEnabled = avatar is not null;

            if(PlayerNameText.Text == name) PlayerIcon.Source = avatar; // 防连续查询错位
            _avatarImage = avatar;
            _window?.SetStatus(offline ? $"玩家 {name} 不存在于 Mojang，已按离线规则计算 UUID" : $"玩家 {name} 查询成功");
        }
        finally{
            PlayerQueryBtn.IsEnabled = true;
            PlayerQueryBtn.Content = "查询";
        }
    }

    // 32 位无连字符 uuid → 标准格式 8-4-4-4-12。
    private static string FormatUuid(string hex) =>
        $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";

    // 离线 UUID：MD5("OfflinePlayer:" + name)，v3（与原版 OfflinePlayer 一致）。
    private static string OfflineUuid(string name){
        var hash = System.Security.Cryptography.MD5.HashData(
            System.Text.Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // variant
        return FormatUuid(Convert.ToHexString(hash).ToLowerInvariant());
    }

    private void SaveAvatar_Click(object sender, RoutedEventArgs e){
        if(_avatarImage is null || _playerId is null) return;
        try{
            var dir = Path.Combine(AppConfig.Current.GameDir, "CML", "avatars");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"{_playerId}.png");
            using var fs = File.Create(file);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(_avatarImage));
            enc.Save(fs);
            _window?.SetStatus($"头像已保存：{file}");
        }
        catch(Exception ex){
            _window?.ReportError($"头像保存失败：{ex}");
        }
    }

    // ---------- 存档备份 ----------
    private async void Backup_Click(object sender, RoutedEventArgs e){
        var instance = BackupInstanceBox.SelectedItem as string;
        if(instance is null){
            Toast.Warning("该游戏目录下没有实例，无法备份");
            return;
        }
        var saves = Path.Combine(AppConfig.Current.GameDir, "versions", instance, "saves");
        if(!Directory.Exists(saves) || !Directory.EnumerateDirectories(saves).Any()){
            Toast.Warning($"实例 {instance} 没有存档（saves 为空）");
            return;
        }
        var outDir = Path.Combine(AppConfig.Current.GameDir, "backups");
        Directory.CreateDirectory(outDir);
        var zipPath = Path.Combine(outDir, $"{instance}-{DateTime.Now:yyyyMMdd-HHmmss}.zip");

        BackupBtn.IsEnabled = false;
        BackupBtn.Content = "备份中…";
        try{
            await Task.Run(() =>{
                if(File.Exists(zipPath)) File.Delete(zipPath);
                ZipFile.CreateFromDirectory(saves, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            });
            var size = new FileInfo(zipPath).Length;
            BackupMetaText.Text = $"最近备份：{Path.GetFileName(zipPath)}（{size / 1048576.0:F1} MB）";
            _window?.SetStatus($"实例 {instance} 存档已备份");
        }
        catch(Exception ex){
            _window?.ReportError($"备份失败：{ex}");
        }
        finally{
            BackupBtn.IsEnabled = true;
            BackupBtn.Content = "立即备份";
        }
    }
}
