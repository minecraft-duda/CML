using CML.Core.Common;

namespace CML.Core.Net;

// 下载源调度（借鉴 PCL 的镜像映射思路）： - Mojang 官方源 ↔ BMCLAPI（bmclapi2.bangbang93.com） - Modrinth / CurseForge ↔ MCIM（mod.mcimirror.top）
public static class Mirrors{
    private const string Bmclapi = "https://bmclapi2.bangbang93.com";
    private const string Mcim = "https://mod.mcimirror.top";

    // 按配置返回候选 URL 顺序（第一个为首选）。
    private static IEnumerable<string> Order(IEnumerable<string> official, IEnumerable<string> mirror)
        => AppConfig.Current.PreferBmclapi ? mirror.Concat(official) : official.Concat(mirror);

    // 版本列表 URL（version_manifest）。
    public static IEnumerable<string> VersionListUrls()
        => Order(["https://launchermeta.mojang.com/mc/game/version_manifest_v2.json"],
                 [$"{Bmclapi}/mc/game/version_manifest_v2.json"]);

    // Launcher/Meta/版本 Json/Jar 文件 URL 候选。
    public static IEnumerable<string> MetaUrls(string original){
        var mirror = original
            .Replace("https://piston-data.mojang.com", Bmclapi)
            .Replace("https://piston-meta.mojang.com", Bmclapi)
            .Replace("https://launcher.mojang.com", Bmclapi)
            .Replace("https://launchermeta.mojang.com", Bmclapi)
            .Replace("https://meta.fabricmc.net", $"{Bmclapi}/fabric-meta");
        return Order([original], [mirror]);
    }

    // Assets 文件 URL 候选。
    public static IEnumerable<string> AssetUrls(string original){
        original = original.Replace("http://resources.download.minecraft.net", "https://resources.download.minecraft.net");
        var mirror = original
            .Replace("https://piston-data.mojang.com", $"{Bmclapi}/assets")
            .Replace("https://piston-meta.mojang.com", $"{Bmclapi}/assets")
            .Replace("https://resources.download.minecraft.net", $"{Bmclapi}/assets");
        return Order([original], [mirror]);
    }

    // Libraries 文件 URL 候选。
    public static IEnumerable<string> LibraryUrls(string original){
        // Forge/Fabric/NeoForge 库文件不走 Mojang 官方源（官方没有这些文件）
        var isLoaderLib = original.Contains("minecraftforge") ||
                          original.Contains("fabricmc") ||
                          original.Contains("neoforged");
        string Mirror(string u) => u
            .Replace("https://piston-data.mojang.com", $"{Bmclapi}/maven")
            .Replace("https://piston-meta.mojang.com", $"{Bmclapi}/maven")
            .Replace("https://libraries.minecraft.net", $"{Bmclapi}/maven")
            .Replace("https://maven.fabricmc.net", $"{Bmclapi}/maven");

        string MirrorLibs(string u) => u
            .Replace("https://piston-data.mojang.com", $"{Bmclapi}/libraries")
            .Replace("https://piston-meta.mojang.com", $"{Bmclapi}/libraries")
            .Replace("https://libraries.minecraft.net", $"{Bmclapi}/libraries");

        if(isLoaderLib){
            var m1 = Mirror(original);
            if(m1 != original) yield return m1;
            var m2 = MirrorLibs(original);
            if(m2 != original) yield return m2;
            yield return original;
        }
        else{
            yield return original;
            var m1 = Mirror(original);
            if(m1 != original) yield return m1;
            var m2 = MirrorLibs(original);
            if(m2 != original) yield return m2;
        }
    }

    // Java 运行时列表（Mojang java-runtime all.json）。
    public static IEnumerable<string> JavaRuntimeListUrls()
        => Order(
            ["https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json"],
            [$"{Bmclapi}/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json"]);

    // Mod 相关 URL（Modrinth / CurseForge）映射到 MCIM 镜像，作为下载候选追加。
    public static IEnumerable<string> ModUrls(string original){
        yield return original;
        var mirror = original
            .Replace("https://api.modrinth.com", $"{Mcim}/modrinth")
            .Replace("https://staging-api.modrinth.com", $"{Mcim}/modrinth")
            .Replace("https://cdn.modrinth.com", Mcim)
            .Replace("https://api.curseforge.com", $"{Mcim}/curseforge")
            .Replace("https://edge.forgecdn.net", Mcim)
            .Replace("https://mediafilez.forgecdn.net", Mcim)
            .Replace("https://media.forgecdn.net", Mcim);
        if(mirror != original) yield return mirror;
    }

    // Forge 安装器/元数据 URL 候选（官方 maven ↔ BMCLAPI maven）。
    public static IEnumerable<string> ForgeUrls(string original){
        var mirror = original
            .Replace("https://maven.minecraftforge.net", $"{Bmclapi}/maven")
            .Replace("https://files.minecraftforge.net", Bmclapi);
        return Order([original], [mirror]);
    }

    // NeoForge maven URL 候选（官方 ↔ BMCLAPI neoforge 镜像）。
    public static IEnumerable<string> NeoForgeUrls(string original){
        var mirror = original
            .Replace("https://maven.neoforged.net/releases", $"{Bmclapi}/neoforge/maven/releases")
            .Replace("https://maven.neoforged.net/api/maven/details/releases", $"{Bmclapi}/neoforge/meta/api/maven/details/releases")
            .Replace("https://maven.neoforged.net/api/maven/versions/releases", $"{Bmclapi}/neoforge/meta/api/maven/versions/releases");
        return Order([original], [mirror]);
    }
}
