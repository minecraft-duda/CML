using System.IO;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CML.Core.Minecraft;

// 已安装的游戏实例（versions 目录下的一个子目录）。
public sealed class McVersion{
    public required string Name { get; init; }
    public required string VersionDir { get; init; }

    [JsonIgnore]
    public string JsonPath => Path.Combine(VersionDir, Name + ".json");
    [JsonIgnore]
    public string JarPath => Path.Combine(VersionDir, Name + ".jar");

    // 完整的合并后的 version json（处理 inheritsFrom）。
    public JsonObject Json { get; private set; } = [];

    [JsonIgnore]
    public bool Exists => File.Exists(JsonPath) && File.Exists(JarPath);

    [JsonIgnore]
    public string MainClass => Json["mainClass"]?.GetValue<string>() ?? "";

    [JsonIgnore]
    public string? LegacyArguments => Json["minecraftArguments"]?.GetValue<string>();

    [JsonIgnore]
    public JsonObject? Arguments => Json["arguments"] as JsonObject;

    [JsonIgnore]
    public string AssetIndexId => Json["assetIndex"]?["id"]?.GetValue<string>() ?? Json["assets"]?.GetValue<string>() ?? "legacy";

    [JsonIgnore]
    public string? AssetIndexUrl => Json["assetIndex"]?["url"]?.GetValue<string>();

    [JsonIgnore]
    public string VersionType => Json["type"]?.GetValue<string>() ?? "unknown";

    [JsonIgnore]
    public string? JavaComponent => Json["javaVersion"]?["component"]?.GetValue<string>();

    [JsonIgnore]
    public int JavaMajor => Json["javaVersion"]?["majorVersion"]?.GetValue<int>() ?? GuessJavaMajor(AssetIndexId);

    [JsonIgnore]
    public DateTime ModifiedTime
    {
        get
        {
            try { return File.GetLastWriteTime(JsonPath); }
            catch { return DateTime.MinValue; }
        }
    }

    // 基础 MC 版本推断：自定义标记 → Forge/NeoForge 产物自带字段 → 未改名实例的 id 前缀。
    public string? BaseVersion
    {
        get
        {
            if(Json["cmlBaseVersion"] is JsonValue bv) return bv.GetValue<string>();
            if(Json["minecraft"] is JsonValue mv) return mv.GetValue<string>();
            var m = System.Text.RegularExpressions.Regex.Match(Name, @"^(\d+(\.\d+)+)");
            return m.Success ? m.Groups[1].Value : null;
        }
    }

    // 检测加载器类型（用于 UI 显示）。
    public string LoaderLabel
    {
        get
        {
            var mainClass = MainClass;
            var libs = Json["libraries"] is JsonArray arr ? string.Join(",", arr) : "";
            if(mainClass.Contains("fmlclient") || libs.Contains("minecraftforge")) return "Forge";
            if(mainClass.Contains("neoforge") || libs.Contains("neoforged")) return "NeoForge";
            if(mainClass.Contains("fabric") || libs.Contains("fabricmc")) return "Fabric";
            if(mainClass.Contains("optifine") || libs.Contains("optifine")) return "OptiFine";
            return "原版";
        }
    }

    public static McVersion FromDir(string dir){
        var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
        var v = new McVersion { Name = name, VersionDir = dir };
        try{
            v.Json = JsonNode.Parse(File.ReadAllText(v.JsonPath)) as JsonObject ?? [];
        }
        catch(Exception ex){
            CMLLog.Error($"解析版本 {name} 的 json 失败", ex);
        }
        return v;
    }

    // 扫描游戏目录下所有实例。
    public static List<McVersion> Scan(string gameDir){
        var versionsDir = Path.Combine(gameDir, "versions");
        var list = new List<McVersion>();
        if(!Directory.Exists(versionsDir)) return list;
        foreach(var dir in Directory.EnumerateDirectories(versionsDir)){
            var name = Path.GetFileName(dir);
            if(!File.Exists(Path.Combine(dir, name + ".json"))) continue;
            try{
                list.Add(FromDir(dir));
            }
            catch(Exception ex){
                CMLLog.Warn($"跳过损坏的版本目录 {dir}：{ex.Message}");
            }
        }
        return list.OrderByDescending(v => v.ModifiedTime).ToList();
    }

    // 旧版本没有 javaVersion 字段，按 assetIndex 粗略推断 Java 大版本。
    public static int GuessJavaMajor(string assetIndexId) => assetIndexId switch
    {
        "legacy" or "pre-1.6" => 8,
        _ => 8,
    };
}
