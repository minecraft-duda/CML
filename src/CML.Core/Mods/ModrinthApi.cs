using System.IO;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Mods;

// Modrinth 搜索结果项。
public sealed record ModrinthProject(string Id, string Slug, string Title, string Description,
    string ProjectType, long Downloads, string IconUrl, string[] Categories, DateTime Published);

// Modrinth 文件（version file）。
public sealed record ModrinthFile(string FileName, string Url, string Sha1, long Size, string Changelog = "");

// Modrinth API（搜索 / 版本文件列表），下载走 MCIM 镜像优先。
public static class ModrinthApi{
    private const string Base = "https://api.modrinth.com/v2";

    public static async Task<List<ModrinthProject>> SearchAsync(string query, string projectType,
        string? gameVersion = null, string? loader = null, int limit = 25,
        string index = "relevance", CancellationToken ct = default){
        var facets = new List<string> { $"[\"project_type:{projectType}\"]" };
        if(!string.IsNullOrEmpty(gameVersion)) facets.Add($"[\"versions:{gameVersion}\"]");
        if(!string.IsNullOrEmpty(loader)) facets.Add($"[\"categories:{loader}\"]");

        var url = $"{Base}/search?limit={limit}&index={index}" +
                  $"&query={Uri.EscapeDataString(query ?? "")}" +
                  $"&facets=[{Uri.EscapeDataString(string.Join(",", facets))}]";

        var text = await GetTextAsync(Mirrors.ModUrls(url), ct);
        var json = JsonNode.Parse(text) as JsonObject;
        var hits = json?["hits"] as JsonArray ?? [];
        return hits.OfType<JsonObject>().Select(h => new ModrinthProject(
            h["project_id"]?.GetValue<string>() ?? "",
            h["slug"]?.GetValue<string>() ?? "",
            h["title"]?.GetValue<string>() ?? "",
            h["description"]?.GetValue<string>() ?? "",
            h["project_type"]?.GetValue<string>() ?? projectType,
            h["downloads"]?.GetValue<long>() ?? 0,
            h["icon_url"]?.GetValue<string>() ?? "",
            (h["categories"] as JsonArray)?.OfType<JsonValue>()
                .Select(v => v.GetValue<string>()).ToArray() ?? [],
            DateTime.TryParse(h["date_created"]?.GetValue<string>(), out var pub) ? pub : DateTime.MinValue
        )).Where(p => p.Id.Length > 0).ToList();
    }

    // 某项目的版本文件列表（可按游戏版本/加载器过滤）。
    public static async Task<List<(string VersionName, ModrinthFile Primary, string[] GameVersions, string[] Loaders, DateTime Published)>>
        GetVersionsAsync(string projectId, string? gameVersion = null, string? loader = null,
            CancellationToken ct = default){
        var url = $"{Base}/project/{projectId}/version";
        if(!string.IsNullOrEmpty(gameVersion) || !string.IsNullOrEmpty(loader)){
            var parts = new List<string>();
            if(gameVersion != null) parts.Add("game_versions=[\"" + gameVersion + "\"]");
            if(loader != null) parts.Add("loaders=[\"" + loader + "\"]");
            url += "?" + string.Join("&", parts);
        }

        var text = await GetTextAsync(Mirrors.ModUrls(url), ct);
        var arr = JsonNode.Parse(text) as JsonArray ?? [];
        var result = new List<(string, ModrinthFile, string[], string[], DateTime)>();
        foreach(var v in arr.OfType<JsonObject>()){
            var files = v["files"] as JsonArray ?? [];
            var fileObj = files.OfType<JsonObject>().FirstOrDefault(f => f["primary"]?.GetValue<bool>() == true)
                          ?? files.OfType<JsonObject>().FirstOrDefault();
            if(fileObj is null) continue;
            var file = new ModrinthFile(
                fileObj["filename"]?.GetValue<string>() ?? "file.jar",
                fileObj["url"]?.GetValue<string>() ?? "",
                fileObj["hashes"]?["sha1"]?.GetValue<string>() ?? "",
                fileObj["size"]?.GetValue<long>() ?? 0,
                v["changelog"]?.GetValue<string>() ?? "");
            result.Add((
                v["version_number"]?.GetValue<string>() ?? v["name"]?.GetValue<string>() ?? "",
                file,
                (v["game_versions"] as JsonArray)?.OfType<JsonValue>().Select(x => x.GetValue<string>()).ToArray() ?? [],
                (v["loaders"] as JsonArray)?.OfType<JsonValue>().Select(x => x.GetValue<string>()).ToArray() ?? [],
                DateTime.TryParse(v["date_published"]?.GetValue<string>(), out var pub) ? pub : DateTime.MinValue));
        }
        return result;
    }
    public static async Task<string?> FindProjectIdBySha1Async(string sha1, CancellationToken ct = default){
        try{
            var text = await GetTextAsync([$"{Base}/version_file/{sha1}?multiple=false"], ct);
            if(JsonNode.Parse(text) is not JsonObject v) return null;
            return v["project_id"]?.GetValue<string>();
        }
        catch{
            return null; 
        }
    }

    public static Task DownloadAsync(ModrinthFile file, string destDir, CancellationToken ct = default) =>
        Downloader.DownloadFileAsync(new DownloadTask
        {
            DestPath = Path.Combine(destDir, file.FileName),
            Urls = Mirrors.ModUrls(file.Url),
            Sha1 = string.IsNullOrEmpty(file.Sha1) ? null : file.Sha1,
            Size = file.Size,
            DisplayName = file.FileName,
        }, ct);

    private static async Task<string> GetTextAsync(IEnumerable<string> urls, CancellationToken ct){
        Exception? last = null;
        foreach(var url in urls){
            try { return await HttpUtil.GetStringAsync(url, ct); }
            catch(Exception ex) { last = ex; CMLLog.Warn($"Modrinth 源失败：{url}，{ex.Message}"); }
        }
        throw new IOException("无法访问 Modrinth（官方源与 MCIM 镜像均失败）", last);
    }
}
