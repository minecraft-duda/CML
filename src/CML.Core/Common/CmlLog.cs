using System.IO;
using System.Text;

namespace CML.Core.Common;

// 简易日志：输出到调试台 + 文件（%APPDATA%\CML\logs），并提供事件供 UI 订阅。
public static class CMLLog{
    private static readonly object FileLock = new();

    public static event Action<string>? OnLog;

    private static string LogDir => CmlPaths.LogsDir;

    public static void Info(string msg) => Write("INFO", msg);

    public static void Warn(string msg) => Write("WARN", msg);

    public static void Error(string msg, Exception? ex = null) =>
        Write("ERROR", ex == null ? msg : $"{msg}\n{ex}");

    private static void Write(string level, string msg){
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {msg}";
        OnLog?.Invoke(line);
#if DEBUG
        System.Diagnostics.Debug.WriteLine(line);
#endif
        try{
            lock(FileLock){
                Directory.CreateDirectory(LogDir);
                var file = Path.Combine(LogDir, $"{DateTime.Now:yyyy-MM-dd}.log");
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志写入失败不影响主流程
        }
    }
}
