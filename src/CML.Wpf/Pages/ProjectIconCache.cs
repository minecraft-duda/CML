using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CML.Wpf.Pages;

// Modrinth 项目图标加载缓存：异步下载解码，失败回退同名 png，仍失败则显示占位图形。
public static class ProjectIconCache{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();

    // 取图标；无图标或解码失败返回 null。
    public static async Task<ImageSource?> GetAsync(string url){
        if(string.IsNullOrEmpty(url)) return null;
        if(Cache.TryGetValue(url, out var cached)) return cached;
        var icon = await LoadAsync(url);
        // 系统 WIC 缺 webp 解码器时尝试同名 png（部分图标存在两种格式）
        if(icon is null && url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            icon = await LoadAsync(url[..^5] + ".png");
        Cache[url] = icon;
        return icon;
    }

    private static async Task<ImageSource?> LoadAsync(string url){
        try{
            var bytes = await Http.GetByteArrayAsync(url);
            using var ms = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            ImageSource result = frame;
            if(frame.PixelWidth > 96){
                var scaled = new TransformedBitmap(frame,
                    new ScaleTransform(96.0 / frame.PixelWidth, 96.0 / frame.PixelWidth));
                scaled.Freeze();
                result = scaled;
            }
            return result;
        }
        catch{
            return null;
        }
    }
}
