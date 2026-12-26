using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using CML.Core.Minecraft;
using CML.Core.Net;

namespace CML.Core.Mods;

// 整合包安装结果。
public sealed record ModpackInstallResult(string VersionName, string InstanceDir, string LoaderType, string LoaderVersion);

// 整合包安装：支持 Modrinth（.mrpack / modrinth.index.json）与 CurseForge（manifest.json）。 加载器安装与下载页共用同一套自包含逻辑（原版本体 + 加载器合并版本）， 随后把产物改造成整合包实例；mods/overrides 等文件全部进入实例目录（版本隔离）。
public static class ModpackInstaller{
    // 当前安装正在创建的实例目录，用于取消时清理半成品。
    private static string _pendingInstanceDir = "";

    public static async Task<ModpackInstallResult> InstallAsync(string mrpackPath,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        var gameDir = AppConfig.Current.GameDir;
        var extractDir = Path.Combine(CmlPaths.TempDir, "modpack-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(extractDir);
        _pendingInstanceDir = "";
        try{
            await using var fs = File.OpenRead(mrpackPath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            zip.ExtractToDirectory(extractDir, overwriteFiles: true);

            // 识别类型
            var modrinthIndex = Path.Combine(extractDir, "modrinth.index.json");
            var cfManifest = Path.Combine(extractDir, "manifest.json");
            var overridesDir = Directory.Exists(Path.Combine(extractDir, "overrides"))
                ? Path.Combine(extractDir, "overrides")
                : Directory.Exists(Path.Combine(extractDir, "override"))
                    ? Path.Combine(extractDir, "override")
                    : null;

            if(File.Exists(modrinthIndex))
                return await InstallModrinthAsync(modrinthIndex, overridesDir, gameDir, progress, ct);
            if(File.Exists(cfManifest))
                return await InstallCurseForgeAsync(cfManifest, overridesDir, gameDir, progress, ct);
            throw new IOException("无法识别整合包格式（缺少 modrinth.index.json 或 manifest.json）");
        }
        catch(OperationCanceledException){
            // 用户主动取消：删除半成品实例目录，不残留无效文件
            try{
                if(_pendingInstanceDir.Length > 0 && Directory.Exists(_pendingInstanceDir)){
                    Directory.Delete(_pendingInstanceDir, true);
                    CMLLog.Info($"整合包安装已取消，已删除未完成实例目录：{_pendingInstanceDir}");
                }
            }
            catch { /* 清理失败不掩盖取消 */ }
            throw;
        }
        finally
        {
            try { Directory.Delete(extractDir, true); } catch { /* ignore */ }
        }
    }

    // ---------------- Modrinth ----------------

    private static async Task<ModpackInstallResult> InstallModrinthAsync(string indexPath, string? overridesDir,
        string gameDir, IProgress<(int, int, string, long, long)>? progress, CancellationToken ct){
        var index = JsonNode.Parse(File.ReadAllText(indexPath)) as JsonObject
            ?? throw new IOException("modrinth.index.json 解析失败");
        var versionName = index["name"]?.GetValue<string>() ?? "Modrinth 整合包";
        var deps = index["dependencies"] as JsonObject ?? [];
        // Modrinth 标准把 MC 版本放在 dependencies.minecraft；兼容部分整合包写在顶层 gameVersion 的写法
        var gameVersion = index["gameVersion"]?.GetValue<string>()
            ?? deps["minecraft"]?.GetValue<string>() ?? "";
        var loaderType = deps.FirstOrDefault(d => d.Key is "fabric-loader" or "forge" or "neoforge" or "quilt-loader").Key ?? "";
        var loaderVersion = loaderType.Length > 0 ? deps[loaderType]?.GetValue<string>() ?? "" : "";

        if(string.IsNullOrWhiteSpace(gameVersion))
            throw new IOException("整合包索引缺少游戏版本（gameVersion），无法安装");

        var instanceName = MakeInstanceName(gameDir, versionName);
        var instanceDir = Path.Combine(gameDir, "versions", instanceName);
        Directory.CreateDirectory(instanceDir);
        _pendingInstanceDir = instanceDir;

        // 1. 加载器：与下载页同一套自包含安装逻辑（原版本体 + 加载器）
        var versionsRoot = Path.Combine(gameDir, "versions");
        HashSet<string> before = Directory.Exists(versionsRoot) ? [.. Directory.EnumerateDirectories(versionsRoot)] : [];
        var loaderVersionDir = await InstallLoaderAsync(loaderType, loaderVersion, gameVersion, gameDir, progress, ct);

        // 2. 以加载器版本为模板创建整合包实例（json 改 id、jar 复制为 <实例>.jar）
        CreateInstanceFromLoaderDir(loaderVersionDir, instanceDir, instanceName);

        // 3. 清理本次安装临时产生的加载器版本目录（避免多出一个多余实例）
        CleanupTempLoaderDir(loaderVersionDir, versionsRoot, gameVersion, before);

        // 4. 下载文件清单（全部进实例目录：mods/config 等）
        var files = index["files"] as JsonArray ?? [];
        var tasks = files.OfType<JsonObject>()
            .Where(f => f["path"] is not null && f["downloads"] is JsonArray dl && dl.Count > 0)
            .Select(f => new DownloadTask
            {
                DestPath = Path.Combine(instanceDir, f["path"]!.GetValue<string>().Replace('/', '\\')),
                Urls = Mirrors.ModUrls(f["downloads"]!.AsArray()[0]!.GetValue<string>())
                    .Concat(f["downloads"]!.AsArray().Skip(1).Select(n => n!.GetValue<string>())),
                Sha1 = f["hashes"]?["sha1"]?.GetValue<string>(),
                Size = f["fileSize"]?.GetValue<long>() ?? 0,
                DisplayName = Path.GetFileName(f["path"]!.GetValue<string>()),
            })
            .ToList();

        if(overridesDir is not null) CopyOverrides(overridesDir, instanceDir);

        await Downloader.DownloadBatchAsync(tasks, progress, ct: ct);
        CMLLog.Info($"Modrinth 整合包 {versionName} 安装完成（实例：{instanceName}）");
        return new ModpackInstallResult(instanceName, instanceDir, loaderType, loaderVersion);
    }

    // ---------------- CurseForge ----------------

    private static async Task<ModpackInstallResult> InstallCurseForgeAsync(string manifestPath, string? overridesDir,
        string gameDir, IProgress<(int, int, string, long, long)>? progress, CancellationToken ct){
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject
            ?? throw new IOException("manifest.json 解析失败");
        var versionName = manifest["name"]?.GetValue<string>() ?? "CurseForge 整合包";
        var mc = manifest["minecraft"]?["version"]?.GetValue<string>() ?? "";
        var loaderId = (manifest["minecraft"]?["modLoaders"] as JsonArray)?.OfType<JsonObject>()
            .Select(l => l["id"]?.GetValue<string>() ?? "").FirstOrDefault() ?? "";
        // loaderId 形如 "forge-47.2.0" / "fabric-0.15.11" / "neoforge-21.1.77"
        var loaderType = loaderId.Split('-').FirstOrDefault() ?? "";
        var loaderVersion = loaderId[(loaderType.Length + 1)..];

        if(string.IsNullOrWhiteSpace(mc))
            throw new IOException("整合包 manifest 缺少 Minecraft 版本，无法安装");

        var instanceName = MakeInstanceName(gameDir, versionName);
        var instanceDir = Path.Combine(gameDir, "versions", instanceName);
        Directory.CreateDirectory(instanceDir);
        _pendingInstanceDir = instanceDir;

        // 1. 加载器：与下载页同一套自包含安装逻辑
        var versionsRoot = Path.Combine(gameDir, "versions");
        HashSet<string> before = Directory.Exists(versionsRoot) ? [.. Directory.EnumerateDirectories(versionsRoot)] : [];
        var loaderVersionDir = await InstallLoaderAsync(loaderType, loaderVersion, mc, gameDir, progress, ct);

        // 2. 以加载器版本为模板创建整合包实例
        CreateInstanceFromLoaderDir(loaderVersionDir, instanceDir, instanceName);

        // 3. 清理临时加载器目录
        CleanupTempLoaderDir(loaderVersionDir, versionsRoot, mc, before);

        // 4. 文件列表：projectID/fileID → 查询下载地址（mods 进实例目录）
        var cfFiles = manifest["files"] as JsonArray ?? [];
        var tasks = new List<DownloadTask>();
        var queryCount = 0;
        foreach(var f in cfFiles.OfType<JsonObject>()){
            var projectId = f["projectID"]?.GetValue<int>();
            var fileId = f["fileID"]?.GetValue<int>();
            if(projectId is null || fileId is null) continue;
            var url = await QueryCurseForgeFileUrlAsync(projectId.Value, fileId.Value, ct);
            queryCount++;
            progress?.Report((queryCount, cfFiles.Count, $"解析 CurseForge 文件 {projectId}/{fileId}", queryCount, cfFiles.Count));
            if(url is null) continue;
            var fileName = Uri.UnescapeDataString(new Uri(url).Segments[^1]);
            tasks.Add(new DownloadTask
            {
                DestPath = Path.Combine(instanceDir, "mods", fileName),
                Urls = Mirrors.ModUrls(url),
                DisplayName = fileName,
            });
        }

        if(overridesDir is not null) CopyOverrides(overridesDir, instanceDir);

        await Downloader.DownloadBatchAsync(tasks, progress, ct: ct);
        CMLLog.Info($"CurseForge 整合包 {versionName} 安装完成（实例：{instanceName}）");
        return new ModpackInstallResult(instanceName, instanceDir, loaderType, loaderVersion);
    }

    // ---------------- 加载器统一入口 ----------------

    // 修改实例加载器：安装新加载器（临时实例）→ 旧目录挪走腾名 → 以原实例名落盘 →
    // 迁移 mods/saves 等用户数据 → 删除旧目录。失败自动回滚，旧实例保持原样。
    public static async Task ChangeLoaderAsync(string gameDir, string instanceName, string oldVersionDir,
        string baseVersion, string loaderType, string loaderVersion,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct){
        var versionsRoot = Path.Combine(gameDir, "versions");
        var before = Directory.GetDirectories(versionsRoot).ToHashSet();
        var targetDir = Path.Combine(versionsRoot, instanceName);
        var backupDir = targetDir + "-cml-old";
        var migrated = false;
        if(Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        try
        {
            var tempDir = await InstallLoaderAsync(loaderType, loaderVersion, baseVersion, gameDir, progress, ct);

            Directory.Move(oldVersionDir, backupDir);
            try
            {
                CreateInstanceFromLoaderDir(tempDir, targetDir, instanceName);
                // 新实例 json 记录基础 MC 版本，便于下次修改与版本判定
                var newJsonPath = Path.Combine(targetDir, instanceName + ".json");
                var json = JsonNode.Parse(File.ReadAllText(newJsonPath)) as JsonObject;
                if(json is not null){
                    json["cmlBaseVersion"] = baseVersion;
                    File.WriteAllText(newJsonPath, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            catch
            {
                Directory.Move(backupDir, oldVersionDir); // 落盘失败，旧目录挪回去
                throw;
            }

            MoveUserData(backupDir, targetDir);
            migrated = true;
            CleanupTempLoaderDir(tempDir, versionsRoot, baseVersion, before);
            try { Directory.Delete(backupDir, true); } // 剩余为旧版本文件，用户数据已迁走
            catch(Exception ex) { CMLLog.Warn($"清理旧实例备份失败（可手动删除 {backupDir}）：{ex.Message}"); }
            CMLLog.Info($"实例 {instanceName} 加载器已改为 {loaderType} {loaderVersion}（基础版本 {baseVersion}）");
        }
        finally
        {
            // 成功前任何一步失败/取消：删掉半成品新目录，旧实例原样保留
            if(!migrated && Directory.Exists(backupDir)){
                try
                {
                    if(Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
                    Directory.Move(backupDir, oldVersionDir);
                }
                catch(Exception ex){ CMLLog.Warn($"修改加载器回滚失败：{ex.Message}"); }
            }
        }
    }

    // 把旧实例目录中的用户数据搬到新实例目录（版本隔离：mods/saves/config 等都在实例目录内）。
    private static void MoveUserData(string oldDir, string newDir){
        foreach(var d in new[] { "mods", "saves", "config", "resourcepacks", "shaderpacks", "screenshots", "crash-reports" }){
            var src = Path.Combine(oldDir, d);
            if(!Directory.Exists(src)) continue;
            var dst = Path.Combine(newDir, d);
            if(Directory.Exists(dst)) Directory.Delete(dst, true);
            Directory.Move(src, dst);
        }
        foreach(var f in new[] { "options.txt", "servers.dat", "servers.dat_old", "usercache.json" }){
            var src = Path.Combine(oldDir, f);
            if(!File.Exists(src)) continue;
            var dst = Path.Combine(newDir, f);
            if(File.Exists(dst)) File.Delete(dst);
            File.Move(src, dst);
        }
    }

    // 按加载器类型安装（与下载页同一套逻辑），返回实际生成的自包含版本目录。
    private static async Task<string> InstallLoaderAsync(string loaderType, string loaderVersion, string gameVersion,
        string gameDir, IProgress<(int, int, string, long, long)>? progress, CancellationToken ct){
        switch(loaderType){
            case "fabric-loader":
            case "fabric":
                return (await FabricInstaller.InstallAsync(gameVersion, loaderVersion, progress, ct)).VersionDir;
            case "forge":
                await ForgeInstaller.InstallAsync(gameVersion, loaderVersion, progress, ct);
                break;
            case "neoforge":
                await NeoForgeInstaller.InstallAsync(gameVersion, loaderVersion, progress, ct);
                break;
            default:
            {
                // 无加载器 → 安装原版
                var entry = await VersionManifest.FindAsync(gameVersion, ct)
                    ?? throw new IOException($"整合包要求的 MC 版本 {gameVersion} 不存在");
                await VanillaInstaller.InstallVanillaAsync(entry, progress, ct);
                return Path.Combine(gameDir, "versions", gameVersion);
            }
        }
        // Forge/NeoForge 安装器生成的版本目录以 MC 版本号开头（如 1.20.1-forge-47.2.0）
        return FindNewestVersionDir(gameDir, gameVersion)
            ?? throw new IOException($"{loaderType} 安装后未找到版本目录");
    }

    // 以加载器自包含版本为模板创建整合包实例：复制 json 与 jar 并重命名为实例 id。
    private static void CreateInstanceFromLoaderDir(string loaderVersionDir, string instanceDir, string instanceName){
        if(!Directory.Exists(loaderVersionDir))
            throw new IOException($"加载器版本目录不存在：{loaderVersionDir}");
        Directory.CreateDirectory(instanceDir);

        var jsonSrc = Directory.EnumerateFiles(loaderVersionDir, "*.json").FirstOrDefault()
            ?? throw new IOException($"加载器版本目录缺少 json：{loaderVersionDir}");
        var json = JsonNode.Parse(File.ReadAllText(jsonSrc)) as JsonObject
            ?? throw new IOException("加载器版本 json 解析失败");
        json["id"] = instanceName;
        json.Remove("inheritsFrom");
        File.WriteAllText(Path.Combine(instanceDir, instanceName + ".json"),
            json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        // jar 一并重命名：实例自包含，classpath 指向 versions/<实例>/<实例>.jar
        var jarSrc = Directory.EnumerateFiles(loaderVersionDir, "*.jar").FirstOrDefault();
        if(jarSrc is not null)
            File.Copy(jarSrc, Path.Combine(instanceDir, instanceName + ".jar"), overwrite: true);
        // natives 目录不复制，启动时自动重新解压
    }

    // 删除本次安装临时生成的加载器版本目录（整合包实例已复制其内容）。
    private static void CleanupTempLoaderDir(string loaderVersionDir, string versionsRoot, string gameVersion,
        HashSet<string> before){
        var vanillaDir = Path.Combine(versionsRoot, gameVersion);
        if(loaderVersionDir == vanillaDir) return;                       // 原版基础目录，保留
        if(!Directory.Exists(loaderVersionDir)) return;
        if(before.Contains(loaderVersionDir)) return;                    // 安装前就存在，不删
        try { Directory.Delete(loaderVersionDir, true); }
        catch(Exception ex) { CMLLog.Warn($"清理临时加载器目录失败：{ex.Message}"); }
    }

    // 通过 MCIM 镜像查询 CurseForge 文件的真实下载地址。
    private static async Task<string?> QueryCurseForgeFileUrlAsync(int projectId, int fileId, CancellationToken ct){
        try{
            var url = $"https://api.curseforge.com/v1/mods/{projectId}/files/{fileId}";
            var text = await HttpUtil.GetStringAsync(Mirrors.ModUrls(url).Last(), ct);
            var data = (JsonNode.Parse(text) as JsonObject)?["data"] as JsonObject;
            return data?["downloadUrl"]?.GetValue<string>();
        }
        catch(Exception ex){
            CMLLog.Warn($"CurseForge 文件查询失败 {projectId}/{fileId}：{ex.Message}");
            return null;
        }
    }

    // ---------------- 工具 ----------------

    private static void CopyOverrides(string overridesDir, string instanceDir){
        foreach(var src in Directory.EnumerateFiles(overridesDir, "*", SearchOption.AllDirectories)){
            var rel = Path.GetRelativePath(overridesDir, src);
            var dst = Path.Combine(instanceDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: true);
        }
        CMLLog.Info("整合包 overrides 已应用到实例目录");
    }

    private static string MakeInstanceName(string gameDir, string baseName){
        var safe = string.Join("_", baseName.Split(Path.GetInvalidFileNameChars()));
        if(safe.Length > 60) safe = safe[..60];
        var name = safe;
        var i = 2;
        while(Directory.Exists(Path.Combine(gameDir, "versions", name)))
            name = $"{safe}-{i++}";
        return name;
    }

    private static string? FindNewestVersionDir(string gameDir, string mcVersion){
        var versionsDir = Path.Combine(gameDir, "versions");
        if(!Directory.Exists(versionsDir)) return null;
        return Directory.EnumerateDirectories(versionsDir)
            .Where(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".json")))
            .Where(d => Path.GetFileName(d).StartsWith(mcVersion))
            .OrderByDescending(d => File.GetLastWriteTime(Path.Combine(d, Path.GetFileName(d) + ".json")))
            .FirstOrDefault();
    }
}
