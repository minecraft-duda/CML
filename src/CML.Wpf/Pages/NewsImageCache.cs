using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CML.Wpf.Pages;

// 新闻配图缓存：先查内存，再查本地磁盘缓存（%APPDATA%\CML\cache\news-img），最后走网络下载。
public static class NewsImageCache{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();

    private static string ImageDir => Path.Combine(CmlPaths.DataDir, "cache", "news-img");

    // 取图片（按宽度解码，避免大图占内存）；失败返回 null。
    public static async Task<ImageSource?> GetAsync(string url, int decodeWidth = 480){
        if(string.IsNullOrEmpty(url)) return null;
        var key = $"{url}|{decodeWidth}";
        if(Cache.TryGetValue(key, out var cached)) return cached;
        var img = await LoadAsync(url, decodeWidth);
        Cache[key] = img;
        return img;
    }

    private static async Task<ImageSource?> LoadAsync(string url, int decodeWidth){
        try{
            byte[]? bytes = null;
            var file = Path.Combine(ImageDir, Hash(url) + ".img");
            if(File.Exists(file)){
                try { bytes = await File.ReadAllBytesAsync(file); }
                catch { bytes = null; }
            }
            if(bytes is null || bytes.Length == 0){
                bytes = await Http.GetByteArrayAsync(url);
                try{
                    Directory.CreateDirectory(ImageDir);
                    await File.WriteAllBytesAsync(file, bytes);
                }
                catch{
                    // 缓存写失败不影响显示
                }
            }
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch{
            return null;
        }
    }

    private static string Hash(string text){
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
