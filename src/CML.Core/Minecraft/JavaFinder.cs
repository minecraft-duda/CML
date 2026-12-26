using System.Diagnostics;
using System.IO;

namespace CML.Core.Minecraft;

// 一个已安装的 Java 运行时。
public sealed record JavaInfo(string Path, int Major){
    public override string ToString() => $"Java {Major}（{Path}）";
}

// 搜索本机已安装的 Java。
public static class JavaFinder{
    private static List<JavaInfo>? _cache;

    public static void InvalidateCache() => _cache = null;

    // 扫描常见安装位置，返回所有 Java。
    public static List<JavaInfo> FindAll(){
        if(_cache != null) return _cache;
        var result = new List<JavaInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string exePath){
            try{
                if(!File.Exists(exePath)) return;
                var full = Path.GetFullPath(exePath);
                if(!seen.Add(full)) return;
                var major = DetectMajor(full);
                if(major > 0) result.Add(new JavaInfo(full, major));
            }
            catch { /* ignore */ }
        }

        var programDirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        var subDirs = new[]
        {
            "Java", "Eclipse Adoptium", "Microsoft", "Zulu", "Amazon Corretto",
            "BellSoft", "AdoptOpenJDK", "Temurin", "Semeru", "Liberica",
        };
        foreach(var root in programDirs)
        foreach(var sub in subDirs){
            var dir = Path.Combine(root, sub);
            if(!Directory.Exists(dir)) continue;
            foreach(var jvm in Directory.EnumerateDirectories(dir))
                AddCandidate(Path.Combine(jvm, "bin", "java.exe"));
        }

        // 用户目录（如 CML 自动下载的运行时）
        var gameRuntime = Path.Combine(AppConfig.Current.GameDir, "runtime");
        if(Directory.Exists(gameRuntime))
            foreach(var jvm in Directory.EnumerateDirectories(gameRuntime, "*", SearchOption.AllDirectories))
                AddCandidate(Path.Combine(jvm, "bin", "java.exe"));

        // JAVA_HOME / PATH
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if(javaHome is not null) AddCandidate(Path.Combine(javaHome, "bin", "java.exe"));
        AddCandidate("java"); // PATH 中的 java（ DetectMajor 对相对路径会启动进程）

        _cache = result.OrderByDescending(j => j.Major).ToList();
        return _cache;
    }

    // 找满足最低大版本的 Java（取满足条件的最高版本）。
    public static JavaInfo? FindBest(int minMajor = 8){
        var configJava = AppConfig.Current.JavaPath;
        if(!string.IsNullOrWhiteSpace(configJava) && File.Exists(configJava)){
            var major = DetectMajor(configJava);
            if(major >= minMajor)
                return new JavaInfo(configJava, major);
        }
        return FindAll().Where(j => j.Major >= minMajor).MaxBy(j => j.Major);
    }

    // 通过 release 文件或 java -version 输出判断大版本。
    public static int DetectMajor(string javaExe){
        try{
            // 相对路径（PATH 中的 java）
            var exePath = Path.GetFullPath(javaExe);
            var release = Path.Combine(Path.GetDirectoryName(exePath)!, "release");
            if(File.Exists(release)){
                foreach(var line in File.ReadLines(release)){
                    if(!line.StartsWith("JAVA_VERSION=")) continue;
                    var ver = line.Split('=')[1].Trim('"');
                    return ParseMajor(ver);
                }
            }
            // 回退：java -version
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "-version",
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if(p is null) return 0;
            var output = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            var match = System.Text.RegularExpressions.Regex.Match(output, @"version ""(\d+)(?:\.(\d+))?[\._]");
            if(!match.Success) return 0;
            var a = int.Parse(match.Groups[1].Value);
            var b = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
            return a == 1 ? b : a;
        }
        catch
        {
            return 0;
        }
    }

    public static int ParseMajor(string version){
        // "1.8.0_402" → 8；"17.0.10" → 17；"21" → 21
        var m = System.Text.RegularExpressions.Regex.Match(version, @"^(\d+)(?:\.(\d+))?");
        if(!m.Success) return 0;
        var a = int.Parse(m.Groups[1].Value);
        var b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        return a == 1 ? b : a;
    }
}
