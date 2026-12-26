using System.IO;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// NeoForge 安装：下载官方安装器并以 --installClient 参数运行（安装到游戏目录）。
public static class NeoForgeInstaller{
    private static bool IsLegacy(string mcVersion) =>
        Version.TryParse(mcVersion, out var v) && v.Major == 1 &&
        (v.Minor < 20 || (v.Minor == 20 && v.Build <= 1));

    // 获取 NeoForge 版本列表。返回 (显示名, 安装器版本) 列表。
    public static async Task<List<(string Display, string ApiVersion)>> GetVersionsAsync(string mcVersion,
        CancellationToken ct = default){
        var result = new List<(string Display, string ApiVersion)>();
        // 1.20.1 及更早走 net/neoforged/forge（版本号带 MC 前缀），之后走 net/neoforged/neoforge
        if(IsLegacy(mcVersion)){
            var text = await TryGetTextAsync(
                Mirrors.NeoForgeUrls("https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/forge"), ct);
            if(text is null) throw new IOException("无法获取 NeoForge（legacy forge）版本列表");
            var json = JsonNode.Parse(text) as JsonObject;
            var versions = json?["versions"] as JsonArray ?? [];
            result.AddRange(versions.OfType<JsonValue>()
                .Select(n => n.GetValue<string>())
                .Where(s => s.StartsWith(mcVersion + "-"))
                .Select(s => (s, s)));
        }
        else{
            var text = await TryGetTextAsync(
                Mirrors.NeoForgeUrls("https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge"), ct);
            if(text is null) throw new IOException("无法获取 NeoForge 版本列表");
            var json = JsonNode.Parse(text) as JsonObject;
            var versions = json?["versions"] as JsonArray ?? [];

            // 版本号前两段对应 MC 版本：21.1.77 → 1.21.1；26.3.0.51-beta → 26.3（MC 新版本号方案无 "1." 前缀）
            foreach(var s in versions.OfType<JsonValue>().Select(n => n.GetValue<string>())){
                var core = s.Split('-')[0];
                var seg = core.Split('.');
                if(seg.Length < 2) continue;
                if(!int.TryParse(seg[0], out var major) || !int.TryParse(seg[1], out var minor)) continue;
                var mapped = major >= 26 ? $"{major}.{minor}" : $"1.{major}.{minor}";
                // MC "1.21" 等价于映射出的 "1.21.0"
                if(mapped == mcVersion || (minor == 0 && $"1.{major}" == mcVersion)) result.Add((s, s));
            }

            // API 返回字典序，按数值降序整理（正式版排在同版本号 beta 前）
            result = result
                .Select(x => (x, k: VersionKey(x.ApiVersion)))
                .OrderByDescending(t => (t.k.Major, t.k.Minor, t.k.Patch))
                .ThenBy(t => t.k.Beta)
                .Select(t => t.x)
                .ToList();
        }
        return result;
    }

    public static async Task<McVersion> InstallAsync(string mcVersion, string neoVersion,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        // NeoForge 版本继承原版 —— 先确保原版本体已安装（原版与 NeoForge 实例并存，互不影响）
        await VanillaInstaller.EnsureVanillaBaseAsync(mcVersion, progress, ct);

        var gameDir = AppConfig.Current.GameDir;
        var package = IsLegacy(mcVersion) ? "forge" : "neoforge";
        var installerUrl = $"https://maven.neoforged.net/releases/net/neoforged/{package}/{neoVersion}/{package}-{neoVersion}-installer.jar";
        var installerPath = Path.Combine(CmlPaths.TempDir, $"neoforge-{neoVersion}-installer.jar");

        await Downloader.DownloadFileAsync(new DownloadTask
        {
            DestPath = installerPath,
            Urls = Mirrors.NeoForgeUrls(installerUrl),
            DisplayName = $"NeoForge {neoVersion} 安装器",
        }, ct);
        progress?.Report((1, 1, "正在运行 NeoForge 安装器", 1, 1));

        // installer 生成的版本 id 可能与 maven 版本号不同，用目录差集确定真实 id
        var before = McVersion.Scan(gameDir).Select(v => v.Name).ToHashSet();
        await InstallerRunner.RunInstallerAsync(installerPath, gameDir, ct);
        var newId = McVersion.Scan(gameDir).Select(v => v.Name).FirstOrDefault(n => !before.Contains(n))
            ?? throw new IOException("安装器运行完毕但未生成版本目录（详情见日志）");

        // installer 产出的是继承式版本（inheritsFrom），改造为自包含：
        // 合并原版 json 去掉继承，补丁版客户端 jar 保留在 libraries（无 versions/<id>.jar）
        FabricInstaller.MakeSelfContained(gameDir, newId);

        var version = McVersion.FromDir(Path.Combine(gameDir, "versions", newId));
        CMLLog.Info($"NeoForge {newId}（{mcVersion}）安装完成（自包含实例）");
        return version;
    }

    // 版本号排序键：数值降序用，beta 后置。
    private static (int Major, int Minor, int Patch, bool Beta) VersionKey(string v){
        var parts = v.Split('-');
        var seg = parts[0].Split('.');
        int P(int i) => seg.Length > i && int.TryParse(seg[i], out var x) ? x : 0;
        return (P(0), P(1), P(2), parts.Length > 1);
    }

    private static async Task<string?> TryGetTextAsync(IEnumerable<string> urls, CancellationToken ct){
        Exception? last = null;
        foreach(var url in urls){
            try { return await HttpUtil.GetStringAsync(url, ct); }
            catch(Exception ex) { last = ex; CMLLog.Warn($"NeoForge 源失败：{url}，{ex.Message}"); }
        }
        CMLLog.Error("NeoForge 所有源均失败", last);
        return null;
    }
}
