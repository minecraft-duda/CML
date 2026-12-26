using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CML.Core.Net;

namespace CML.Wpf.Pages;

// 玩家头颅：从 Mojang 官方 sessionserver 取皮肤，等距渲染 3D 头颅（顶面 + 正面 + 右侧面 + 帽子层，带明暗）。
public static class PlayerAvatar{
    public static async Task<BitmapSource?> GetAsync(string uuid32, CancellationToken ct = default){
        try{
            var text = await HttpUtil.GetStringAsync(
                $"https://sessionserver.mojang.com/session/minecraft/profile/{uuid32}", ct);
            if(JsonNode.Parse(text) is not JsonObject profile) return null;
            var raw = (profile["properties"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(p => p["name"]?.GetValue<string>() == "textures")?["value"]?.GetValue<string>();
            if(raw is null) return null;
            var tex = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(raw))) as JsonObject;
            var skinUrl = tex?["textures"]?["SKIN"]?["url"]?.GetValue<string>();
            if(skinUrl is null) return null;

            var png = await(await HttpUtil.GetAsync(skinUrl, ct)).Content.ReadAsByteArrayAsync();
            var skin = new BitmapImage();
            using var ms = new MemoryStream(png);
            skin.BeginInit();
            skin.CacheOption = BitmapCacheOption.OnLoad;
            skin.StreamSource = ms;
            skin.EndInit();
            skin.Freeze();
            return RenderHead(skin);
        }
        catch{ return null; }
    }

    // 30° 等距头颅（Crafatar 视角）：顶面菱形在上，正面偏左、右侧面在右，前右棱竖直居中。
    // 轴投影：+x（头左→右）=(ck,sk)，+z（前→后）=(ck,-sk)，+y（上→下）=(0,k)；k=单面像素缩放。
    static BitmapSource RenderHead(BitmapSource skin){
        var scale = Math.Max(1, skin.PixelWidth / 64);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor); // 像素风锐利
        const int out0 = 512;                    // 输出分辨率（显示与导出共用）
        double k = out0 / 16.0, c = 0.8660254, ck = c * k, sk = 0.5 * k;
        var offFL = new Point((out0 - ck * 16) / 2, sk * 8);   // 前左上角（顶面/正面共享）
        var offBR = new Point((out0 - ck * 16) / 2 + ck * 16, sk * 8); // 后右上角（右侧面贴图 u=0 处）
        using(var dc = visual.RenderOpen()){
            DrawFace(dc, skin, scale, 8, 0, offFL, ck, sk, ck, -sk, 0, 40, 0);      // 顶面（最亮）
            DrawFace(dc, skin, scale, 8, 8, offFL, ck, sk, 0, k, 0.18, 40, 8);      // 脸（正面）
            DrawFace(dc, skin, scale, 0, 8, offBR, -ck, sk, 0, k, 0.36, 32, 8);     // 右脸颊（最暗）
        }
        var bmp = new RenderTargetBitmap(out0, out0, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    // 画一个面：底面贴图 → 压暗遮罩 → 帽子层（先暗后叠帽，帽子透明处露出压暗底面，不产生黑块）。
    static void DrawFace(DrawingContext dc, BitmapSource skin, int scale,
        int sx, int sy, Point off, double m11, double m12, double m21, double m22,
        double shade, int hx, int hy){
        dc.PushTransform(new MatrixTransform(m11, m12, m21, m22, off.X, off.Y));
        dc.DrawImage(new CroppedBitmap(skin, new Int32Rect(sx * scale, sy * scale, 8 * scale, 8 * scale)),
            new Rect(0, 0, 8, 8));
        if(shade > 0)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(255 * shade), 0, 0, 0)),
                null, new Rect(0, 0, 8, 8));
        dc.DrawImage(new CroppedBitmap(skin, new Int32Rect(hx * scale, hy * scale, 8 * scale, 8 * scale)),
            new Rect(0, 0, 8, 8));
        dc.Pop();
    }
}
