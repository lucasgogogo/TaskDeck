using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;

namespace TaskDeck;

// 工卡上的名字和头像（REQ-06）。引导页、右键菜单、命令行都走这里，规则只有一份。
static class Identity
{
    public const int MaxNameLength = 20;   // 按看到的字数算（一个表情算一个）
    public const int MaxAvatarSide = 512;

    // 苹果版没设名字时用系统里的“全名”（NSFullUserName）。Windows 对应的是账户的显示名
    // （微软账户、域账户的全名）；取不到再用登录名。
    static string? displayName;
    public static string DefaultName => displayName ??= ReadDisplayName() ?? Environment.UserName;

    [System.Runtime.InteropServices.DllImport("secur32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern bool GetUserNameEx(int format, System.Text.StringBuilder name, ref uint size);

    static string? ReadDisplayName()
    {
        try
        {
            uint size = 256;
            var sb = new System.Text.StringBuilder((int)size);
            if (GetUserNameEx(3 /* NameDisplay */, sb, ref size) && sb.ToString().Trim() is { Length: > 0 } s) return s;
        }
        catch { }
        return null;   // 没有显示名的本机账户：用登录名
    }

    public static string CurrentName(Config config) => string.IsNullOrWhiteSpace(config.OperatorName) ? DefaultName : config.OperatorName!;

    // 去掉首尾空格和换行，最长 20 个字；空着就恢复成电脑登录名（设置里不记名字）。
    public static void SetName(Config config, string? name)
    {
        var text = string.Join(" ", (name ?? "").Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (new StringInfo(text).LengthInTextElements > MaxNameLength) text = new StringInfo(text).SubstringByTextElements(0, MaxNameLength).TrimEnd();
        var old = config.OperatorName;
        config.OperatorName = text.Length == 0 ? null : text;
        try { config.Save(); }
        catch { config.OperatorName = old; throw; }   // 存不进去就当没改，屏幕上也不显示新名字
    }

    // 头像：复制一份到数据文件夹的 avatar.png（缩到最长边 512，按照片里记的方向转正）。原图挪走或删掉都不影响。
    // 不是图片就返回原因，原来的设置不变。
    public static string? SetAvatar(Config config, string file)
    {
        Bitmap picture;
        try { picture = Load(file); }
        // GDI+ 打不开的文件会报 OutOfMemoryException 或 ArgumentException，一律当成“不是图片”。
        catch (InvalidDataException ex) when (ex.Message.StartsWith("图片")) { return ex.Message + "，换一张小一点的"; }
        catch (Exception) { return "这个文件不是能打开的图片（支持 png、jpg、bmp、gif）"; }
        using (picture)
        {
            // 每次存成一个新文件名，设置存好以后再删旧的：设置存不进去时，旧头像和旧设置都原样不动。
            var old = config.AvatarPath;
            var target = Path.Combine(Paths.SupportDir, $"avatar-{DateTime.UtcNow:yyyyMMddHHmmssfff}.png");
            try
            {
                Directory.CreateDirectory(Paths.SupportDir);
                picture.Save(target, ImageFormat.Png);
                config.AvatarPath = target;
                config.Save();
            }
            catch (Exception ex)
            {
                config.AvatarPath = old;
                try { File.Delete(target); } catch { }
                return "头像存不进去：" + ex.Message;
            }
            DeleteOwnAvatar(old);
        }
        return null;
    }

    // 恢复成没有头像（显示名字的第一个字）。
    public static void ClearAvatar(Config config)
    {
        var old = config.AvatarPath;
        config.AvatarPath = null;
        try { config.Save(); }
        catch { config.AvatarPath = old; throw; }
        DeleteOwnAvatar(old);
    }

    // 只删程序自己在数据文件夹里存的头像，不删用户别处的文件（比如苹果版设置里指向的原图）。
    static void DeleteOwnAvatar(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var full = Path.GetFullPath(path);
            if (Path.GetDirectoryName(full)!.Equals(Path.GetFullPath(Paths.SupportDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).StartsWith("avatar", StringComparison.OrdinalIgnoreCase))
                File.Delete(full);
        }
        catch { }
    }

    public const long MaxSourceBytes = 40 * 1024 * 1024;
    public const long MaxSourcePixels = 120_000_000;

    // 读图：先整个读进内存（不锁住原文件），动图取第一帧，按 EXIF 方向转正，再缩小。
    // 超过 40MB 或 1.2 亿像素的图不读，免得卡住或吃光内存。GDI+ 能打开的格式都接受（对话框里只列常见的几种）。
    public static Bitmap Load(string file)
    {
        if (new FileInfo(file).Length > MaxSourceBytes) throw new InvalidDataException("图片太大");
        var bytes = File.ReadAllBytes(file);
        using var stream = new MemoryStream(bytes);
        using var image = Image.FromStream(stream, false, false);   // 先只读图片头，看尺寸
        if ((long)image.Width * image.Height > MaxSourcePixels) throw new InvalidDataException("图片像素太多");
        RotateFlipType flip = RotateFlipType.RotateNoneFlipNone;
        if (image.PropertyIdList.Contains(0x0112))
        {
            var value = image.GetPropertyItem(0x0112)?.Value;
            flip = value is { Length: > 0 } ? value[0] switch
            {
                2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.Rotate180FlipX,
                5 => RotateFlipType.Rotate90FlipX, 6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone,
            } : flip;
        }
        double scale = Math.Min(1.0, (double)MaxAvatarSide / Math.Max(image.Width, image.Height));
        int w = Math.Max(1, (int)Math.Round(image.Width * scale)), h = Math.Max(1, (int)Math.Round(image.Height * scale));
        var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(result))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(image, 0, 0, w, h);
        }
        result.RotateFlip(flip);
        return result;
    }
}
