using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using CML.Core.Auth;
using CML.Core.Common;

namespace CML.Core.Minecraft;

// 启动选项。
public sealed class LaunchOptions{
    public required Account Account { get; init; }
    public string? ServerIp { get; init; }          // --server --port
    public (int W, int H)? WindowSize { get; init; }
    public string? ExtraJvmArgs { get; init; }
    public string? ExtraGameArgs { get; init; }
}

// 游戏进程事件。
public sealed record GameProcess(McVersion Version, Process Process, Action<string> LogOutput);

// 游戏启动器：解析 java、补全文件、解压 natives、构建参数、启动进程并转发日志。
public static class GameLauncher{
    // 游戏退出事件：参数 (版本名, 退出码)。
    public static event Action<string, int>? OnGameExited;

    private static readonly List<GameProcess> Running = [];
    private static readonly object RunningLock = new();

    public static IReadOnlyList<GameProcess> RunningGames => Running.AsReadOnly();

    public static async Task<GameProcess> LaunchAsync(McVersion version,
        IProgress<(int, int, string, long, long)>? progress,
        Action<string> logOutput,
        LaunchOptions? options = null,
        CancellationToken ct = default){
        var config = AppConfig.Current;
        options ??= new LaunchOptions { Account = AccountManager.LoadLastOrDefault() };

        // 1. Java
        logOutput("正在检查 Java 环境…");
        var java = await JavaRuntimeInstaller.EnsureJavaAsync(version.JavaMajor, null, ct);

        // 2. 文件完整性
        logOutput("正在检查游戏文件完整性…");
        await VanillaInstaller.EnsureVersionFilesAsync(version, progress, ct);

        // 3. Natives 解压
        logOutput("正在解压 natives…");
        var nativesDir = Path.Combine(version.VersionDir, "natives");
        VanillaInstaller.ExtractNatives(version, nativesDir);

        // 4. 构建参数
        logOutput("正在构建启动参数…");
        var args = BuildArguments(version, java.Path, nativesDir, options);

        // 5. 启动进程（版本隔离：工作目录为实例目录，mods/saves/config 与实例绑定，与资源下载页一致）
        var psi = new ProcessStartInfo
        {
            FileName = java.Path,
            WorkingDirectory = version.VersionDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach(var a in args) psi.ArgumentList.Add(a);

        logOutput($"启动命令：{java.Path} {string.Join(' ', args.Take(6))} …");
        var process = Process.Start(psi) ?? throw new IOException("游戏进程启动失败");

        var game = new GameProcess(version, process, logOutput);
        process.OutputDataReceived += (_, e) => { if (e.Data != null) { logOutput(e.Data); CMLLog.Info("[game] " + e.Data); } };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) { logOutput("[stderr] " + e.Data); CMLLog.Warn("[game-stderr] " + e.Data); } };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.Exited += (_, _) =>{
            lock(RunningLock) Running.Remove(game);
            OnGameExited?.Invoke(version.Name, process.ExitCode);
            logOutput($"游戏已退出（退出码 {process.ExitCode}）");
        };
        process.EnableRaisingEvents = true;

