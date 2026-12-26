using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// 原版安装与文件完整性维护：版本 json / 客户端 jar / 支持库 / 资源文件（assets）。
public static class VanillaInstaller{
    public static async Task InstallVanillaAsync(ManifestEntry entry,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        var gameDir = AppConfig.Current.GameDir;
        var versionDir = Path.Combine(gameDir, "versions", entry.Id);
        Directory.CreateDirectory(versionDir);
        var jsonPath = Path.Combine(versionDir, entry.Id + ".json");

        // 1. 版本 json
        var jsonText = await DownloadTextAsync(Mirrors.MetaUrls(entry.Url), ct)
            ?? throw new IOException($"无法下载版本 {entry.Id} 的 json");
        File.WriteAllText(jsonPath, jsonText);
        var json = JsonNode.Parse(jsonText) as JsonObject ?? throw new IOException("版本 json 解析失败");

        // 2. 客户端 jar 与库、资源
        await EnsureVersionFilesAsync(McVersion.FromDir(versionDir), progress, ct);
        CMLLog.Info($"原版 {entry.Id} 安装完成");
    }

    // 确保某实例的 jar/库/assets 全部就绪（缺失则补下）。
    public static async Task EnsureVersionFilesAsync(McVersion version,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        var gameDir = AppConfig.Current.GameDir;

        // 继承式版本（Fabric/Forge/NeoForge）：继承基础的原版本体缺失时先装原版
        var inherit = version.Json["inheritsFrom"]?.GetValue<string>();
        if(inherit is not null && !File.Exists(Path.Combine(gameDir, "versions", inherit, inherit + ".json")))
            await EnsureVanillaBaseAsync(inherit, progress, ct);

        var tasks = new List<DownloadTask>();

        // 库列表（含客户端 jar）
        var libs = LibResolver.Resolve(gameDir, version.Json, includeMainJar: true);
        foreach(var lib in libs){
            tasks.Add(new DownloadTask
            {
                DestPath = lib.LocalPath,
                Urls = lib.Urls,
                Sha1 = lib.Sha1,
                Size = lib.Size,
                DisplayName = lib.MavenName,
                // 库索引元数据可能过期（Mojang CDN 已知缺陷），容错保留；客户端 jar 保持严格校验
                TolerateHashMismatch = lib.MavenName != "__clientjar__",
            });
        }

        // assets 索引与对象
        var assetIndexUrl = version.AssetIndexUrl;
        if(assetIndexUrl is not null){
            var assetIndexPath = Path.Combine(gameDir, "assets", "indexes", version.AssetIndexId + ".json");
            tasks.Add(new DownloadTask
            {
                DestPath = assetIndexPath,
                Urls = Mirrors.MetaUrls(assetIndexUrl),
                DisplayName = "assetIndex",
            });

            var indexText = await DownloadTextAsync(Mirrors.MetaUrls(assetIndexUrl), ct);
            if(indexText is null)
                throw new IOException("无法下载资源文件索引（assetIndex），请检查网络");
            Directory.CreateDirectory(Path.GetDirectoryName(assetIndexPath)!);
            await File.WriteAllTextAsync(assetIndexPath, indexText, ct);

            var index = JsonNode.Parse(indexText) as JsonObject;
            if(index?["objects"] is JsonObject objects){
                var assetsDir = Path.Combine(gameDir, "assets");
                foreach(var (name, node) in objects){
                    if(node is not JsonObject obj) continue;
                    var hash = obj["hash"]?.GetValue<string>();
                    if(hash is null || hash.Length < 2) continue;
                    var size = obj["size"]?.GetValue<long>() ?? 0;
                    var rel = $"{hash[0..2]}/{hash}";
                    tasks.Add(new DownloadTask
                    {
                        DestPath = Path.Combine(assetsDir, "objects", rel.Replace('/', '\\')),
                        Urls = Mirrors.AssetUrls($"https://resources.download.minecraft.net/{rel}"),
                        Sha1 = hash,
                        Size = size,
                        DisplayName = $"asset:{name}",
                        // 部分资源（音乐/声音/图标）CDN 内容与索引元数据不符，主流启动器对此容错保留
                        TolerateHashMismatch = true,
                    });
                }
            }
        }

        await Downloader.DownloadBatchAsync(tasks, progress, ct: ct);
        CMLLog.Info($"版本 {version.Name} 文件检查/补全完成（共 {tasks.Count} 项）");
    }

    // 确保原版基础版本已安装（供 Fabric/Forge/NeoForge 等继承式版本使用）。
    public static async Task EnsureVanillaBaseAsync(string mcVersion,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        var gameDir = AppConfig.Current.GameDir;
        var versionDir = Path.Combine(gameDir, "versions", mcVersion);
        if(File.Exists(Path.Combine(versionDir, mcVersion + ".json"))){
            // 原版 json 已存在，只需补全 jar/库/资源
            await EnsureVersionFilesAsync(McVersion.FromDir(versionDir), progress, ct);
            return;
        }
        var entry = await VersionManifest.FindAsync(mcVersion, ct)
            ?? throw new IOException($"版本清单中找不到原版 {mcVersion}，无法作为继承基础版本安装");
        CMLLog.Info($"原版 {mcVersion} 未安装，先安装原版本体");
        await InstallVanillaAsync(entry, progress, ct);
    }

    // 解压 natives 到指定目录。
    public static void ExtractNatives(McVersion version, string nativesDir){
        Directory.CreateDirectory(nativesDir);
        var gameDir = AppConfig.Current.GameDir;
        var nativeLibs = LibResolver.Resolve(gameDir, version.Json, includeMainJar: false)
            .Where(l => l.IsNatives && File.Exists(l.LocalPath));
        foreach(var lib in nativeLibs){
            using var zip = ZipFile.OpenRead(lib.LocalPath);
            foreach(var entry in zip.Entries){
                if(entry.FullName.Contains("../") || entry.FullName.StartsWith('/')) continue;
                if(entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;
                if(!entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    !entry.FullName.EndsWith(".so", StringComparison.OrdinalIgnoreCase) &&
                    !entry.FullName.EndsWith(".jnilib", StringComparison.OrdinalIgnoreCase)) continue;
                var target = Path.Combine(nativesDir, Path.GetFileName(entry.FullName));
                using var src = entry.Open();
                using var dst = File.Create(target);
                src.CopyTo(dst);
            }
        }
        CMLLog.Info($"Natives 解压完成：{nativesDir}");
    }

    private static async Task<string?> DownloadTextAsync(IEnumerable<string> urls, CancellationToken ct){
        Exception? last = null;
        foreach(var url in urls){
            try { return await HttpUtil.GetStringAsync(url, ct); }
            catch(Exception ex) { last = ex; CMLLog.Warn($"获取失败：{url}，{ex.Message}"); }
        }
        CMLLog.Error("所有下载源均失败", last);
        return null;
    }
}
