using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TaskDeck;

// 离屏出图（REQ-25）：不动桌面上那张真的工卡，画出各种状态的工卡图，检查外形和排版。和苹果版 --render 同样的参数和输出。
//   TaskDeck.exe --render <输出.png> [--design <设计.json>] [--state normal|alert|fixing|paused|waiting|many|boot|unknown|real]
//                [--pinned] [--hover] [--recording] [--duty on|off|done] [--status <状态.json>] [--wallpaper <图片>] [--delay 秒] [--scale 倍数]
// 不带 --status 时以本机扫描结果为底（和苹果版一样）；unknown 状态是 Windows 版加的。
// 退出码：0 出好了；1 参数不对；4 网页一直没画完；5 截图或存图失败。
sealed class RenderJob
{
    // real：不改任何任务的状态，照实际数据画（Windows 版加的，用来核对本机扫描结果）。
    public static readonly string[] States = { "normal", "alert", "fixing", "paused", "waiting", "many", "boot", "unknown", "real" };
    public static readonly string[] Duties = { "on", "off", "done" };

    public string Output = "";
    public string? DesignPath, StatusPath, WallpaperPath, Skin;
    public string State = "normal";
    public bool Pinned, Hover, Recording;
    public string Duty = "on";      // on 上班中 / off 离开中（今天没上过班）/ done 离开中（今天上过班）
    public double Delay = 3.5;
    public double Scale = 2;

    public static RenderJob? Parse(string[] args)
    {
        int start = Array.IndexOf(args, "--render");
        if (start < 0) return null;
        var job = new RenderJob { Output = start + 1 < args.Length ? args[start + 1] : "" };
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        for (int i = start + 2; i < args.Length; i++)
        {
            string flag = args[i], value = i + 1 < args.Length ? args[i + 1] : "";
            switch (flag)
            {
                case "--design": job.DesignPath = value; i++; break;
                case "--skin": job.Skin = value; i++; break;
                case "--status": job.StatusPath = value; i++; break;
                case "--wallpaper": job.WallpaperPath = value; i++; break;
                case "--state": job.State = value; i++; break;
                case "--duty": job.Duty = value; i++; break;
                case "--delay": job.Delay = double.TryParse(value, System.Globalization.NumberStyles.Float, inv, out var d) ? d : double.NaN; i++; break;
                case "--scale": job.Scale = double.TryParse(value, System.Globalization.NumberStyles.Float, inv, out var s) ? s : double.NaN; i++; break;
                case "--pinned": job.Pinned = true; break;
                case "--hover": job.Hover = true; break;
                case "--recording": job.Recording = true; break;
            }
        }
        return job;
    }

    // 参数不对时返回原因。
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Output) || Output.StartsWith("--")) return "--render 后面要跟输出图片的路径";
        if (!States.Contains(State)) return $"--state 只能是 {string.Join("|", States)}";
        if (!Duties.Contains(Duty)) return $"--duty 只能是 {string.Join("|", Duties)}";
        if (!double.IsFinite(Delay) || Delay < 0 || Delay > 60) return "--delay 要在 0 到 60 秒之间";
        if (!double.IsFinite(Scale) || Scale < 0.5 || Scale > 6) return "--scale 要在 0.5 到 6 之间";
        if (StatusPath != null && !File.Exists(Environment.ExpandEnvironmentVariables(StatusPath))) return $"找不到 --status 指定的文件：{StatusPath}";
        if (WallpaperPath != null && !File.Exists(Environment.ExpandEnvironmentVariables(WallpaperPath))) return $"找不到 --wallpaper 指定的图片：{WallpaperPath}";
        return null;
    }
}

static class Render
{
    public const double Margin = 20;   // 四周留的边（点）

