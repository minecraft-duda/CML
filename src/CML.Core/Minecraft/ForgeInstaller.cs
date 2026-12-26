using System.IO;
using System.Xml.Linq;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// Forge 安装：maven-metadata 获取版本列表，下载安装器后以 --installClient 运行。
public static class ForgeInstaller{
    // 获取某 MC 版本可用的 Forge 版本号（如 47.2.0）。
    public static async Task<List<string>> GetVersionsAsync(string mcVersion, CancellationToken ct = default){
        var metadataUrl = "https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml";
        List<string>? versions = null;
        Exception? last = null;
        foreach(var url in Mirrors.ForgeUrls(metadataUrl)){
            try{
                var xml = XDocument.Parse(await HttpUtil.GetStringAsync(url, ct));
                if(xml.Root is null) throw new IOException("metadata 为空");

                // 版本号形如 1.20.1-47.2.0（旧版为 1.7.10-10.13.4.1614-1.7.10）
                // <version> 位于 metadata > versioning > versions 第三层，必须用 Descendants
                var list = xml.Root.Descendants("version")
                    .Select(e => e.Value)
                    .Where(v => v.StartsWith(mcVersion + "-"))
                    .Select(v => v[(mcVersion.Length + 1)..])
                    .Where(v => v.All(c => char.IsDigit(c) || c == '.')) // 过滤带字母 branch 后缀的（如 12.16.0.1766-1.9）
                    .ToList();
                if(list.Count > 0){
                    versions = list;
                    break;
                }
                // BMCLAPI 的 forge metadata 停留在 1.18 时代：内容合法但匹配 0 个，必须换下一个源
                CMLLog.Warn($"Forge 源无 {mcVersion} 的版本，尝试下一个源：{url}");
            }
            catch(Exception ex){
                last = ex;
                CMLLog.Warn($"Forge maven 元数据获取失败：{url}，{ex.Message}");
            }
        }
        if(versions is null)
            throw new IOException("无法获取 Forge 版本列表", last);
        return versions;
    }

    public static async Task<McVersion> InstallAsync(string mcVersion, string forgeVersion,
        IProgress<(int, int, string, long, long)>? progress, CancellationToken ct = default){
        // Forge 版本继承原版 —— 先确保原版本体已安装（原版与 Forge 实例并存，互不影响）
        await VanillaInstaller.EnsureVanillaBaseAsync(mcVersion, progress, ct);

        var gameDir = AppConfig.Current.GameDir;
        var full = $"{mcVersion}-{forgeVersion}";
        var installerUrl = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{full}/forge-{full}-installer.jar";
        var installerPath = Path.Combine(CmlPaths.TempDir, $"forge-{full}-installer.jar");

        await Downloader.DownloadFileAsync(new DownloadTask
        {
            DestPath = installerPath,
            Urls = Mirrors.ForgeUrls(installerUrl),
            DisplayName = $"Forge {full} 安装器",
        }, ct);
        progress?.Report((1, 1, "正在运行 Forge 安装器（可能需要几分钟）", 1, 1));

        // installer 生成的版本 id 与 maven 坐标不同（如 1.21.1-forge-52.1.2），用目录差集确定真实 id
        var before = McVersion.Scan(gameDir).Select(v => v.Name).ToHashSet();
        await InstallerRunner.RunInstallerAsync(installerPath, gameDir, ct);
        var newId = McVersion.Scan(gameDir).Select(v => v.Name).FirstOrDefault(n => !before.Contains(n))
            ?? throw new IOException("安装器运行完毕但未生成版本目录（详情见日志）");

        // installer 产出的是继承式版本（inheritsFrom），改造为自包含：
        // 合并原版 json 去掉继承，补丁版客户端 jar 保留在 libraries（无 versions/<id>.jar）
        FabricInstaller.MakeSelfContained(gameDir, newId);

        var version = McVersion.FromDir(Path.Combine(gameDir, "versions", newId));
        CMLLog.Info($"Forge {newId} 安装完成（自包含实例）");
        return version;
    }
}
