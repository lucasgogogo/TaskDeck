using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TaskDeck;

// 毛玻璃：把工卡背后那一块桌面壁纸取出来、模糊、压暗，画在工卡窗口最底下。
// 为什么不用系统毛玻璃：Windows 11 的系统背景和 Acrylic 都不认窗口的异形裁剪，卡片四角会露出一块矩形（2026-11-22 实测）。
// 工卡平时贴在桌面上，背后就是壁纸，所以效果和真毛玻璃一样；钉住后浮在别的窗口上面时，透出来的仍是壁纸（不是后面的窗口）。
static class Frost
{
    const int SPI_GETDESKWALLPAPER = 0x0073;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool SystemParametersInfo(int action, int param, System.Text.StringBuilder value, int winIni);

    // 当前壁纸文件；TASKDECK_WALLPAPER 可以指定一张图（测试用）。没有壁纸时返回 null，用纯色背景。
    public static string? WallpaperPath()
    {
        var custom = Environment.GetEnvironmentVariable("TASKDECK_WALLPAPER");
        if (!string.IsNullOrWhiteSpace(custom)) return File.Exists(custom) ? custom : null;
        var sb = new System.Text.StringBuilder(520);
        if (SystemParametersInfo(SPI_GETDESKWALLPAPER, sb.Capacity, sb, 0) && File.Exists(sb.ToString())) return sb.ToString();
        return null;
    }

