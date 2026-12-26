using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CML.Core.Mods;

// 一个 mod 的元数据信息（Icon = jar 内图标文件字节，可能为空）。
public sealed record ModInfo(string FileName, string Name, string Version, string Authors, string Loader,
    string FilePath, string Description = "", byte[]? Icon = null);

// 扫描实例 mods 目录，解析 jar 内置元数据： Fabric（fabric.mod.json）、Forge/NeoForge（mods.toml / neoforge.mods.toml）、旧 Forge（mcmod.info）。
public static class ModScanner{
    public static List<ModInfo> Scan(string modsDir){
        var result = new List<ModInfo>();
        if(!Directory.Exists(modsDir)) return result;
        foreach(var jar in Directory.EnumerateFiles(modsDir, "*.jar").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)){
            var fileName = Path.GetFileName(jar);
            try{
                using var fs = File.OpenRead(jar);
                using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                result.Add(ReadJar(zip, fileName, jar));
            }
            catch(Exception ex){
                CMLLog.Warn($"读取 mod 元数据失败：{fileName}，{ex.Message}");
                result.Add(new ModInfo(fileName, fileName, "", "", "", jar));
            }
        }
        return result;
    }

    private static ModInfo ReadJar(ZipArchive zip, string fileName, string fullPath){
        // 1. Fabric
        var entry = zip.GetEntry("fabric.mod.json");
        if(entry is not null){
            try{
                var json = JsonNode.Parse(new StreamReader(entry.Open()).ReadToEnd()) as JsonObject;
                var name = json?["name"]?.GetValue<string>() is { Length: > 0 } n ? n
                    : json?["id"]?.GetValue<string>() ?? fileName;
                var authors = json?["authors"] is JsonArray arr
                    ? string.Join(", ", arr.Select(a => a is JsonObject o
                            ? o["name"]?.GetValue<string>()
                            : a?.GetValue<string>())
                        .Where(s => !string.IsNullOrWhiteSpace(s)))
                    : "";
                var desc = json?["description"] is JsonValue dv && dv.TryGetValue<string>(out var d) ? d : "";
                var iconPath = json?["icon"] switch
                {
                    JsonValue iv when iv.TryGetValue<string>(out var ip) => ip,
                    JsonObject io => io["src"]?.GetValue<string>(),
                    _ => null,
                };
                return new ModInfo(fileName, name, json?["version"]?.GetValue<string>() ?? "", authors, "Fabric",
                    fullPath, desc, ReadIcon(zip, iconPath));
            }
            catch { /* 元数据损坏则走后续回退 */ }
        }

        // 2. Forge / NeoForge
        foreach(var (path, loader) in new[]
                 {
                     ("META-INF/mods.toml", "Forge"),
                     ("META-INF/neoforge.mods.toml", "NeoForge"),
                 }){
            entry = zip.GetEntry(path);
            if(entry is null) continue;
            var text = new StreamReader(entry.Open()).ReadToEnd();
            var name = Regex.Match(text, """displayName\s*=\s*["']([^"']+)["']""").Groups[1].Value;
            var version = Regex.Match(text, """(?m)^\s*version\s*=\s*["']([^"']+)["']""").Groups[1].Value;
            var authors = Regex.Match(text, """authors\s*=\s*["']([^"']+)["']""").Groups[1].Value;
            var desc = Regex.Match(text, """(?s)description\s*=\s*["']{1,3}\s*(.+?)["']{1,3}\s*\r?$""", RegexOptions.Multiline).Groups[1].Value.Trim();
            var logoFile = Regex.Match(text, """logoFile\s*=\s*["']([^"']+)["']""").Groups[1].Value;
            return new ModInfo(fileName,
                name.Length > 0 ? name : fileName,
                Regex.Replace(version, @"\$\{[^}]*\}", "").Trim(),
                authors, loader, fullPath, desc, ReadIcon(zip, logoFile));
        }

        // 3. 旧 Forge mcmod.info
        entry = zip.GetEntry("mcmod.info");
        if(entry is not null){
            try{
                var arr = JsonNode.Parse(new StreamReader(entry.Open()).ReadToEnd()) as JsonArray;
                var o = arr?.OfType<JsonObject>().FirstOrDefault();
                var authorText = (o?["authorList"] ?? o?["authors"]) switch
                {
                    JsonArray a => string.Join(", ", a.Select(n => n?.GetValue<string>()).Where(s => !string.IsNullOrEmpty(s))),
                    JsonValue v when v.TryGetValue<string>(out var s) => s,
                    _ => "",
                };
                return new ModInfo(fileName,
                    o?["name"]?.GetValue<string>() ?? fileName,
                    o?["version"]?.GetValue<string>() ?? "",
                    authorText, "Forge(旧)", fullPath,
                    o?["description"]?.GetValue<string>() ?? "", ReadIcon(zip, o?["logoFile"]?.GetValue<string>()));
            }
            catch { /* fallthrough */ }
        }

        return new ModInfo(fileName, fileName, "", "", "", fullPath);
    }

    // 读取 jar 内图标文件字节（拒绝路径穿越）。
    private static byte[]? ReadIcon(ZipArchive zip, string? path){
        if(string.IsNullOrWhiteSpace(path) || path.Contains("..")) return null;
        try{
            var entry = zip.GetEntry(path.TrimStart('/'));
            if(entry is null || entry.Length == 0 || entry.Length > 1024 * 1024) return null;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.Length == 0 ? null : ms.ToArray();
        }
        catch{ return null; }
    }
}
