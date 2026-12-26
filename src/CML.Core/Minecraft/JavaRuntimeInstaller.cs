using System.IO;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// 通过 Mojang java-runtime 元数据自动下载对应版本的 JRE。
public static class JavaRuntimeInstaller{
    // 确保拥有所需大版本的 Java；本机没有则从 Mojang 运行时源下载。
    public static async Task<JavaInfo> EnsureJavaAsync(int requiredMajor,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        // 1. 设置里手动指定的 Java 优先（大版本满足即可）
        var configJava = AppConfig.Current.JavaPath;
        if(!string.IsNullOrWhiteSpace(configJava) && File.Exists(configJava)){
            var major = JavaFinder.DetectMajor(configJava);
            if(major >= requiredMajor){
                CMLLog.Info($"使用设置指定的 Java：{configJava}");
                return new JavaInfo(configJava, major);
            }
            CMLLog.Warn($"设置指定的 Java 为 {major}，低于所需版本 {requiredMajor}，改为自动搜索/下载");
        }

        // 2. 本机精确匹配所需大版本优先（老版本在过新的 Java 上易崩）
        var exact = JavaFinder.FindAll().FirstOrDefault(j => j.Major == requiredMajor);
        if(exact is not null){
            CMLLog.Info($"使用 Java：{exact}");
            return exact;
        }

        // 3. 新版本（>8）用最接近的更高本机版本；老版本（<=8）走下载 jre-legacy
        //    （老版 LWJGL 2 / launchwrapper 类加载在过新的 Java 上无法运行）
        if(requiredMajor > 8){
            var closest = JavaFinder.FindAll().Where(j => j.Major > requiredMajor).MinBy(j => j.Major);
            if(closest is not null){
                CMLLog.Info($"使用 Java：{closest}（最接近所需版本 {requiredMajor}）");
                return closest;
            }
        }

        var component = ComponentForMajor(requiredMajor);
        CMLLog.Warn($"本机没有 Java {requiredMajor}，开始自动下载 Mojang 运行时（{component}）");
        await DownloadRuntimeAsync(component, progress, ct);

        JavaFinder.InvalidateCache();
        var after = JavaFinder.FindAll().FirstOrDefault(j => j.Major == requiredMajor)
            ?? throw new IOException($"Java {requiredMajor} 运行时下载后仍未找到，请手动在设置中指定 Java");
        CMLLog.Info($"使用 Java：{after}");
        return after;
    }

    // 下载指定组件（如 java-runtime-delta）到 游戏目录\runtime\。
    public static async Task DownloadRuntimeAsync(string component,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        // 1. all.json → windows-x64 → 对应组件条目
        string? allJson = null;
        Exception? last = null;
        foreach(var url in Mirrors.JavaRuntimeListUrls()){
            try { allJson = await HttpUtil.GetStringAsync(url, ct); break; }
            catch(Exception ex) { last = ex; CMLLog.Warn($"Java 运行时列表源失败：{url}，{ex.Message}"); }
        }
        if(allJson is null) throw new IOException("无法获取 Java 运行时列表", last);

        var root = JsonNode.Parse(allJson) as JsonObject ?? throw new IOException("Java 运行时列表解析失败");
        var platform = root["windows-x64"] as JsonObject ?? throw new IOException("运行时列表缺少 windows-x64");
        var entries = platform[component] as JsonArray
            ?? throw new IOException($"运行时列表中不存在组件 {component}");
        var entry = entries.OfType<JsonObject>().FirstOrDefault()
            ?? throw new IOException($"组件 {component} 无可用条目");
        var manifestUrl = entry["manifest"]?["url"]?.GetValue<string>()
            ?? throw new IOException("运行时条目缺少 manifest url");

        // 2. manifest → 文件清单
        var manifestText = await HttpUtil.GetStringAsync(Mirrors.MetaUrls(manifestUrl).First(), ct);
        var manifest = JsonNode.Parse(manifestText) as JsonObject ?? throw new IOException("运行时 manifest 解析失败");
        var files = manifest["files"] as JsonObject ?? throw new IOException("运行时 manifest 缺少 files");

        var gameDir = AppConfig.Current.GameDir;
        var runtimeDir = Path.Combine(gameDir, "runtime", component);
        var tasks = new List<DownloadTask>();
        foreach(var (rel, node) in files){
            if(node is not JsonObject f) continue;
            var type = f["type"]?.GetValue<string>();
            if(type == "directory"){
                Directory.CreateDirectory(Path.Combine(runtimeDir, rel.Replace('/', '\\')));
                continue;
            }
            if(type != "file") continue;
            var dl = f["downloads"]?["raw"];
            if(dl is null) continue;
            tasks.Add(new DownloadTask
            {
                DestPath = Path.Combine(runtimeDir, rel.Replace('/', '\\')),
                Urls = Mirrors.MetaUrls(dl["url"]?.GetValue<string>() ?? ""),
                Sha1 = dl["sha1"]?.GetValue<string>(),
                Size = dl["size"]?.GetValue<long>() ?? 0,
                DisplayName = $"runtime:{rel}",
            });
        }

        progress?.Report((0, tasks.Count, $"正在下载 Java 运行时（{component}）", 0, tasks.Sum(t => t.Size)));
        await Downloader.DownloadBatchAsync(tasks, progress, parallelism: 16, ct);
        CMLLog.Info($"Java 运行时 {component} 下载完成（{tasks.Count} 个文件）");
    }

    // 按所需大版本映射 Mojang 组件名。
    public static string ComponentForMajor(int major) => major switch
    {
        <= 8 => "jre-legacy",
        9 or 10 => "java-runtime-beta",
        11 or 12 or 13 or 14 or 15 => "java-runtime-beta",
        16 => "java-runtime-alpha",
        17 or 18 => "java-runtime-gamma",
        19 or 20 => "java-runtime-gamma",
        _ => "java-runtime-delta", // 21+
    };
}