    public static Color DesktopColor()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            var parts = ((key?.GetValue("Background") as string) ?? "0 0 0").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
            return Color.FromArgb(parts[0], parts[1], parts[2]);
        }
        catch { return Color.Black; }
    }

    // 生成 deckRect（屏幕像素）背后那一块的毛玻璃图。壁纸按“填充”方式铺满所在的屏幕（Windows 默认的铺法）。
    // 壁纸只读一次，缩小到屏幕的 1/4 存着。拖动结束时直接从这份小图里取，不再读大图（4K/8K 壁纸读一次要几百毫秒）。
    static Bitmap? cachedImage;
    static string cachedKey = "";

    static Image? Wallpaper(string path, Rectangle monitor, bool reload)
    {
        string key;
        try { key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{monitor.Size}"; }
        catch { return null; }
        if (!reload && cachedImage != null && key == cachedKey) return cachedImage;
        if (reload || key != cachedKey)
        {
            cachedImage?.Dispose(); cachedImage = null; cachedKey = "";
            using var full = Image.FromFile(path);
            double scale = Math.Min(1, Math.Max(monitor.Width / 4.0 / full.Width, monitor.Height / 4.0 / full.Height));
            var small = new Bitmap(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale)), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(full, 0, 0, small.Width, small.Height); }
            cachedImage = small; cachedKey = key;
        }
        return cachedImage;
    }

    // reload：重新读壁纸文件（启动、换壁纸、换屏幕时）；否则用缓存。
    // tint：模糊后压的那层颜色（跟着皮肤）。shape：毛玻璃只垫这一块（工卡窗口内的像素坐标）；这块以外画没模糊的壁纸，
    // 这样站在卡外面的图（Loopy）边上半透明的像素后面就是壁纸本身，贴在桌面上时看不出窗口的边。
    public static Bitmap Render(Rectangle deckRect, Rectangle monitor, string? wallpaper, Color desktop, bool reload, Color tint, GraphicsPath? shape)
    {
        var result = new Bitmap(Math.Max(1, deckRect.Width), Math.Max(1, deckRect.Height), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.Clear(desktop);
        if (wallpaper != null)
        {
            try
            {
                var image = Wallpaper(wallpaper, monitor, reload);
                if (image == null) throw new FileNotFoundException(wallpaper);
                // 先缩到 1/8 再模糊，最后放大回来：又快又柔和。
                const int down = 8;
                int sw = Math.Max(1, deckRect.Width / down), sh = Math.Max(1, deckRect.Height / down);
                double scale = Math.Max((double)monitor.Width / image.Width, (double)monitor.Height / image.Height);
                double drawW = image.Width * scale, drawH = image.Height * scale;
                double ox = monitor.X + (monitor.Width - drawW) / 2, oy = monitor.Y + (monitor.Height - drawH) / 2;
                using var small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
                using (var sg = Graphics.FromImage(small))
                {
                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    // 壁纸铺在屏幕上的位置，换算到这块小图里。
                    sg.DrawImage(image, new RectangleF((float)((ox - deckRect.X) / down), (float)((oy - deckRect.Y) / down), (float)(drawW / down), (float)(drawH / down)));
                }
                if (shape != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(image, new RectangleF((float)(ox - deckRect.X), (float)(oy - deckRect.Y), (float)drawW, (float)drawH));
                    g.SetClip(shape);
                }
                BoxBlur(small, 3); BoxBlur(small, 3); BoxBlur(small, 3);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(small, new Rectangle(0, 0, deckRect.Width, deckRect.Height));
            }
            catch { }
        }
        if (shape != null) g.SetClip(shape);
        // 压一层颜色：深色皮肤压暗，接近苹果版深色 HUD 毛玻璃；浅色皮肤压白或粉。
        using var shade = new SolidBrush(tint);
        g.FillRectangle(shade, 0, 0, result.Width, result.Height);
        return result;
    }

    // 毛玻璃最上面压的那层暗色。离屏出图用同一个颜色。
    public static readonly Color Shade = Color.FromArgb(96, 18, 18, 20);

    // 整张图模糊：先缩小 down 倍，模糊三遍，再放大回原尺寸（和 Render 里的做法一样）。离屏出图用。
    public static Bitmap Blur(Image source, int down)
    {
        int sw = Math.Max(1, source.Width / down), sh = Math.Max(1, source.Height / down);
        using var small = new Bitmap(sw, sh, PixelFormat.Format32bppArgb);
        // 边上按镜像取样，免得缩小时把图外的透明色混进边缘，模糊后四周发虚一圈。
        using (var sg = Graphics.FromImage(small))
        using (var wrap = new ImageAttributes())
        {
            wrap.SetWrapMode(WrapMode.TileFlipXY);
            sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
            sg.DrawImage(source, new Rectangle(0, 0, sw, sh), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, wrap);
        }
        BoxBlur(small, 3); BoxBlur(small, 3); BoxBlur(small, 3);
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(small, new Rectangle(0, 0, result.Width, result.Height));
        return result;
    }

    static void BoxBlur(Bitmap bitmap, int radius)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        int w = bitmap.Width, h = bitmap.Height, stride = data.Stride;
        var src = new byte[stride * h];
        Marshal.Copy(data.Scan0, src, 0, src.Length);
        var tmp = new byte[src.Length];
        Pass(src, tmp, w, h, stride, radius, true);
        Pass(tmp, src, w, h, stride, radius, false);
        Marshal.Copy(src, 0, data.Scan0, src.Length);
        bitmap.UnlockBits(data);
    }

    static void Pass(byte[] from, byte[] to, int w, int h, int stride, int r, bool horizontal)
    {
        int lines = horizontal ? h : w, len = horizontal ? w : h;
        for (int line = 0; line < lines; line++)
        {
            for (int i = 0; i < len; i++)
            {
                int b = 0, gr = 0, rd = 0, a = 0, n = 0;
                for (int k = -r; k <= r; k++)
                {
                    int j = Math.Clamp(i + k, 0, len - 1);
                    int idx = horizontal ? line * stride + j * 4 : j * stride + line * 4;
                    b += from[idx]; gr += from[idx + 1]; rd += from[idx + 2]; a += from[idx + 3]; n++;
                }
                int o = horizontal ? line * stride + i * 4 : i * stride + line * 4;
                to[o] = (byte)(b / n); to[o + 1] = (byte)(gr / n); to[o + 2] = (byte)(rd / n); to[o + 3] = (byte)(a / n);
            }
        }
    }
}
