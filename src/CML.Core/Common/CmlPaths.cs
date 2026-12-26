using System.IO;

namespace CML.Core.Common;

// 数据目录统一管理：%APPDATA%\CML。 首次访问时若发现旧版数据目录 %APPDATA%\CMCL，自动整体迁移（accounts/config/logs 一次到位）。
public static class CmlPaths{
    private static readonly object InitLock = new();
    private static bool _initialized;
    private static string _dir = "";

    // 数据根目录（%APPDATA%\CML），保证存在，且已尝试从旧 CMCL 目录迁移。
    public static string DataDir => EnsureMigrated();

    // 日志目录（%APPDATA%\CML\logs）。
    public static string LogsDir => Path.Combine(DataDir, "logs");

    // 临时目录（%TEMP%\CML），供安装器与整合包解压使用。
    public static string TempDir => Path.Combine(Path.GetTempPath(), "CML");

    private static string EnsureMigrated(){
        if(_initialized) return _dir;
        lock(InitLock){
            if(_initialized) return _dir;
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(appData, "CML");
            try{
                var old = Path.Combine(appData, "CMCL");
                if(!Directory.Exists(dir) && Directory.Exists(old))
                    Directory.Move(old, dir); // 被占用（游戏运行/日志打开）时跳过，下次启动再迁
            }
            catch
            {
                // 迁移失败不阻塞启动
            }
            Directory.CreateDirectory(dir);
            _dir = dir;
            _initialized = true;
            return dir;
        }
    }
}
