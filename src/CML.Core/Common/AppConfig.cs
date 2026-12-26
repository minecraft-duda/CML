using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CML.Core.Common;

// 全局配置（存储于 %APPDATA%\CML\config.json）。
public sealed class AppConfig{
    // .minecraft 主目录，默认在启动器 exe 所在目录下。
    public string GameDir { get; set; } = Path.Combine(AppContext.BaseDirectory, ".minecraft");

    // 手动指定的 Java 可执行文件路径，留空则自动搜索。
    public string JavaPath { get; set; } = "";

    // 最大内存（MB）。
    public int MemoryMaxMb { get; set; } = 4096;

    // 最小内存（MB）。
    public int MemoryMinMb { get; set; } = 1024;

    // 下载源策略：auto（BMCLAPI 优先）/ official（官方优先）。
    public string DownloadSource { get; set; } = "auto";

    // 微软登录 ClientId。留空时使用内置的官方 Minecraft Launcher 公开客户端（无需自行申请）。
    public string MsClientId { get; set; } = "";

    // 官方 Minecraft Launcher 的公开客户端 ID（public client，PKCE 流程），各启动器通用。
    public const string DefaultMsClientId = "00000000402b5328";

    // 窗口宽度/高度（保持简单，不做完整窗口状态管理）。
    public int WindowWidth { get; set; } = 1100;
    public int WindowHeight { get; set; } = 700;

    // 启动窗口分辨率（0 = 使用游戏默认窗口大小）。
    public int LaunchWindowWidth { get; set; }
    public int LaunchWindowHeight { get; set; }

    // 上次选中的实例名（启动页记忆）。
    public string LastInstanceId { get; set; } = "";

    // 调试模式：启动游戏时显示实时日志控制台；关闭则仅提示条提示。后台文件日志始终记录。
    public bool DebugMode { get; set; }

    // 背景主题键（见 CML.Wpf.Theme.BackgroundThemes 的预设，如 aurora / sakura / mint / violet / sunset）。
    public string BackgroundTheme { get; set; } = "aurora";

    [JsonIgnore]
    public bool PreferBmclapi => !string.Equals(DownloadSource, "official", StringComparison.OrdinalIgnoreCase);

    public string EffectiveMsClientId =>
        string.IsNullOrWhiteSpace(MsClientId) ? DefaultMsClientId : MsClientId;

    // ---------- 存取 ----------

    private static string Dir => CmlPaths.DataDir;
    private static string FilePath => Path.Combine(Dir, "config.json");

    private static readonly object LoadLock = new();
    private static AppConfig? _current;

    public static AppConfig Current
    {
        get
        {
            lock(LoadLock){
                if(_current != null) return _current;
                _current = Load();
                return _current;
            }
        }
    }

    public static AppConfig Load(){
        try{
            if(File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new AppConfig();
        }
        catch
        {
            // 配置损坏时回退默认值
        }
        return new AppConfig();
    }

    // 先写临时文件再替换，避免写入中断导致配置损坏
    public void Save(){
        Directory.CreateDirectory(Dir);
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, overwrite: true);
    }
}
