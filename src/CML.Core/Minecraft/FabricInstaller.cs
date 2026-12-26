using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// Fabric 加载器安装（直接下载官方 profile json 作为版本）。
public static class FabricInstaller{
    // 获取某 MC 版本可用的 loader 版本号列表。
    public static async Task<List<string>> GetLoaderVersionsAsync(string mcVersion, CancellationToken ct = default){
        var url = $"https://meta.fabricmc.net/v2/versions/loader/{mcVersion}";
        foreach(var candidate in Mirrors.MetaUrls(url)){
            try{
                var text = await HttpUtil.GetStringAsync(candidate, ct);
                var arr = JsonNode.Parse(text) as JsonArray;
                var list = arr?.OfType<JsonObject>()
                    .Select(o => o["loader"]?["version"]?.GetValue<string>())
                    .OfType<string>()
                    .Distinct()
                    .ToList();
                if(list is { Count: > 0 }) return list;
            }
            catch(Exception ex){
                CMLLog.Warn($"Fabric loader 列表源失败：{candidate}，{ex.Message}");
            }
        }
        throw new IOException("无法获取 Fabric 加载器版本列表");
    }

    // 安装：原版 json 与 Fabric profile json 合并为自包含版本（不继承原版实例，互不影响）。
    public static async Task<McVersion> InstallAsync(string mcVersion, string loaderVersion,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        var gameDir = AppConfig.Current.GameDir;

        // 1. 取原版 json 做合并基底（本地已有就用本地的，没有就从清单下载）
        var vanillaJsonPath = Path.Combine(gameDir, "versions", mcVersion, mcVersion + ".json");
        string vanillaJson;
        if(File.Exists(vanillaJsonPath)){
            vanillaJson = await File.ReadAllTextAsync(vanillaJsonPath, ct);
        }
        else{
            var entry = await VersionManifest.FindAsync(mcVersion, ct)
                ?? throw new IOException($"版本清单中找不到原版 {mcVersion}，无法安装 Fabric");
            progress?.Report((1, 3, $"下载原版 {mcVersion} 版本 json", 0, 1));
            vanillaJson = await HttpUtil.GetStringAsync(entry.Url, ct);
        }

        // 2. 下载 Fabric profile json
        var profileUrl = $"https://meta.fabricmc.net/v2/versions/loader/{mcVersion}/{loaderVersion}/profile/json";
        string? fabricJson = null;
        foreach(var candidate in Mirrors.MetaUrls(profileUrl)){
            try { fabricJson = await HttpUtil.GetStringAsync(candidate, ct); break; }
            catch(Exception ex) { CMLLog.Warn($"Fabric profile 获取失败：{candidate}，{ex.Message}"); }
        }
        if(fabricJson is null)
            throw new IOException($"无法下载 Fabric 版本 json（{mcVersion} / {loaderVersion}）");

        // 3. 合并为自包含版本：不写 inheritsFrom，客户端 jar 落在本实例目录，
        //    之后删除原版实例也不影响本实例
        var merged = MergeVersionJson(vanillaJson, fabricJson);
        var id = merged["id"]?.GetValue<string>() ?? throw new IOException("合并后的版本 json 缺少 id");
        var versionDir = Path.Combine(gameDir, "versions", id);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllTextAsync(Path.Combine(versionDir, id + ".json"),
            merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
        CMLLog.Info($"Fabric {loaderVersion} for {mcVersion} 已合并为自包含版本（{id}）");

        // 4. 客户端 jar：用原版的下载信息下载到本实例目录（已存在且校验通过则自动跳过）
        var client = merged["downloads"]?["client"];
        if(client?["url"]?.GetValue<string>() is { } jarUrl){
            progress?.Report((2, 3, "下载客户端 jar", 0, 1));
            await Downloader.DownloadFileAsync(new DownloadTask
            {
                DestPath = Path.Combine(versionDir, id + ".jar"),
                Urls = Mirrors.MetaUrls(jarUrl),
                Sha1 = client["sha1"]?.GetValue<string>(),
                Size = client["size"]?.GetValue<long>() ?? 0,
                DisplayName = $"{id} 客户端 jar",
            }, ct);
        }

        // 5. 补全合并后的库与资源
        var version = McVersion.FromDir(versionDir);
        await VanillaInstaller.EnsureVersionFilesAsync(version, progress, ct);
        return version;
    }

    // 以原版 json 为基底合并加载器 profile json：替换 mainClass、合并库与参数、去掉继承标记。 库顺序：原版在前、加载器在后 —— LibResolver 去重时后出现的优先，保证加载器覆盖原版同名库。
    internal static JsonObject MergeVersionJson(string vanillaJson, string loaderJson){
        var baseJson = JsonNode.Parse(vanillaJson) as JsonObject ?? throw new IOException("原版版本 json 解析失败");
        var loader = JsonNode.Parse(loaderJson) as JsonObject ?? throw new IOException("加载器版本 json 解析失败");

        baseJson["id"] = loader["id"]?.GetValue<string>() ?? baseJson["id"]?.GetValue<string>();
        baseJson.Remove("inheritsFrom");
        baseJson.Remove("jar");
        if(loader["mainClass"] is JsonNode mainClass) baseJson["mainClass"] = mainClass.DeepClone();

        // 库合并：原版在前、加载器在后（子覆盖同名）
        var libs = new JsonArray();
        foreach(var l in baseJson["libraries"] as JsonArray ?? [])
            if(l is not null) libs.Add(l.DeepClone());
        foreach(var l in loader["libraries"] as JsonArray ?? [])
            if(l is not null) libs.Add(l.DeepClone());
        baseJson["libraries"] = libs;

        // 新参数制：加载器的 game/jvm 参数追加到原版之后
        if(loader["arguments"] is JsonObject fa){
            var ba = baseJson["arguments"] as JsonObject ?? new JsonObject();
            foreach(var key in new[] { "game", "jvm" }){
                if(fa[key] is not JsonArray faArr) continue;
                var mergedArr = ba[key] as JsonArray ?? new JsonArray();
                foreach(var item in faArr)
                    if(item is not null) mergedArr.Add(item.DeepClone());
                ba[key] = mergedArr;
            }
            baseJson["arguments"] = ba;
        }
        // 老参数制（1.7 以前）：加载器若带则整体覆盖
        if(loader["minecraftArguments"] is JsonNode mcArgs)
            baseJson["minecraftArguments"] = mcArgs.DeepClone();

        return baseJson;
    }

    // 把 installer 生成的继承式版本（inheritsFrom）改造为自包含：合并原版 json、去掉继承与下载校验。 供 Forge/NeoForge 使用 —— 客户端 jar 是 installer 产出的补丁版（已在本实例目录），内容与原版 jar 不同， 因此必须移除 downloads.client，避免文件补全时用原版 jar 覆盖补丁版。
    internal static void MakeSelfContained(string gameDir, string versionId){
        var dir = Path.Combine(gameDir, "versions", versionId);
        var jsonPath = Path.Combine(dir, versionId + ".json");
        var json = JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject
            ?? throw new IOException($"版本 json 解析失败：{versionId}");
        var inherit = json["inheritsFrom"]?.GetValue<string>();
        if(inherit is null){
            CMLLog.Info($"版本 {versionId} 本就自包含，无需改造");
            return;
        }

        var vanillaPath = Path.Combine(gameDir, "versions", inherit, inherit + ".json");
        if(!File.Exists(vanillaPath))
            throw new IOException($"继承基础版本 {inherit} 不存在，无法把 {versionId} 改造为自包含");
        var merged = MergeVersionJson(File.ReadAllText(vanillaPath), json.ToJsonString());
        merged.Remove("downloads"); // 补丁版 jar ≠ 原版 jar，去掉下载校验信息
        merged.Remove("jar");
        File.WriteAllText(jsonPath, merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        CMLLog.Info($"版本 {versionId} 已改造为自包含（合并自 {inherit}），可独立存在");
    }
}
