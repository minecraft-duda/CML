using System.Windows;
using System.Windows.Media;

namespace CML.Wpf.Theme;

// ============================================================================
//  背景主题预设（「背景选择」的数据源）
//  每种主题 = 深色窗口底色 + 4 个极光光斑（径向渐变，与 Theme.xaml 的默认结构一致）。
//  玻璃体系本身（白色低透明卡片、文字、青靛主色）保持不变，只换底色与光斑色相，
//  因此任何预设下文字可读性与控件层次都不会被破坏。
//  默认预设 aurora 与 Theme.xaml 中的静态资源取值一致。
// ============================================================================
public static class BackgroundThemes{

    // 一套背景主题。Blobs 依次对应 BlobCyan / BlobBlue / BlobTeal / BlobViolet 四个光斑。
    public sealed record Theme(
        string Key,
        string Name,
        Color Base,
        (Color Color, byte A0, byte A05)[] Blobs)
    {
        // 构造第 index 个光斑的径向渐变（中心 alpha=A0，中段 A05，边缘淡出到 0）。
        public RadialGradientBrush BlobBrush(int index)
        {
            var (color, a0, a05) = Blobs[index];
            return new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(a0, color.R, color.G, color.B), 0),
                    new GradientStop(Color.FromArgb(a05, color.R, color.G, color.B), 0.5),
                    new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1),
                },
            };
        }
    }

    public static readonly Theme[] All =
    {
        // ── 极光青（默认）────────────────────────────────────────────
        new("aurora", "极光青", Color.FromRgb(0x0A, 0x0E, 0x1A), new[]
        {
            (Color.FromRgb(0x22, 0xD3, 0xEE), (byte)0x70, (byte)0x38),
            (Color.FromRgb(0x63, 0x66, 0xF1), (byte)0x66, (byte)0x33),
            (Color.FromRgb(0x2D, 0xD4, 0xBF), (byte)0x55, (byte)0x2A),
            (Color.FromRgb(0xA7, 0x8B, 0xFA), (byte)0x5A, (byte)0x2A),
        }),

        // ── 樱粉夜色 ─────────────────────────────────────────────────
        new("sakura", "樱粉夜色", Color.FromRgb(0x17, 0x0D, 0x16), new[]
        {
            (Color.FromRgb(0xEC, 0x48, 0x99), (byte)0x5E, (byte)0x2E),
            (Color.FromRgb(0xA7, 0x8B, 0xFA), (byte)0x54, (byte)0x2A),
            (Color.FromRgb(0xFB, 0x71, 0x85), (byte)0x5C, (byte)0x2E),
            (Color.FromRgb(0xFD, 0xBA, 0x74), (byte)0x46, (byte)0x24),
        }),

        // ── 薄荷深林 ─────────────────────────────────────────────────
        new("mint", "薄荷深林", Color.FromRgb(0x08, 0x14, 0x0F), new[]
        {
            (Color.FromRgb(0x34, 0xD3, 0x99), (byte)0x56, (byte)0x2C),
            (Color.FromRgb(0x2D, 0xD4, 0xBF), (byte)0x5C, (byte)0x2E),
            (Color.FromRgb(0x38, 0xBD, 0xF8), (byte)0x54, (byte)0x2A),
            (Color.FromRgb(0x6E, 0xE7, 0xB7), (byte)0x46, (byte)0x24),
        }),

        // ── 紫夜微光 ─────────────────────────────────────────────────
        new("violet", "紫夜微光", Color.FromRgb(0x0F, 0x0B, 0x1B), new[]
        {
            (Color.FromRgb(0x8B, 0x5C, 0xF6), (byte)0x5E, (byte)0x2E),
            (Color.FromRgb(0x63, 0x66, 0xF1), (byte)0x54, (byte)0x2A),
            (Color.FromRgb(0xA7, 0x8B, 0xFA), (byte)0x5C, (byte)0x2E),
            (Color.FromRgb(0xE8, 0x79, 0xF9), (byte)0x4A, (byte)0x26),
        }),

        // ── 落日熔金 ─────────────────────────────────────────────────
        new("sunset", "落日熔金", Color.FromRgb(0x15, 0x0E, 0x0A), new[]
        {
            (Color.FromRgb(0xFB, 0x92, 0x3C), (byte)0x5E, (byte)0x2E),
            (Color.FromRgb(0xFB, 0x71, 0x85), (byte)0x56, (byte)0x2C),
            (Color.FromRgb(0xF4, 0x72, 0xB6), (byte)0x4C, (byte)0x26),
            (Color.FromRgb(0xFB, 0xBF, 0x24), (byte)0x42, (byte)0x22),
        }),
    };

    public static Theme Find(string key) =>
        All.FirstOrDefault(t => t.Key == key) ?? All[0];

    // 设置页色卡用的预览刷：底色打底，4 个光斑色沿对角叠上去，示意该主题的极光氛围。
    public static LinearGradientBrush PreviewBrush(Theme theme)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop(theme.Base, 0));
        for(var i = 0; i < theme.Blobs.Length; i++){
            var (color, a0, _) = theme.Blobs[i];
            brush.GradientStops.Add(new GradientStop(
                Color.FromArgb((byte)(a0 + 0x30 > 0xFF ? 0xFF : a0 + 0x30), color.R, color.G, color.B),
                (i + 1) / (theme.Blobs.Length + 1.0)));
        }
        brush.GradientStops.Add(new GradientStop(theme.Base, 1));
        return brush;
    }
}