    public static int Run(RenderJob job, DeckDesign design)
    {
        if (job.Problem() is string problem) { Cli.Err("render-usage：" + problem); return 1; }
        foreach (var p in design.Problems) Cli.Out("design-problem: " + p);
        // 网页脚本先读出来：缺文件时说清楚是缺文件，而不是笼统的“网页组件启动失败”。
        string deckJs;
        PinOverlay.Tint = design.PinTint;
        PinOverlay.Round = design.PinRound;
        try { deckJs = WebScripts.DeckLayer(design); }
        catch (Exception ex) { Cli.Err($"render-failed：读不到 web\\deck.js（{ex.Message}）"); return 5; }
        // 出图没人看着：任何没接住的异常都直接以退出码 5 结束，不弹对话框把进程挂住。
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Cli.Err("render-failed：" + (e.ExceptionObject as Exception)?.Message);
            Environment.Exit(5);
        };
        SweepOldCaches();
        using var form = new RenderForm(job, design, deckJs);
        Application.Run(form);
        return form.ExitCode;
    }

    // 出图用的浏览器缓存放在 %TEMP%\TaskDeck-render\ 下，一次一个。浏览器进程退出得慢，当次常常删不掉；
    // 每次出图前顺手删掉 10 分钟以前留下的。
    public static readonly string CacheRoot = Path.Combine(Path.GetTempPath(), "TaskDeck-render");

    static void SweepOldCaches()
    {
        try
        {
            if (!Directory.Exists(CacheRoot)) return;
            foreach (var dir in Directory.GetDirectories(CacheRoot))
                if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddMinutes(-10))
                    try { Directory.Delete(dir, true); } catch { }
        }
        catch { }
    }

    // 出图用的状态：以真实状态为底，把所有任务先归成正常，再按要看的情况改几处。照苹果版 renderSnapshot。不写回任何地方。
    public static string Snapshot(RenderJob job, Config config)
    {
        string text = job.StatusPath != null ? SafeRead(Environment.ExpandEnvironmentVariables(job.StatusPath)) : "";
        // 以本机数据为底时，和真工卡一样去掉“管理任务列表”里隐藏的任务（只读 state.json，不写）。
        if (text.Length == 0) text = TaskDeck.Snapshot.Current(config, DeckState.Load().HiddenTasks ?? new());
        JsonObject? root;
        try { root = JsonNode.Parse(text) as JsonObject; } catch { root = null; }
        if (root == null) return Json.Normalize(text) ?? "{}";

        var projects = root["projects"] as JsonArray ?? new JsonArray();
        void EachTask(Action<JsonObject, int> body)
        {
            int number = 0;
            foreach (var project in projects)
            {
                if (project is not JsonObject p || p["tasks"] is not JsonArray tasks) continue;
                foreach (var task in tasks) if (task is JsonObject t) body(t, number++);
            }
        }
        if (job.State == "real") return root.ToJsonString();
        EachTask((task, _) =>
        {
            if (Text(task["state"]) != "unknown") task["state"] = "ok";
            task["paused"] = false;
        });
        // 苹果版固定改第 9 个任务（异常）和第 5、7 个（暂停），那是按真实数据的任务数写的。
        // 任务不够时（自带示例只有 4 个）改成最后几个，保证异常和暂停的样子一定画得出来。
        int total = 0;
        EachTask((_, _) => total++);
        int badIndex = total > 8 ? 8 : total - 1;
        var pausedIndexes = total > 6 ? new[] { 4, 6 } : new[] { total - 1, total - 3 };
        var now = DateTimeOffset.Now;
        string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
        var requests = new JsonArray();
        var waiting = new JsonArray();
        string badId = "";
        switch (job.State)
        {
            case "alert":
            case "fixing":
                // 修理中的任务和真实数据一样显示黄色“维修中”（苹果版 2026-11-19）。
                EachTask((task, index) =>
                {
                    if (index != badIndex) return;
                    task["state"] = job.State == "fixing" ? "fixing" : "bad";
                    task["detail"] = "状态 failed（出图用的样例）";
                    badId = Text(task["id"]) ?? "";
                });
                if (job.State == "fixing")
                    requests.Add(new JsonObject
                    {
                        ["id"] = "render-demo", ["task_id"] = badId, ["action"] = "fix", ["action_name"] = "叫 Claude 来修",
                        ["requested_at"] = Iso(now.AddSeconds(-140)), ["status"] = "running", ["message"] = "",
                    });
                break;
            case "paused":
                EachTask((task, index) => { if (pausedIndexes.Contains(index)) { task["state"] = "paused"; task["paused"] = true; } });
                break;
            case "unknown":
                // 灰色“状态未知”（Windows 版新增，M2）：读不到运行结果的 Codex、Claude 任务就是这个样子。隔一个改一个。
                EachTask((task, index) => { if (index % 2 == 1) { task["state"] = "unknown"; task["detail"] = "读不到运行结果（出图用的样例）"; } });
                break;
            case "waiting":
                for (int i = 1; i <= 2; i++)
                    waiting.Add(new JsonObject
                    {
                        ["id"] = $"render-w{i}", ["kind"] = "decision", ["task"] = "render", ["title"] = $"出图用的样例问题 {i}",
                        ["detail"] = "", ["options"] = new JsonArray(), ["status"] = "open",
                    });
                break;
            case "many":
                if (projects.Count > 0 && projects[0] is JsonObject first && first["tasks"] is JsonArray list && list.Count > 0 && list[0] is JsonObject sample)
                    for (int i = 0; i < 48; i++)
                    {
                        var extra = (JsonObject)sample.DeepClone();
                        extra["id"] = $"render-extra-{i}"; extra["name"] = $"样例任务 {i}"; extra["state"] = "ok";
                        list.Add(extra);
                    }
                break;
        }
        var counts = new Dictionary<string, int> { ["total"] = 0, ["ok"] = 0, ["bad"] = 0, ["unknown"] = 0, ["paused"] = 0 };
        EachTask((task, _) =>
        {
            counts["total"]++;
            var s = Text(task["state"]) ?? "unknown";
            counts[s] = counts.GetValueOrDefault(s) + 1;
        });
        counts["waiting"] = waiting.Count;
        counts["unregistered"] = 0;
        var countsNode = new JsonObject();
        foreach (var (k, v) in counts) countsNode[k] = v;
        if (projects.Parent == null) root["projects"] = projects;
        root["counts"] = countsNode;
        root["requests"] = requests;
        root["waiting"] = waiting;
        root["unregistered"] = new JsonArray();
        root["today"] = new JsonArray();
        // 首页总状态以 overall 为准；出图时状态是临时改出来的，去掉 overall，让网页按 counts 自己判断。
        root.Remove("overall");
        root["checked_at"] = Iso(now.AddSeconds(-120));
        return root.ToJsonString();
    }

    static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static string SafeRead(string path) { try { return File.ReadAllText(path); } catch { return ""; } }

    // 出图用的壁纸：默认画一块和苹果版出图一样的紫色渐变加一道橙粉色斜带；也可以用 --wallpaper 指定一张图（按“填充”铺）。
    public static Bitmap Wallpaper(int width, int height, string? path)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (path != null)
        {
            try
            {
                using var picture = Image.FromFile(Environment.ExpandEnvironmentVariables(path));
                double fill = Math.Max((double)width / picture.Width, (double)height / picture.Height);
                float w = (float)(picture.Width * fill), h = (float)(picture.Height * fill);
                g.DrawImage(picture, (width - w) / 2, (height - h) / 2, w, h);
                return bitmap;
            }
            catch { g.Clear(Color.Black); }
        }
        // 苹果版的坐标 y 向上，这里 y 向下：渐变从左上到右下；斜带中心在离顶部 28% 处，顺时针转 0.42 弧度。
        using (var brush = new LinearGradientBrush(new PointF(-1, -1), new PointF(width + 1, height + 1), Color.Black, Color.Black))
        {
            brush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Rgb(0.50, 0.33, 0.84), Rgb(0.60, 0.36, 0.80), Rgb(0.34, 0.38, 0.86) },
                Positions = new[] { 0f, 0.45f, 1f },
            };
            g.FillRectangle(brush, 0, 0, width, height);
        }
        var state = g.Save();
        g.TranslateTransform(width * 0.5f, height * 0.28f);
        g.RotateTransform((float)(0.42 * 180 / Math.PI));
        float half = height * 0.11f;
        var band = new RectangleF(-width * 1.5f, -half, width * 3f, half * 2);
        using (var brush = new LinearGradientBrush(new PointF(0, -half - 0.5f), new PointF(0, half + 0.5f), Color.Black, Color.Black))
        {
            brush.InterpolationColors = new ColorBlend
            {
                Colors = new[] { Rgb(0.98, 0.52, 0.36, 0), Rgb(0.98, 0.52, 0.36, 0.92), Rgb(0.93, 0.40, 0.62, 0.85), Rgb(0.93, 0.40, 0.62, 0) },
                Positions = new[] { 0f, 0.35f, 0.7f, 1f },
            };
            g.FillRectangle(brush, band);
        }
        g.Restore(state);
        return bitmap;
    }

    static Color Rgb(double r, double g, double b, double a = 1) =>
        Color.FromArgb((int)Math.Round(a * 255), (int)Math.Round(r * 255), (int)Math.Round(g * 255), (int)Math.Round(b * 255));

    // 把网页截图、壁纸、毛玻璃、外形裁剪、挂孔螺栓合成一张图。
    public static Bitmap Compose(DeckDesign design, RenderJob job, Image web)
    {
        double s = job.Scale;
        int width = (int)Math.Round((design.Width + Margin * 2) * s), height = (int)Math.Round((design.Height + Margin * 2) * s);
        var result = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        using var wall = Wallpaper(width, height, job.WallpaperPath);
        g.DrawImageUnscaled(wall, 0, 0);
        using var hole = DeckDesign.PathOf(design.Slot, s, -Margin, -Margin);
        bool hasSlot = design.Slot.Count >= 3;
        // 看得见的范围和真工卡窗口同一个算法（DeckDesign.VisibleRegion）；毛玻璃只垫 frost.shape 那一块。
        using var shape = design.VisibleRegion(s, -Margin, -Margin);
        if (hasSlot) shape.Exclude(hole);
        using var frostPath = DeckDesign.PathOf(design.FrostPoints, s, -Margin, -Margin);
        using var frostArea = new Region(frostPath);
        frostArea.Intersect(shape);
        var saved = g.Save();
        g.SetClip(frostArea, CombineMode.Replace);
        // 毛玻璃：和真工卡（Frost.cs）同一种做法和同一层压暗，所以出图和桌面上看到的一致。
        using (var frost = Frost.Blur(wall, Math.Max(1, (int)Math.Round(16 * s / 3))))
            g.DrawImageUnscaled(frost, 0, 0);
        using (var shade = new SolidBrush(design.FrostColor)) g.FillRectangle(shade, 0, 0, width, height);
        g.SetClip(shape, CombineMode.Replace);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(web, new RectangleF((float)(Margin * s), (float)(Margin * s), (float)(design.Width * s), (float)(design.Height * s)));
        g.Restore(saved);
        if (hasSlot)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PinOverlay.PaintSlot(g, hole, job.Pinned, job.Hover, (float)s);
        }
        return result;
    }
}

