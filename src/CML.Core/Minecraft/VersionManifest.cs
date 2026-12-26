using System.IO;
using System.Text.Json.Nodes;
using CML.Core.Net;

namespace CML.Core.Minecraft;

// 版本清单中的一项。
public sealed record ManifestEntry(string Id, string Type, string Url, DateTimeOffset ReleaseTime);

// Mojang 版本列表获取。
public static class VersionManifest{
    private static List<ManifestEntry>? _cache;
    private static DateTimeOffset _cacheTime;

    public static async Task<List<ManifestEntry>> FetchAsync(CancellationToken ct = default){
        if(_cache is { Count: > 0 } && DateTimeOffset.UtcNow - _cacheTime < TimeSpan.FromMinutes(10))
            return _cache;

        Exception? last = null;
        foreach(var url in Mirrors.VersionListUrls()){
            try{
                var text = await HttpUtil.GetStringAsync(url, ct);
                var json = JsonNode.Parse(text) as JsonObject;
                var versions = json?["versions"] as JsonArray;
                if(versions is null || versions.Count < 200)
                    throw new IOException($"版本列表异常（{url}）");

                var list = versions.OfType<JsonObject>()
                    .Select(v => new ManifestEntry(
                        v["id"]?.GetValue<string>() ?? "",
                        v["type"]?.GetValue<string>() ?? "",
                        v["url"]?.GetValue<string>() ?? "",
                        v["releaseTime"] is JsonValue tv && tv.TryGetValue<DateTimeOffset>(out var t) ? t : default))
                    .Where(e => e.Id.Length > 0)
                    .ToList();
                _cache = list;
                _cacheTime = DateTimeOffset.UtcNow;
                CMLLog.Info($"版本列表获取成功（{url}），共 {list.Count} 个版本");
                return list;
            }
            catch(Exception ex){
                last = ex;
                CMLLog.Warn($"版本列表源失败：{url}，{ex.Message}");
            }
        }
        throw new IOException("无法获取 Minecraft 版本列表，请检查网络", last);
    }

    // 取某个版本在清单中的条目（用于知道 url）。
    public static async Task<ManifestEntry?> FindAsync(string id, CancellationToken ct = default){
        var list = await FetchAsync(ct);
        return list.FirstOrDefault(v => v.Id == id);
    }
}
