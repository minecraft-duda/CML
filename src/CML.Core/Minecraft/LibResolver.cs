using System.IO;
using System.Text.Json.Nodes;

namespace CML.Core.Minecraft;

// 一个支持库条目（jar 或 natives）。
public sealed class LibEntry{
    public required string MavenName { get; init; }
    public required string LocalPath { get; init; }
    public required IEnumerable<string> Urls { get; init; }
    public string? Sha1 { get; init; }
    public long Size { get; init; }
    public bool IsNatives { get; init; }

    public override string ToString() => MavenName;
}

// 从 maven 坐标与 version json 解析库列表。
public static class LibResolver{
    // maven 坐标 → 相对路径。例：org.lwjgl:lwjgl:3.2.2 → org/lwjgl/lwjgl/3.2.2/lwjgl-3.2.2.jar
    public static string MavenPath(string maven, string? classifier = null){
        var parts = maven.Split(':');
        if(parts.Length < 3) throw new FormatException($"非法 maven 坐标：{maven}");
        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier2 = parts.Length >= 4 && parts[3].Length > 0 ? parts[3] : classifier;
        var file = artifact + "-" + version + (classifier2 is { Length: > 0 } c ? "-" + c : "") + ".jar";
        return $"{group}/{artifact}/{version}/{file}";
    }

    // 展开某个版本（含继承）的完整库列表；IncludeMainJar 为 true 时附带客户端 jar。
    public static List<LibEntry> Resolve(string gameDir, JsonNode versionJson, bool includeMainJar){
        var versionsDir = Path.Combine(gameDir, "versions");
        var result = new List<LibEntry>();
        var json = versionJson;

        // 沿继承链收集（先父后子，子覆盖同名库）
        var chain = new List<JsonObject>();
        var guard = 0;
        while(json is JsonObject obj && guard++ < 20){
            chain.Insert(0, obj);
            var inherit = obj["inheritsFrom"]?.GetValue<string>();
            if(inherit is null) break;
            var parentPath = Path.Combine(versionsDir, inherit, inherit + ".json");
            if(!File.Exists(parentPath)) break; // 缺失前置时尽力而为
            json = JsonNode.Parse(File.ReadAllText(parentPath));
        }

        foreach(var obj in chain){
            if(obj["libraries"] is not JsonArray libs) continue;
            foreach(var lib in libs.OfType<JsonObject>()){
                if(!RuleCheck.Allow(lib["rules"])) continue;

                var name = lib["name"]?.GetValue<string>();
                if(string.IsNullOrEmpty(name)) continue;

                // natives-windows 分类器
                var nativeClassifier = lib["natives"] is JsonObject natives
                    ? natives["windows"]?.GetValue<string>()
                    : null;
                if(nativeClassifier != null)
                    nativeClassifier = nativeClassifier
                        .Replace("${arch}", Environment.Is64BitOperatingSystem ? "64" : "32");

                if(nativeClassifier is null){
                    // 普通 jar
                    var (url, path, sha1, size) = FromDownloads(lib, "artifact", gameDir);
                    var localPath = path ?? Path.Combine(gameDir, "libraries", MavenPath(name).Replace('/', '\\'));
                    // OptiFine jar 由 OptiFineInstaller 从官方落盘（无任何镜像提供下载），仅依赖本地文件
                    var urls = name.StartsWith("optifine:")
                        ? []
                        : url is null ? OldStyleUrls(lib, name) : Mirrors.LibraryUrls(url);
                    result.Add(new LibEntry
                    {
                        MavenName = name,
                        LocalPath = localPath,
                        Urls = urls,
                        Sha1 = sha1,
                        Size = size,
                    });
                }
                else{
                    // 本地库
                    var (url, path, sha1, size) = FromDownloads(lib, "classifiers", gameDir, nativeClassifier);
                    var fallback = Path.Combine(gameDir, "libraries",
                        MavenPath(name, nativeClassifier).Replace('/', '\\'));
                    result.Add(new LibEntry
                    {
                        MavenName = name + ":" + nativeClassifier,
                        LocalPath = path ?? fallback,
                        Urls = url is null ? OldStyleUrls(lib, name, nativeClassifier) : Mirrors.LibraryUrls(url),
                        Sha1 = sha1,
                        Size = size,
                        IsNatives = true,
                    });
                }
            }
        }

        // 同名去重：后出现的（子版本）优先
        var dedup = new Dictionary<string, LibEntry>();
        foreach(var e in result) dedup[e.MavenName] = e;

        if(includeMainJar){
            // 客户端 jar：优先 json "jar" 字段指向的版本，否则自身
            var jarId = json?["jar"]?.GetValue<string>();
            var selfId = json?["id"]?.GetValue<string>();
            var targetId = jarId ?? selfId;
            if(targetId != null){
                string? url = null, sha1 = null; long size = 0;
                var childHasClient = false;
                if(jarId is null){
                    // 子 json 无 downloads.client 时沿继承链向上找（Fabric/Forge 等继承式 json：真身在原版 json）
                    for(var i = chain.Count - 1; i >= 0 && url is null; i--){
                        var dl = chain[i]["downloads"]?["client"];
                        url = dl?["url"]?.GetValue<string>();
                        sha1 = dl?["sha1"]?.GetValue<string>();
                        size = dl?["size"]?.GetValue<long>() ?? 0;
                    }
                    childHasClient = chain[^1]["downloads"]?["client"] is not null;
                }

                // Forge/NeoForge 安装器产出的自包含版本（mainClass 为 *Bootstrap*）：
                // 补丁版客户端 jar 已作为 :client 库条目落在 libraries，没有也不需要 versions/<id>.jar。
                // 注意老式原版 json（≤1.6）同样没有 downloads.client，但需要主 jar，不能误伤。
                var mainClass = json?["mainClass"]?.GetValue<string>() ?? "";
                if(url is null && json?["inheritsFrom"] is null
                    && mainClass.Contains("bootstrap", StringComparison.OrdinalIgnoreCase)){
                    return dedup.Values.ToList();
                }

                // jar 落放目录：json["jar"] 指定 → 该版本目录；自身带 downloads.client → 自身目录；
                // 否则（Fabric/NeoForge 等继承式 json 不自带 jar）→ 继承父级的版本目录
                var jarDir = jarId
                    ?? (childHasClient ? selfId : json?["inheritsFrom"]?.GetValue<string>() ?? selfId)
                    ?? targetId;
                var jarPath = Path.Combine(versionsDir, jarDir, jarDir + ".jar");
                dedup["__clientjar__"] = new LibEntry
                {
                    MavenName = "__clientjar__",
                    LocalPath = jarPath,
                    Urls = url is null ? [] : Mirrors.MetaUrls(url),
                    Sha1 = sha1,
                    Size = size,
                };
            }
        }

        return dedup.Values.ToList();
    }