// 出图用的窗口：放在屏幕外面，不进任务栏、不抢焦点。网页的大小和清晰度用浏览器内核的“设备模拟”定死，和这块屏幕的 DPI 无关。
sealed class RenderForm : Form
{
    const string Host = "deck.taskdeck";
    readonly RenderJob job;
    readonly DeckDesign design;
    readonly WebView2 web = new();
    readonly System.Windows.Forms.Timer timeout = new();
    readonly string dataDir = Path.Combine(Render.CacheRoot, Guid.NewGuid().ToString("N"));
    readonly string deckJs;
    bool started, finished;
    public int ExitCode { get; private set; } = 5;

    public RenderForm(RenderJob job, DeckDesign design, string deckJs)
    {
        this.deckJs = deckJs;
        this.job = job;
        this.design = design;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Bounds = new Rectangle(-32000, -32000, (int)Math.Ceiling(design.Width * 2), (int)Math.Ceiling(design.Height * 2));
        web.DefaultBackgroundColor = Color.Transparent;
        web.Dock = DockStyle.Fill;
        Controls.Add(web);
        timeout.Interval = (int)((job.Delay + 45) * 1000);
        timeout.Tick += (_, _) => Finish(4, "render-timeout：网页一直没有画完");
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE; return cp; }
    }

    protected override bool ShowWithoutActivation => true;

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        timeout.Start();
        try { await StartAsync(); }
        catch (Exception ex) { Finish(5, "render-failed：网页组件启动失败 " + ex.Message); }
    }

    async Task StartAsync()
    {
        // 窗口在屏幕外，浏览器内核会以为它被挡住而停画；这几个开关让它照常画。
        var options = new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding");
        var env = await CoreWebView2Environment.CreateAsync(null, dataDir, options);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Paths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.Bridge);
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.DECK_DESIGN = {design.Json};");
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.AtDocumentEnd(deckJs));
        await Emulate();
        core.NavigationCompleted += async (_, args) =>
        {
            if (started) return;
            started = true;
            if (!args.IsSuccess) { Finish(5, $"render-failed：网页打不开 {args.WebErrorStatus}"); return; }
            try { await Loaded(); }
            catch (Stopped) { }
            catch (Exception ex) { Finish(5, "render-failed：" + ex.Message); }
        };
        web.ZoomFactor = 1;
        core.Navigate($"https://{Host}/workbench.html");
    }

    // 网页按 2 倍排版（和真工卡一样：1 点 = 2 个 CSS 像素），截出来的图是每点 scale 个像素。
    Task Emulate()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        int cssW = (int)Math.Round(design.Width * 2), cssH = (int)Math.Round(design.Height * 2);
        string metrics = $"{{\"width\":{cssW},\"height\":{cssH},\"deviceScaleFactor\":{(job.Scale / 2).ToString(inv)},\"mobile\":false}}";
        return Task.WhenAll(
            web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", metrics),
            web.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setDefaultBackgroundColorOverride", "{\"color\":{\"r\":0,\"g\":0,\"b\":0,\"a\":0}}"));
    }

    // 每一步之前看一眼：已经超时或出错收尾了，就不再往下做（否则超时后还可能存图、改掉退出码）。
    sealed class Stopped : Exception { }
    void Check() { if (finished || IsDisposed) throw new Stopped(); }

    async Task<string> Js(string script) { Check(); var r = await web.CoreWebView2.ExecuteScriptAsync(script); Check(); return r; }
    async Task Wait(TimeSpan time) { Check(); await Task.Delay(time); Check(); }

    async Task Loaded()
    {
        Check();
        await Emulate();
        await Wait(TimeSpan.FromMilliseconds(300));
        // 除了专门看开场动画的那张，其余都不要开场动画挡着。
        if (job.State != "boot")
            await Js("var s=document.createElement('style');s.textContent='.boot{display:none!important}';document.documentElement.appendChild(s);true");
        var config = Config.Load();
        await Js($"window.__push && window.__push({Render.Snapshot(job, config)}); {TaskDeck.Snapshot.OperatorScript(config)} true");
        if (job.Recording) await Js("window.__deckRec && window.__deckRec(true, Date.now() - 754000); true");
        string duty = job.Duty switch { "off" => "false, 0, 0, false", "done" => "false, 29700, 0, false", _ => "true, 11400, Date.now() - 2520000, false" };
        await Js($"window.__deckDuty && window.__deckDuty({duty}); true");
        await Wait(TimeSpan.FromSeconds(job.Delay));
        if (job.State == "boot")
            await Js("(function(){var b=document.getElementById('boot');if(!b)return;b.hidden=false;b.removeAttribute('data-done');b.style.transition='none';b.style.opacity='1';"
                + "var m=document.getElementById('plug-main'),s=document.getElementById('plug-stage');if(m)m.setAttribute('data-step','2');if(s)s.setAttribute('data-step','2');"
                + "var w=document.getElementById('plug-word'),e=document.getElementById('plug-en');if(w)w.textContent='锁定';if(e)e.textContent='LOCKED';"
                + "if(window.__plugRate)window.__plugRate(64);if(window.__plugDraw)window.__plugDraw(2.2);})();true");
        await Wait(TimeSpan.FromMilliseconds(700));

        var raw = await Js("window.__deckReport ? window.__deckReport() : JSON.stringify({errors:['deck.js 没有运行']})");
        string report;
        try { var node = JsonNode.Parse(raw); report = node is JsonValue v && v.TryGetValue<string>(out var str) ? str : node?.ToJsonString() ?? "{}"; }
        catch { report = raw; }

        Check();
        var shot = await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{\"format\":\"png\",\"fromSurface\":true,\"captureBeyondViewport\":false}");
        var data = (string?)JsonNode.Parse(shot)?["data"];
        if (string.IsNullOrEmpty(data)) { Finish(5, "render-failed：网页层截不到图"); return; }
        Check();
        using var webImage = new Bitmap(new MemoryStream(Convert.FromBase64String(data)));
        using var image = Render.Compose(design, job, webImage);
        var output = Path.GetFullPath(Environment.ExpandEnvironmentVariables(job.Output));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            image.Save(output, ImageFormat.Png);
        }
        catch (Exception ex) { Finish(5, $"render-failed：写不进 {job.Output} {ex.Message}"); return; }
        Cli.Out($"rendered {job.Output} {image.Width}x{image.Height} design=\"{design.Name}\" skin={design.Skin} state={job.State} pinned={job.Pinned.ToString().ToLowerInvariant()} web={webImage.Width}x{webImage.Height}");
        Cli.Out("report: " + report);
        Finish(0, null);
    }

    // 只收尾一次：第一个结果（出好、超时或失败）为准，后面的一律不算。
    void Finish(int code, string? message)
    {
        if (finished) return;
        finished = true;
        if (message != null) Cli.Err(message);
        ExitCode = code;
        timeout.Stop();
        if (IsHandleCreated && !IsDisposed) BeginInvoke(Close);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        web.Dispose();
        timeout.Dispose();
        // 出图用的浏览器缓存是一次性的，用完删掉（浏览器进程可能还没退干净，删不掉就留在系统临时文件夹里）。
        try { Directory.Delete(dataDir, true); } catch { }   // 删不掉的，下次出图时清理
    }
}
