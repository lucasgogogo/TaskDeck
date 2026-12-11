using System.Drawing.Drawing2D;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 工卡长什么样由 deck-design.json 决定（和苹果版同一份文件）。这里用来裁窗口、定位挂孔；网页层（deck.js）用来排版和画线。
// 多边形写成 [[x, y, r], ...]：单位是点，原点在左上角，顺时针列出顶点，r 是圆角半径（0 是尖角）。
sealed class DeckDesign
{
    public string Json = "{}";
    public string Name = "内置备用外形";
    public double Width = 280, Height = 486;
    public List<double[]> Outline = new() { new[] { 0d, 0, 24 }, new[] { 280d, 0, 24 }, new[] { 280d, 486, 24 }, new[] { 0d, 486, 24 } };
    public List<double[]> Slot = new();
    public List<string> Problems = new();
    public string Skin = "eva";
    public string Layer = "eva";             // 网页层：eva 用 deck.js 自己画；soft 再叠一层 deck-soft.js（苹果风、Loopy）
    public double BoardTuck, BoardInset;     // 伸出板的上沿往工卡背后塞多少点；左右各比工卡窄多少点
    public string BoardCss = "";             // 自己做的皮肤给伸出板加的样式
    public bool FrostLight;                  // 毛玻璃用浅色还是深色
    public List<double[]> FrostShape = new();// 毛玻璃只垫这一块（Loopy 站在卡外面，那一块不垫）；空着就是整个外轮廓
    public double[]? FrostTint;              // 盖在模糊壁纸上的颜色 [r,g,b,a]；设计文件没写时用 Frost.Shade
    public double[] PinColor = { 1, 0.48, 0.1 };
    public bool PinRound;                    // 钉子画成圆图钉（否则是六角螺栓）
    public double[]? Star;                   // 站在卡外面的那张图的位置 [x,y,w,h]（点）
    public List<string> Images = new();      // 皮肤用到的图（文件路径或 data: 地址），裁窗口时用来算卡外面那张图的轮廓

    // 皮肤清单（和苹果版同一份）。eva 是 deck-design.json；其余在 web\skins\ 里各有一份设计文件。
    public static readonly (string Id, string Name, string Note)[] Skins =
    {
        ("apple", "苹果风", "浅色毛玻璃，像系统自带的小组件"),
        ("eva", "EVA", "黑橙指挥所风格"),
        ("loopy", "Loopy", "粉色，原版 Loopy 站在卡的右上角"),
    };
    public const string DefaultSkin = "apple";

    // 自己做的皮肤：放在数据文件夹的 skins\ 里，一个皮肤一个 .json（文件名就是皮肤的 id）。
    public static string UserSkinsDir => Path.Combine(Paths.SupportDir, "skins");

