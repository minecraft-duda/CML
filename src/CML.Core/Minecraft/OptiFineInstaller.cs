using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// OptiFine 安装：版本列表取 BMCLAPI，jar 从 optifine.net 官方下载，合并为自包含版本（launchwrapper + OptiFineTweaker）。
public static class OptiFineInstaller{
    private const string ListUrl = "https://bmclapi2.bangbang93.com/optifine/versionList";
    private static readonly HttpClient Web = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestHeaders = { { "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36" } },
    };

    // 获取某 MC 版本可用的 OptiFine 版本号（如 HD_U_I7），按发布时间倒序。
    public static async Task<List<string>> GetVersionsAsync(string mcVersion, CancellationToken ct = default){
        var text = await HttpUtil.GetStringAsync(ListUrl, ct);
        var arr = JsonNode.Parse(text) as JsonArray ?? throw new IOException("OptiFine 版本列表解析失败");
        return arr.OfType<JsonObject>()
            .Where(o => o["mcversion"]?.GetValue<string>() == mcVersion && o["patch"] is not null)
            .Select(o => (
                Type: (o["type"]?.GetValue<string>() ?? "").Replace(" ", "_"),
                Patch: o["patch"]!.GetValue<string>(),
                Date: DateTime.TryParse(o["date"]?.GetValue<string>(), out var d) ? d : DateTime.MinValue))
            .OrderByDescending(x => x.Date)
            .Select(x => (x.Type.Length > 0 ? x.Type + "_" : "") + x.Patch)
            .Distinct()
            .ToList();
    }

    // 安装：下载 OptiFine jar → 与原版 json 合并为自包含实例 → 下载客户端 jar → 补全库与资源。
    public static async Task<McVersion> InstallAsync(string mcVersion, string optifineVersion,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        var gameDir = AppConfig.Current.GameDir;

        // 1. optifine.net 的广告页里解析出真实下载链接（downloadx?...&x=...）
        var fileName = $"OptiFine_{mcVersion}_{optifineVersion}.jar";
        progress?.Report((1, 3, "获取 OptiFine 下载链接", 0, 1));
        var html = await Web.GetStringAsync($"https://optifine.net/adloadx?f={fileName}", ct);
        var match = Regex.Match(html, @"downloadx\?f=OptiFine[^""'&<>]*&x=[^""'\s<>]+");
        if(!match.Success) throw new IOException("无法解析 OptiFine 下载链接（官方页面结构变化或版本已下架）");
        var jarUrl = "https://optifine.net/" + match.Value.Replace("&amp;", "&");

        // 2. jar 作为 optifine:OptiFine 库落盘
        var libPath = Path.Combine(gameDir, "libraries",
            $"optifine/OptiFine/{mcVersion}_{optifineVersion}/OptiFine-{mcVersion}_{optifineVersion}.jar".Replace('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(libPath)!);
        if(File.Exists(libPath)){
            CMLLog.Info($"OptiFine jar 已存在，跳过下载：{libPath}");
        }
        else{
            progress?.Report((2, 3, $"下载 {fileName}", 0, 1));
            using var resp = await Web.GetAsync(jarUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(libPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await src.CopyToAsync(dst, ct);
        }

        // 3. 取原版 json 做合并基底（本地已有就用本地的，没有就从清单下载）
        var vanillaJsonPath = Path.Combine(gameDir, "versions", mcVersion, mcVersion + ".json");
        string vanillaJson;
        if(File.Exists(vanillaJsonPath)){
            vanillaJson = await File.ReadAllTextAsync(vanillaJsonPath, ct);
        }
        else{
            var entry = await VersionManifest.FindAsync(mcVersion, ct)
                ?? throw new IOException($"版本清单中找不到原版 {mcVersion}，无法安装 OptiFine");
            progress?.Report((2, 3, $"下载原版 {mcVersion} 版本 json", 0, 1));
            vanillaJson = await HttpUtil.GetStringAsync(entry.Url, ct);
        }

        // 4. 合并为自包含版本
        var id = $"{mcVersion}-OptiFine_{optifineVersion}";
        var merged = MergeVersionJson(vanillaJson, id, mcVersion, optifineVersion);
        var versionDir = Path.Combine(gameDir, "versions", id);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllTextAsync(Path.Combine(versionDir, id + ".json"),
            merged.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), ct);
        CMLLog.Info($"OptiFine {optifineVersion} for {mcVersion} 已合并为自包含版本（{id}）");

        // 5. 客户端 jar 下载到本实例目录，再补全库与资源
        var client = merged["downloads"]?["client"];
        if(client?["url"]?.GetValue<string>() is { } clientUrl){
            progress?.Report((3, 3, "下载客户端 jar", 0, 1));
            await Downloader.DownloadFileAsync(new DownloadTask
            {
                DestPath = Path.Combine(versionDir, id + ".jar"),
                Urls = Mirrors.MetaUrls(clientUrl),
                Sha1 = client["sha1"]?.GetValue<string>(),
                Size = client["size"]?.GetValue<long>() ?? 0,
                DisplayName = $"{id} 客户端 jar",
            }, ct);
        }
        var version = McVersion.FromDir(versionDir);
        await VanillaInstaller.EnsureVersionFilesAsync(version, progress, ct);
        return version;
    }

    // 以原版 json 为基底：mainClass 换 launchwrapper、追加 OptiFineTweaker、补 launchwrapper 与 OptiFine 库。
    private static JsonObject MergeVersionJson(string vanillaJson, string id, string mcVersion, string optifineVersion){
        var json = JsonNode.Parse(vanillaJson) as JsonObject ?? throw new IOException("原版版本 json 解析失败");
        json["id"] = id;
        json.Remove("inheritsFrom");
        json.Remove("jar");
        json["mainClass"] = "net.minecraft.launchwrapper.Launch";

        if(json["arguments"] is JsonObject args){
            var game = args["game"] as JsonArray ?? new JsonArray();
            game.Add("--tweakClass");
            game.Add("optifine.OptiFineTweaker");
            args["game"] = game;
        }
        if(json["minecraftArguments"] is JsonNode mcArgs){
            json["minecraftArguments"] = mcArgs.GetValue<string>() + " --tweakClass optifine.OptiFineTweaker";
        }
        else if(json["arguments"] is null){
            json["minecraftArguments"] = "--tweakClass optifine.OptiFineTweaker";
        }

        var libs = json["libraries"] as JsonArray ?? new JsonArray();
        if(!libs.OfType<JsonObject>().Any(l => (l["name"]?.GetValue<string>() ?? "").StartsWith("com.mojang:launchwrapper")))
            libs.Add(new JsonObject { ["name"] = "com.mojang:launchwrapper:1.12" });
        libs.Add(new JsonObject { ["name"] = $"optifine:OptiFine:{mcVersion}_{optifineVersion}" });
        json["libraries"] = libs;
        return json;
    }
}
