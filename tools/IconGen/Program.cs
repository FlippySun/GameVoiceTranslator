using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// 由主 logo 图生成应用图标：裁掉圆角外的白底（做成透明圆角），按各尺寸做面积平均缩小。
// 32px 及以下多裁掉一圈底色，让图形在任务栏、托盘里大一些。
// 输出多尺寸 app.ico（PNG 压缩条目）和 256px 预览 app.png。
// 用法（在仓库根目录）：IconGen [源图] [输出目录]，默认 design/logo/main.png → src/GVT.App/Assets

internal static class Program
{
    private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

    // 以下按 2048px 源图计，换别的尺寸时按比例换算。
    private const double SourceCorner = 270; // 源图自带圆角方块的半径
    private const double EdgeTrim = 3;       // 往里收几个像素，避免圆角露白边
    private const double SmallCrop = 200;    // 小尺寸四周裁掉的底色（图形四周原本留白 334）

    // 16/20/24px 缩小后三根声波条会糊成一团，改为抹掉原来的、按像素对齐重画。
    private static readonly Dictionary<int, (int X, int Y, int W, int H)[]> HintedBars = new()
    {
        [16] = [(5, 6, 1, 4), (7, 4, 2, 8), (10, 6, 1, 4)],
        [20] = [(6, 8, 2, 4), (9, 5, 2, 10), (12, 8, 2, 4)],
        [24] = [(8, 9, 2, 6), (11, 6, 2, 12), (14, 9, 2, 6)],
    };

    [STAThread]
    private static int Main(string[] args)
    {
        var source = args.Length > 0 ? args[0] : Path.Combine("design", "logo", "main.png");
        var dir = args.Length > 1 ? args[1] : Path.Combine("src", "GVT.App", "Assets");
        Directory.CreateDirectory(dir);

        var frame = BitmapDecoder.Create(new Uri(Path.GetFullPath(source)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth;
        if (bgra.PixelHeight != width) throw new InvalidOperationException("源图必须是正方形");
        var pixels = new byte[width * width * 4];
        bgra.CopyPixels(pixels, width * 4, 0);

        var pngs = Sizes.Select(s => (Size: s, Png: Render(pixels, width, s))).ToList();
        File.WriteAllBytes(Path.Combine(dir, "app.png"), pngs.Last().Png);
        WriteIco(Path.Combine(dir, "app.ico"), pngs);
        Console.WriteLine($"已生成 {Path.GetFullPath(Path.Combine(dir, "app.ico"))}（{string.Join(",", Sizes)}）");
        return 0;
    }

    private static byte[] Render(byte[] src, int width, int size)
    {
        double k = width / 2048.0;
        bool small = size <= 32;
        double crop = (small ? SmallCrop : EdgeTrim) * k;
        double side = width - 2 * crop;
        double radius = small ? side * 0.18 : (SourceCorner * k);
        double step = side / size;
        var dst = new byte[size * size * 4];
        HintedBars.TryGetValue(size, out var bars);
        // 原声波条所在区域，以及用来盖住它的底色取样点（弧线内的空白处）
        var barArea = (Left: 770 * k, Top: 730 * k, Right: 1278 * k, Bottom: 1318 * k);
        int fill = ((int)(560 * k) * width + width / 2) * 4;

        for (int oy = 0; oy < size; oy++)
        {
            double y0 = crop + oy * step, y1 = y0 + step;
            for (int ox = 0; ox < size; ox++)
            {
                double x0 = crop + ox * step, x1 = x0 + step;
                double all = 0, inside = 0, b = 0, g = 0, r = 0;
                for (int y = (int)y0; y < y1 && y < width; y++)
                {
                    double wy = Math.Min(y + 1, y1) - Math.Max(y, y0);
                    for (int x = (int)x0; x < x1 && x < width; x++)
                    {
                        double w = wy * (Math.Min(x + 1, x1) - Math.Max(x, x0));
                        all += w;
                        if (!InRoundedSquare(x + 0.5 - crop, y + 0.5 - crop, side, radius)) continue;
                        int i = bars != null && x >= barArea.Left && x < barArea.Right && y >= barArea.Top && y < barArea.Bottom
                            ? fill
                            : (y * width + x) * 4;
                        inside += w;
                        b += src[i] * w;
                        g += src[i + 1] * w;
                        r += src[i + 2] * w;
                    }
                }
                if (inside <= 0) continue;
                int o = (oy * size + ox) * 4;
                dst[o] = (byte)Math.Round(b / inside);
                dst[o + 1] = (byte)Math.Round(g / inside);
                dst[o + 2] = (byte)Math.Round(r / inside);
                dst[o + 3] = (byte)Math.Round(255 * inside / all);
            }
        }

        foreach (var (bx, by, bw, bh) in bars ?? [])
            for (int y = by; y < by + bh; y++)
                for (int x = bx; x < bx + bw; x++)
                    dst.AsSpan((y * size + x) * 4, 4).Fill(255);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, dst, size * 4)));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static bool InRoundedSquare(double x, double y, double side, double radius)
    {
        if (x < 0 || y < 0 || x > side || y > side) return false;
        double dx = Math.Max(Math.Max(radius - x, x - (side - radius)), 0);
        double dy = Math.Max(Math.Max(radius - y, y - (side - radius)), 0);
        return dx * dx + dy * dy <= radius * radius;
    }

    private static void WriteIco(string path, List<(int Size, byte[] Png)> images)
    {
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) w.Write(png);
    }
}