    public static List<(string Id, string Name, string Note)> UserSkins()
    {
        var list = new List<(string, string, string)>();
        try
        {
            if (!Directory.Exists(UserSkinsDir)) return list;
            foreach (var file in Directory.GetFiles(UserSkinsDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (Skins.Any(s => s.Id == id)) continue;
                try { if (JsonNode.Parse(File.ReadAllText(file)) is JsonObject o) list.Add((id, (string?)o["name"] ?? id, "自己做的")); } catch { }
            }
        }
        catch { }
        return list;
    }

    public static List<(string Id, string Name, string Note)> AllSkins() => Skins.Concat(UserSkins()).ToList();

    // 这个皮肤是哪一种样子（eva / apple / loopy）：自带的就是它自己；自己做的看它写的 base。设置框跟着它换样子。
    public static string Look(string? id)
    {
        if (id != null && Skins.Any(s => s.Id == id)) return id;
        try
        {
            if (id != null && JsonNode.Parse(File.ReadAllText(Path.Combine(UserSkinsDir, id + ".json"))) is JsonObject o
                && (string?)o["base"] is string b && Skins.Any(s => s.Id == b)) return b;
        }
        catch { }
        return DefaultSkin;
    }

    static string BuiltIn(string id) => id == "eva" ? Path.Combine(Paths.WebDir, "deck-design.json") : Path.Combine(Paths.WebDir, "skins", id + ".json");

    // 皮肤 id → 设计文件。认不出来的 id 用 EVA 那份（和苹果版一样）。
    public static string PathOfSkin(string? skin)
    {
        if (skin != null && skin != "eva" && Skins.Any(s => s.Id == skin)) return BuiltIn(skin);
        if (skin != null && UserSkins().Any(s => s.Id == skin)) return Path.Combine(UserSkinsDir, skin + ".json");
        return BuiltIn("eva");
    }

    // 把“底”和自己写的那几项合起来：最外层逐项覆盖；frost、pin、card、images、board、star 里面再逐项覆盖；css 是底的加上自己的。
    // 图片写的是相对路径（相对这个 .json 所在的文件夹）时，读进来变成内嵌的图，网页层才显示得出来。
    static JsonObject Merged(JsonObject mine, string file)
    {
        if ((string?)mine["base"] is not string baseId || !Skins.Any(s => s.Id == baseId)) return mine;
        JsonObject result;
        try { result = (JsonObject)JsonNode.Parse(File.ReadAllText(BuiltIn(baseId)))!; } catch { return mine; }
        var baseCss = (string?)result["css"] ?? "";
        foreach (var (key, value) in mine.ToList())
        {
            if (key is "base" or "skin" or "layer") continue;
            if (key is "frost" or "pin" or "card" or "images" or "board" or "star" && value is JsonObject part && result[key] is JsonObject theirs)
                foreach (var (k, v) in part.ToList()) theirs[k] = v?.DeepClone();
            else result[key] = value?.DeepClone();
        }
        if ((string?)mine["css"] is string css) result["css"] = baseCss + "\n" + css;
        if (result["images"] is JsonObject images)
            foreach (var (key, value) in images.ToList())
            {
                if (value is not JsonValue jv || !jv.TryGetValue<string>(out var path) || path.StartsWith("data:") || path.StartsWith("skins/")) continue;
                try
                {
                    var full = Path.IsPathRooted(path) ? path : Path.Combine(Path.GetDirectoryName(file)!, path);
                    var bytes = File.ReadAllBytes(full);
                    images[key] = $"data:image/{(path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "png" : "jpeg")};base64,{Convert.ToBase64String(bytes)}";
                }
                catch { }
            }
        return result;
    }

    static double[] Numbers(JsonNode? node)
    {
        var list = new List<double>();
        if (node is JsonArray a) foreach (var n in a) if (n is JsonValue v && v.TryGetValue<double>(out var d)) list.Add(d);
        return list.ToArray();
    }

    static double Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;

    static List<double[]> Points(JsonNode? node)
    {
        var list = new List<double[]>();
        if (node is not JsonArray rows) return list;
        foreach (var row in rows)
        {
            if (row is not JsonArray cells || cells.Count < 2) continue;
            try { list.Add(new[] { (double)cells[0]!, (double)cells[1]!, cells.Count > 2 ? (double)cells[2]! : 0 }); }
            catch { }   // 这一个点写错了就跳过，其余照用
        }
        return list;
    }

    public static DeckDesign Load(string? path)
    {
        var design = new DeckDesign();
        if (path == null || !File.Exists(path)) { design.Problems.Add("没有找到外形设计文件，改用内置备用外形"); return design; }
        JsonObject? obj;
        string text;
        try { text = File.ReadAllText(path); obj = JsonNode.Parse(text) as JsonObject; }
        catch { obj = null; text = ""; }
        if (obj == null) { design.Problems.Add("外形设计文件不是合法的 JSON，改用内置备用外形"); return design; }
        if (obj["base"] != null) obj = Merged(obj, path);
        design.Json = obj.ToJsonString();
        design.Name = (string?)obj["name"] ?? Path.GetFileName(path);
        // 宽高必须是正数；写错（字符串、0、负数）时用默认值并记一条问题，不让程序启动失败。
        design.Width = Positive(obj["width"], design.Width, "width", design.Problems);
        design.Height = Positive(obj["height"], design.Height, "height", design.Problems);
        var outline = Points(obj["outline"]);
        if (outline.Count >= 3) design.Outline = outline;
        else
        {
            design.Problems.Add("outline 少于 3 个点，改用整块圆角矩形");
            design.Outline = new() { new[] { 0d, 0, 24 }, new[] { design.Width, 0, 24 }, new[] { design.Width, design.Height, 24 }, new[] { 0d, design.Height, 24 } };
        }
        design.Slot = Points(obj["slot"]);
        if (design.Slot.Count < 3) { design.Slot = new(); design.Problems.Add("没有 slot（挂孔），“点孔钉住”就没有地方可点"); }
        design.Layer = (string?)obj["layer"] ?? "eva";
        design.Skin = (string?)obj["skin"] ?? "eva";
        design.BoardCss = (string?)obj["boardCss"] ?? "";
        if (obj["board"] is JsonObject board) { design.BoardTuck = Number(board["tuck"]); design.BoardInset = Number(board["inset"]); }
        if (obj["frost"] is JsonObject frost)
        {
            design.FrostLight = (string?)frost["style"] == "light";
            design.FrostShape = Points(frost["shape"]);
            if (design.FrostShape.Count < 3) design.FrostShape = new();
            var tint = Numbers(frost["tint"]);
            if (tint.Length == 4) design.FrostTint = tint;
        }
        if (obj["pin"] is JsonObject pin)
        {
            var color = Numbers(pin["color"]);
            if (color.Length == 3) design.PinColor = color;
            design.PinRound = pin["round"] is JsonValue r && r.TryGetValue<bool>(out var round) && round;
        }
        if (obj["star"] is JsonObject star) design.Star = new[] { Number(star["x"]), Number(star["y"]), Number(star["w"]), Number(star["h"]) };
        if (obj["images"] is JsonObject pics)
            foreach (var (_, v) in pics)
                if (v is JsonValue pv && pv.TryGetValue<string>(out var s) && !design.Images.Contains(s)) design.Images.Add(s);
        var screen = Points((obj["screen"] as JsonObject)?["points"]);
        if (screen.Count < 3) design.Problems.Add("没有 screen.points，屏幕会用默认位置");
        if (obj["cells"] is not JsonObject) design.Problems.Add("没有 cells，底部四格会用默认位置");
        foreach (var (label, polygon) in new[] { ("outline", design.Outline), ("slot", design.Slot), ("screen", screen) })
            foreach (var point in polygon)
                if (point[0] < -0.5 || point[1] < -0.5 || point[0] > design.Width + 0.5 || point[1] > design.Height + 0.5)
                    design.Problems.Add($"{label} 有点落在窗口外面：({point[0]}, {point[1]})，窗口是 {design.Width}×{design.Height}");
        return design;
    }

    // 圆角多边形 → 路径。和 deck.js 的 polyPath、苹果版的 Geometry.path 是同一套算法，窗口裁剪和网页里画的线才对得上。
    // scale：1 点 = 多少像素；(ox, oy)：先减掉的原点（换算成某个小窗口内部的坐标）。
    public static GraphicsPath PathOf(List<double[]> points, double scale, double ox = 0, double oy = 0)
    {
        var path = new GraphicsPath(FillMode.Winding);
        int n = points.Count;
        if (n < 3) return path;
        PointF Map(double x, double y) => new((float)((x - ox) * scale), (float)((y - oy) * scale));
        var corners = new List<(PointF tin, PointF tout, PointF center, double radius, bool arc)>();
        for (int i = 0; i < n; i++)
        {
            var p = points[i]; var a = points[(i + n - 1) % n]; var b = points[(i + 1) % n];
            double v1x = a[0] - p[0], v1y = a[1] - p[1], v2x = b[0] - p[0], v2y = b[1] - p[1];
            double l1 = Math.Sqrt(v1x * v1x + v1y * v1y), l2 = Math.Sqrt(v2x * v2x + v2y * v2y);
            var vertex = Map(p[0], p[1]);
            double radius = p.Length > 2 ? p[2] : 0;
            if (l1 < 1e-6 || l2 < 1e-6 || radius <= 0.01) { corners.Add((vertex, vertex, vertex, 0, false)); continue; }
            v1x /= l1; v1y /= l1; v2x /= l2; v2y /= l2;
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, v1x * v2x + v1y * v2y)));
            if (angle < 0.02 || angle > Math.PI - 0.02) { corners.Add((vertex, vertex, vertex, 0, false)); continue; }
            double reach = radius / Math.Tan(angle / 2), limit = Math.Min(l1, l2) / 2;
            if (reach > limit) { reach = limit; radius = reach * Math.Tan(angle / 2); }
            // 圆心在角平分线上，离顶点 radius / sin(angle/2)。
            double bx = v1x + v2x, by = v1y + v2y, bl = Math.Sqrt(bx * bx + by * by);
            double dist = radius / Math.Sin(angle / 2);
            var center = Map(p[0] + bx / bl * dist, p[1] + by / bl * dist);
            corners.Add((Map(p[0] + v1x * reach, p[1] + v1y * reach), Map(p[0] + v2x * reach, p[1] + v2y * reach), center, radius * scale, true));
        }
        path.StartFigure();
        PointF? last = null;
        foreach (var c in corners)
        {
            if (last is PointF from) path.AddLine(from, c.tin);
            if (c.arc)
            {
                double r = c.radius;
                double start = Math.Atan2(c.tin.Y - c.center.Y, c.tin.X - c.center.X) * 180 / Math.PI;
                double end = Math.Atan2(c.tout.Y - c.center.Y, c.tout.X - c.center.X) * 180 / Math.PI;
                double sweep = end - start;
                while (sweep > 180) sweep -= 360;
                while (sweep < -180) sweep += 360;
                path.AddArc((float)(c.center.X - r), (float)(c.center.Y - r), (float)(2 * r), (float)(2 * r), (float)start, (float)sweep);
            }
            last = c.tout;
        }
        if (last is PointF end0) path.AddLine(end0, corners[0].tin);
        path.CloseFigure();
        return path;
    }

    static double Positive(JsonNode? node, double fallback, string label, List<string> problems)
    {
        if (node == null) return fallback;
        if (node is JsonValue v && v.TryGetValue<double>(out var d) && d > 0 && double.IsFinite(d)) return d;
        problems.Add($"{label} 不是正数，改用 {fallback}");
        return fallback;
    }

    public Color PinTint => Color.FromArgb(255, (int)Math.Round(Math.Clamp(PinColor[0], 0, 1) * 255), (int)Math.Round(Math.Clamp(PinColor[1], 0, 1) * 255), (int)Math.Round(Math.Clamp(PinColor[2], 0, 1) * 255));

    // 毛玻璃上压的那层颜色。
    public Color FrostColor => FrostTint is { } t
        ? Color.FromArgb((int)Math.Round(Math.Clamp(t[3], 0, 1) * 255), (int)Math.Round(Math.Clamp(t[0], 0, 1) * 255), (int)Math.Round(Math.Clamp(t[1], 0, 1) * 255), (int)Math.Round(Math.Clamp(t[2], 0, 1) * 255))
        : Frost.Shade;

    // 毛玻璃垫在哪一块：frost.shape，没写就是整个外轮廓。
    public List<double[]> FrostPoints => FrostShape.Count >= 3 ? FrostShape : Outline;

    // 窗口实际看得见的范围。苹果版的窗口按像素透明；Windows 的窗口只能整块裁，所以：
    // 没有 frost.shape 的皮肤就是外轮廓；有的（Loopy）是毛玻璃那一块，加上站在卡外面那张图里不透明的像素。挂孔另外挖掉。
    public Region VisibleRegion(double scale, double ox = 0, double oy = 0)
    {
        if (FrostShape.Count < 3)
        {
            using var whole = PathOf(Outline, scale, ox, oy);
            return new Region(whole);
        }
        using var card = PathOf(FrostShape, scale, ox, oy);
        var region = new Region(card);
        if (Star is { } s && s[2] > 0 && s[3] > 0)
            foreach (var image in Images)
                try { using var picture = LoadImage(image); if (picture != null) AddOpaque(region, picture, (s[0] - ox) * scale, (s[1] - oy) * scale, s[2] * scale, s[3] * scale); } catch { }
        return region;
    }

    static Bitmap? LoadImage(string source)
    {
        if (source.StartsWith("data:"))
        {
            int comma = source.IndexOf(',');
            return comma < 0 ? null : new Bitmap(new MemoryStream(Convert.FromBase64String(source[(comma + 1)..])));
        }
        var file = Path.Combine(Paths.WebDir, source.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(file) ? new Bitmap(new MemoryStream(File.ReadAllBytes(file))) : null;
    }

    // 把图里有颜色的像素（按显示大小摆好后）一行行加进范围里。半透明的边也算进去，边上才不会缺一圈。
    // 这张图在网页里会轻轻上下晃（deck-soft.js 的 s-bob：最多上移 3 点、绕底边中点转 1.5 度），晃到的地方都要算进去，不然会被裁掉。
    static void AddOpaque(Region region, Bitmap picture, double x, double y, double w, double h)
    {
        int pad = (int)Math.Ceiling(Math.Max(w, h) * 0.05) + 2;
        int bw = (int)Math.Ceiling(w) + pad * 2, bh = (int)Math.Ceiling(h) + pad * 2;
        int left = (int)Math.Floor(x) - pad, top = (int)Math.Floor(y) - pad;
        // 网页里这张图是 object-fit: contain 放在方框里的，这里按同样的办法摆。
        double fit = Math.Min(w / picture.Width, h / picture.Height);
        float dw = (float)(picture.Width * fit), dh = (float)(picture.Height * fit);
        float dx = (float)(x - left + (w - dw) / 2), dy = (float)(y - top + (h - dh) / 2);
        float lift = (float)(h * 3.0 / 168.0);   // 设计里方框高 168 点、上移 3 点，按比例算
        using var canvas = new Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.Half;
            foreach (var k in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                g.ResetTransform();
                g.TranslateTransform((float)(x - left + w / 2), (float)(y - top + h));
                g.TranslateTransform(0, -lift * k);
                g.RotateTransform(-1.5f * k);
                g.TranslateTransform(-(float)(x - left + w / 2), -(float)(y - top + h));
                g.DrawImage(picture, dx, dy, dw, dh);
            }
        }
        var data = canvas.LockBits(new Rectangle(0, 0, bw, bh), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[data.Stride];
            using var runs = new GraphicsPath();
            for (int py = 0; py < bh; py++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + py * data.Stride, row, 0, row.Length);
                int start = -1;
                for (int px = 0; px <= bw; px++)
                {
                    bool on = px < bw && row[px * 4 + 3] > 8;
                    if (on && start < 0) start = px;
                    else if (!on && start >= 0) { runs.AddRectangle(new Rectangle(left + start, top + py, px - start, 1)); start = -1; }
                }
            }
            if (runs.PointCount > 0) region.Union(runs);
        }
        finally { canvas.UnlockBits(data); }
    }

    public RectangleF SlotBox(double scale)
    {
        if (Slot.Count < 3) return RectangleF.Empty;
        using var path = PathOf(Slot, scale);
        return path.GetBounds();
    }
}
