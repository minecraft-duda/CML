using System.IO;
using System.Text.Json;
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

    // 重命名实例目录，并同步改名 json/jar 文件、更新 json 内的 id。
    public static void Rename(McVersion v, string newName){
        var newDir = Path.Combine(Path.GetDirectoryName(v.VersionDir)!, newName);
        Directory.Move(v.VersionDir, newDir);

        var oldJson = Path.Combine(newDir, v.Name + ".json");
        var oldJar = Path.Combine(newDir, v.Name + ".jar");
        var newJson = Path.Combine(newDir, newName + ".json");
        var newJar = Path.Combine(newDir, newName + ".jar");

        if(File.Exists(oldJson)){
            var json = JsonNode.Parse(File.ReadAllText(oldJson)) as JsonObject;
            if(json is not null){
                json["id"] = newName;
                File.WriteAllText(newJson, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Delete(oldJson);
            }
            else{
                File.Move(oldJson, newJson);
            }
        }
        if(File.Exists(oldJar)) File.Move(oldJar, newJar);
    }

    // 校验实例名是否可用作目录名（非法字符 / 空 / 过长）；合法返回 null，否则返回原因。
    public static string? ValidateName(string name){
        if(string.IsNullOrWhiteSpace(name)) return "实例名称不能为空";
        if(name.Length > 64) return "实例名称不能超过 64 个字符";
        if(name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')) return "实例名称不能以点或空格结尾";
        if(name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "实例名称包含非法字符";
        return null;
    }

    // 旧版本没有 javaVersion 字段，按 assetIndex 粗略推断 Java 大版本。
    public static int GuessJavaMajor(string assetIndexId) => assetIndexId switch
    {
        "legacy" or "pre-1.6" => 8,
        _ => 8,
    };
}