        lock(RunningLock) Running.Add(game);
        CMLLog.Info($"游戏 {version.Name} 已启动（PID {process.Id}）");
        logOutput($"游戏已启动（PID {process.Id}），日志窗口将实时显示游戏输出。");
        return game;
    }

    // ---------------- 参数构建 ----------------

    private static List<string> BuildArguments(McVersion version, string javaPath, string nativesDir, LaunchOptions options){
        var config = AppConfig.Current;
        var gameDir = config.GameDir;
        var assetsDir = Path.Combine(gameDir, "assets");
        var libs = LibResolver.Resolve(gameDir, version.Json, includeMainJar: true);
        var classpath = string.Join(';', libs.Where(l => File.Exists(l.LocalPath)).Select(l => l.LocalPath));

        var result = new List<string>();

        // JVM 基础参数
        result.Add($"-Xms{Math.Min(config.MemoryMinMb, config.MemoryMaxMb)}M");
        result.Add($"-Xmx{config.MemoryMaxMb}M");
        result.Add("-Djava.library.path=" + nativesDir);
        result.Add("-Dorg.lwjgl.opengl.Display.allowSoftwareOpenGL=false"); // 保持与主流一致；无副作用
        result.Add("-Dminecraft.launcher.brand=CML");
        result.Add("-Dminecraft.launcher.version=1.0.0");

        // 新版本 arguments.jvm（1.13+ 结构其实 1.7 起就存在）
        var hasClasspathArg = false;
        if(version.Arguments?["jvm"] is JsonArray jvmArgs){
            foreach(var node in jvmArgs){
                if(node is JsonValue value && value.TryGetValue(out string? s)){
                    result.Add(s);
                }
                else if (node is JsonObject obj && RuleCheck.Allow(obj["rules"])){
                    if(obj["value"] is JsonValue v1 && v1.TryGetValue(out string? sv))
                        result.Add(sv);
                    else if (obj["value"] is JsonArray arr)
                        result.AddRange(arr.OfType<JsonValue>().Select(v => v.GetValue<string>()));
                }
            }
            hasClasspathArg = result.Contains("${classpath}");
        }

        if(options.ExtraJvmArgs is { Length: > 0 })
            result.AddRange(options.ExtraJvmArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        // 老格式 json（无 arguments.jvm，如 1.1 及更早）不带 -cp ${classpath}，
        // 必须主动补上 classpath，否则 JVM 连 mainClass（launchwrapper）都找不到
        if(!hasClasspathArg){
            result.Add("-cp");
            result.Add(classpath);
        }

        // mainClass：新式 Forge installer（1.13-1.16）的 mainClass 是 maven 坐标（如 net.minecraftforge:forge），
        // 真实主类在该库 jar 的 MANIFEST 里
        var mainClass = version.MainClass;
        if(mainClass.Contains(':')) mainClass = ResolveMavenMainClass(gameDir, mainClass);
        result.Add(mainClass);

        // 游戏参数
        var vars = BuildVariables(version, options);
        var gameArgs = new List<string>();
        if(version.Arguments?["game"] is JsonArray gameArr){
            foreach(var node in gameArr){
                if(node is JsonValue v && v.TryGetValue(out string? s)){
                    gameArgs.Add(s);
                }
                else if (node is JsonObject obj && RuleCheck.Allow(obj["rules"])){
                    if(obj["value"] is JsonValue v1 && v1.TryGetValue(out string? sv))
                        gameArgs.Add(sv);
                    else if (obj["value"] is JsonArray arr)
                        gameArgs.AddRange(arr.OfType<JsonValue>().Select(v => v.GetValue<string>()));
                }
            }
        }
        else if (version.LegacyArguments is { } legacy){
            gameArgs.AddRange(legacy.Split(' ').Select(a => a.Trim()));
        }
        else{
            // 极老的版本兜底
            gameArgs.AddRange(["--username", "${auth_player_name}", "--version", "${version_name}",
                "--gameDir", "${game_directory}", "--assetsDir", "${assets_root}",
                "--uuid", "${auth_uuid}", "--accessToken", "${auth_access_token}"]);
        }

        foreach(var arg in gameArgs)
            result.Add(ReplaceVariables(arg, vars));

        if(options.WindowSize is { } size){
            result.Add("--width");
            result.Add(size.W.ToString());
            result.Add("--height");
            result.Add(size.H.ToString());
        }
        if(options.ServerIp is { Length: > 0 } ip){
            var (host, port) = ParseServer(ip);
            result.Add("--server");
            result.Add(host);
            result.Add("--port");
            result.Add(port);
        }
        if(options.ExtraGameArgs is { Length: > 0 })
            result.AddRange(options.ExtraGameArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        // classpath 变量替换（新版 json 中 -cp ${classpath}）
        for(var i = 0; i < result.Count; i++)
            result[i] = result[i]
                .Replace("${classpath}", classpath)
                .Replace("${classpath_separator}", ";")
                .Replace("${library_directory}", Path.Combine(gameDir, "libraries"))
                .Replace("${natives_directory}", nativesDir)
                .Replace("${launcher_name}", "CML")
                .Replace("${launcher_version}", "1.0.0")
                .Replace("${version_name}", version.Name);

        return result;
    }

    private static Dictionary<string, string> BuildVariables(McVersion version, LaunchOptions options){
        var config = AppConfig.Current;
        var gameDir = config.GameDir;
        var account = options.Account;
        var isMs = account.Type == AccountType.Microsoft;
        return new Dictionary<string, string>
        {
            ["auth_player_name"] = account.Name,
            ["auth_uuid"] = account.Uuid,
            ["auth_access_token"] = account.AccessToken,
            ["auth_session"] = $"token:{account.AccessToken}:{account.Uuid}",
            ["auth_xuid"] = account.Xuid ?? "0",
            ["clientid"] = account.ClientId ?? "CML",
            ["user_type"] = isMs ? "msa" : "legacy",
            ["user_properties"] = "{}",
            ["version_name"] = version.Name,
            ["version_type"] = version.VersionType,
            // 版本隔离：游戏数据目录 = 实例目录（mods/saves/config 在 versions/<实例>/ 下）
            ["game_directory"] = version.VersionDir,
            // 资源文件仍全局共享根目录 assets
            ["assets_root"] = Path.Combine(gameDir, "assets"),
            ["game_assets"] = Path.Combine(gameDir, "assets", "virtual", version.AssetIndexId),
            ["assets_index_name"] = version.AssetIndexId,
            ["launcher_name"] = "CML",
            ["launcher_version"] = "1.0.0",
            ["resolution_width"] = "854",
            ["resolution_height"] = "480",
        };
    }

    private static string ReplaceVariables(string arg, Dictionary<string, string> vars) =>
        vars.Aggregate(arg, (cur, kv) => cur.Replace("${" + kv.Key + "}", kv.Value));

    // 解析 maven 坐标形式的 mainClass（Forge 1.13-1.16）：读库 jar MANIFEST 里的 Main-Class。
    private static string ResolveMavenMainClass(string gameDir, string maven){
        var jarPath = Path.Combine(gameDir, "libraries", LibResolver.MavenPath(maven).Replace('/', '\\'));
        if(!File.Exists(jarPath))
            throw new IOException($"Forge 主类库不存在：{jarPath}");
        using var zip = ZipFile.OpenRead(jarPath);
        var entry = zip.GetEntry("META-INF/MANIFEST.MF")
            ?? throw new IOException($"库 jar 缺少 MANIFEST：{Path.GetFileName(jarPath)}");
        using var reader = new StreamReader(entry.Open());
        // MANIFEST 每行最长 72 字节，续行以空格开头，先合并再找 Main-Class
        var text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n ", "");
        foreach(var line in text.Split('\n')){
            if(line.StartsWith("Main-Class:", StringComparison.OrdinalIgnoreCase))
                return line["Main-Class:".Length..].Trim();
        }
        throw new IOException($"MANIFEST 中未找到 Main-Class：{Path.GetFileName(jarPath)}");
    }

    private static (string Host, string Port) ParseServer(string ip){
        var idx = ip.LastIndexOf(':');
        return idx > 0 ? (ip[..idx], ip[(idx + 1)..]) : (ip, "25565");
    }
}
