using System.Globalization;

namespace CML.Core.News;

// Minecraft 官网新闻条目（来自官方启动器内容源 launchercontent.mojang.com，链接指向 minecraft.net）。
public sealed record NewsItem(
    string Id,
    string Title,
    string Category,
    string DateText,
    DateTime Date,
    string Text,
    string ImageUrl,
    string Link)
{
    // 中文分类标签（官方 feed 里是英文分类名）
    public string CategoryLabel => Category switch
    {
        "Minecraft: Java Edition" => "Java 版",
        "Minecraft for Windows" => "基岩版",
        var c when c.StartsWith("Minecraft Dungeons", StringComparison.Ordinal) => "地下城",
        _ => "官方动态",
    };

    // 是否为 Java 版新闻（用于资讯页筛选）
    public bool IsJava => Category == "Minecraft: Java Edition";
}

// Minecraft 官网新闻抓取 + 本地缓存：优先网络，失败回退缓存，保证离线也能看到上次内容。
public static class MinecraftNews{
    private const string FeedUrl = "https://launchercontent.mojang.com/v2/news.json";
    private const string ImageBase = "https://launchercontent.mojang.com";

    private static readonly object Lock = new();
    private static List<NewsItem>? _cache;
    private static DateTimeOffset _cacheTime;

    private static string CacheFile => Path.Combine(CmlPaths.DataDir, "cache", "news.json");

    // 取新闻列表：force=false 时 20 分钟内复用内存结果；网络失败回退本地缓存。
    public static async Task<List<NewsItem>> FetchAsync(bool force = false, CancellationToken ct = default){
        lock(Lock){
            if(!force && _cache is { Count: > 0 } && DateTimeOffset.UtcNow - _cacheTime < TimeSpan.FromMinutes(20))
                return _cache;
        }

        string? raw = null;
        try{
            raw = await HttpUtil.GetStringAsync(FeedUrl, ct);
            SaveRaw(raw);
        }
        catch(Exception ex){
            CMLLog.Warn($"Minecraft 新闻获取失败：{ex.Message}");
            raw ??= LoadRaw();
        }
        if(raw is null) throw new IOException("无法获取 Minecraft 新闻，请检查网络");

        var list = Parse(raw);
        if(list.Count == 0) throw new IOException("Minecraft 新闻内容为空");
        lock(Lock){
            _cache = list;
            _cacheTime = DateTimeOffset.UtcNow;
        }
        return list;
    }

    // 把新闻里的相对图片地址补全为可下载的完整地址。
    public static string ResolveImageUrl(string url)
        => string.IsNullOrEmpty(url) || url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? url
            : ImageBase + (url.StartsWith('/') ? url : "/" + url);

    private static List<NewsItem> Parse(string raw){
        var list = new List<NewsItem>();
        try{
            var entries = (JsonNode.Parse(raw) as JsonObject)?["entries"] as JsonArray;
            if(entries is null) return list;
            foreach(var node in entries.OfType<JsonObject>()){
                var title = Str(node, "title");
                var link = Str(node, "readMoreLink");
                if(title.Length == 0 || link.Length == 0) continue;
                var dateText = Str(node, "date");
                var date = DateTime.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var d) ? d : DateTime.MinValue;
                var img = (node["newsPageImage"] as JsonObject) is { } imgObj ? Str(imgObj, "url") : "";
                list.Add(new NewsItem(
                    Str(node, "id"),
                    title,
                    Str(node, "category"),
                    dateText,
                    date,
                    Str(node, "text").Trim(),
                    ResolveImageUrl(img),
                    link));
            }
        }
        catch(Exception ex){
            CMLLog.Warn($"Minecraft 新闻解析失败：{ex.Message}");
        }
        return list;
    }

    private static string Str(JsonObject obj, string key)
        => obj[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static void SaveRaw(string raw){
        try{
            var file = CacheFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, raw);
        }
        catch{
            // 缓存写入失败不影响本次展示
        }
    }

    private static string? LoadRaw(){
        try{
            return File.Exists(CacheFile) ? File.ReadAllText(CacheFile) : null;
        }
        catch{
            return null;
        }
    }
}