    // 老式 json 的库没有 downloads 对象，只有 url 基地址（缺省 Mojang 库源），按 maven 坐标拼接。
    private static IEnumerable<string> OldStyleUrls(JsonObject lib, string mavenName, string? classifier = null){
        var baseUrl = lib["url"]?.GetValue<string>();
        if(string.IsNullOrWhiteSpace(baseUrl)) baseUrl = "https://libraries.minecraft.net/";
        if(!baseUrl.EndsWith('/')) baseUrl += "/";
        return Mirrors.LibraryUrls(baseUrl + MavenPath(mavenName, classifier));
    }

    private static (string? url, string? path, string? sha1, long size) FromDownloads(
        JsonObject lib, string kind, string gameDir, string? classifier = null){
        var dl = lib["downloads"];
        if(dl is null) return (null, null, null, 0);

        JsonNode? node = kind switch
        {
            "artifact" => dl["artifact"],
            "classifiers" => dl["classifiers"]?[classifier!],
            _ => null,
        };
        if(node is null) return (null, null, null, 0);

        var url = node["url"]?.GetValue<string>();
        if(url is { Length: 0 }) url = null;
        var relPath = node["path"]?.GetValue<string>();
        var localPath = relPath is null ? null : Path.Combine(gameDir, "libraries", relPath.Replace('/', '\\'));
        return (url, localPath, node["sha1"]?.GetValue<string>(), node["size"]?.GetValue<long>() ?? 0);
    }
}
