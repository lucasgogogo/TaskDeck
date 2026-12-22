using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TaskDeck;

// 工卡主窗口：无边框，按外形裁成异形，背后是系统毛玻璃，里面是 WebView2 显示 workbench.html 的主卡。
// 平时贴在桌面上（所有普通窗口下面）；钉住后浮在所有窗口上面。
sealed partial class DeckForm : Form
{
    const string Host = "deck.taskdeck";

    readonly DeckDesign design;
    readonly WebView2 web = new();
    readonly PinOverlay pin = new();
    readonly NotifyIcon tray = new();
    readonly ContextMenuStrip menu = new();
    readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 20_000 };
    readonly System.Windows.Forms.Timer statusDebounce = new() { Interval = 150 };
    FileSystemWatcher? statusWatcher;
    string watchedStatusPath = "";
    readonly DeckState state = DeckState.Load();
    Config config = Config.Load();
    string lastPushed = "";
    double deckScale = 1;        // 窗口相对设计尺寸的放大倍数（config.width / design.width）
    bool ready;
    FullPageForm? full;

    public string Diagnostics { get; private set; } = "";
    readonly Microsoft.Win32.UserPreferenceChangedEventHandler preferenceHandler;
    Icon? trayIcon;

    float PxPerPoint => (float)(DeviceDpi / 96.0 * deckScale);

    public DeckForm(DeckDesign design)
    {
        this.design = design;
        BoardHtml.Design = design;   // 伸出板跟着皮肤走
        // 上次工卡是被强行关掉的话，会留下永远“正在修”的记录；启动时把它们记成没修完。
        try { Repairs.CloseStale(); } catch { }
        PinOverlay.Tint = design.PinTint;
        PinOverlay.Round = design.PinRound;
        // 设置里的 width 只接受 100~2000 点之间的数，写错了就用设计文件的宽度。
        double width = config.Width is double w && double.IsFinite(w) && w >= 100 && w <= 2000 ? w : design.Width;
        deckScale = width / design.Width;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        Text = "TaskDeck";
        web.DefaultBackgroundColor = Color.Transparent;
        web.Dock = DockStyle.Fill;
        Controls.Add(web);
        pin.OnToggle = TogglePin;
        bounceTimer.Tick += (_, _) => { bounceTimer.Stop(); Location = bounceOrigin; };
        BuildMenu();
        tray.Icon = trayIcon = MakeIcon();
        tray.Text = "TaskDeck 工卡";
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        // 苹果版左键点菜单栏的“◆”就弹出菜单；这里左键单击托盘图标也弹同一个菜单（右键本来就弹）。
        tray.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            // 用 NotifyIcon 自己弹菜单的那一步（会先把前台给菜单，点别处时菜单会收起）；万一取不到，就直接在鼠标处弹。
            var show = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            try { if (show != null) { show.Invoke(tray, null); return; } } catch { }
            Native.SetForegroundWindow(Handle);
            menu.Show(Cursor.Position);
        };
        refreshTimer.Tick += (_, _) => Refresh(false);
        statusDebounce.Tick += (_, _) => { statusDebounce.Stop(); if (!IsDisposed) Push(true); };
        refreshTimer.Start();
        fullscreenTimer.Tick += (_, _) => WatchFullscreen();
        fullscreenTimer.Start();
        dutyTimer.Tick += (_, _) => PushDuty();
        dutyTimer.Start();
        StartMail();
        // 换屏幕（DPI 变了）：只按新 DPI 重算大小、裁剪和挂孔，位置保持当前的。
        // 不能读 state 里存的旧位置：拖到另一块屏幕的途中就会发生 DPI 变化，读旧位置会把窗口拽回去。
        DpiChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(() => { ApplyGeometry(false); ApplyBackdrop(true); PlaceBoard(); }); };
        // 换了壁纸或桌面颜色，重新做毛玻璃。这是系统级事件，窗口关掉时要退订（见 OnFormClosed）。
        preferenceHandler = (_, e) =>
        {
            bool desktop = e.Category is Microsoft.Win32.UserPreferenceCategory.Desktop or Microsoft.Win32.UserPreferenceCategory.Color;
            if (desktop && IsHandleCreated && !IsDisposed) BeginInvoke(() => ApplyBackdrop(true));
        };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += preferenceHandler;
        LocationChanged += (_, _) => { PlacePin(); PlaceBoard(); };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW;   // 不进 Alt+Tab
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyGeometry(true);
        ApplyBackdrop(true);
        AttachToDesktop();
        pin.Pinned = state.Pinned;
        pin.Show(this);
        ApplyPin(false);
        try { await StartWebAsync(); }
        catch (Exception ex)
        {
            // 最常见的原因：这台电脑没装 WebView2 Runtime（Windows 11 自带；老的 Windows 10 可能没有）。
            Diagnostics += $"web_error={ex.GetType().Name} ";
            MaybeWelcome();   // 网页显示不出来也照样让人设名字和头像
            Notice.Show("工卡的网页显示组件（Microsoft Edge WebView2 Runtime）启动失败，工卡内容显示不出来。\n\n" +
                "请先安装微软的 WebView2 Runtime，再重新打开 TaskDeck。\n\n详细原因：" + ex.Message, "TaskDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // 窗口大小、位置、异形裁剪。窄条和完整工卡同宽，切换时保留左上角。
    // initial：第一次显示时用记住的位置；之后（DPI 变了）保持当前位置。
    void ApplyGeometry(bool initial)
    {
        float s = PxPerPoint;
        var size = new Size((int)Math.Round(design.Width * s), (int)Math.Round((compact ? CompactHeight : design.Height) * s));
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Point origin;
        if (!initial) origin = Location;
        else if (state.X is double x && state.Top is double top) origin = new Point((int)x, (int)top);
        else origin = new Point(area.Right - size.Width - (int)(24 * s), area.Top + (int)(24 * s));
        // 记住的位置如果已经不在任何屏幕上（比如拔了显示器），放回主屏右上角。
        if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(new Rectangle(origin, size))))
            origin = new Point(area.Right - size.Width - (int)(24 * s), area.Top + (int)(24 * s));
        Bounds = new Rectangle(origin, size);
        var region = compact ? CompactRegion(s) : design.VisibleRegion(s);
        if (!compact && design.Slot.Count >= 3) { using var hole = DeckDesign.PathOf(design.Slot, s); region.Exclude(hole); }
        var oldRegion = Region;
        Region = region;
        oldRegion?.Dispose();
        if (web.CoreWebView2 != null) web.ZoomFactor = 0.5 * deckScale;
        PlacePin();
    }

    // 孔的位置和形状只在缩放比例变化时重算；拖动时只把小窗口挪过去，不重画。
    float slotScale;              // 下面两项是按哪个缩放比例算的
    Rectangle slotLocal;          // 孔在工卡里的像素位置
    GraphicsPath? slotShape;      // 孔的形状，以 slotLocal 左上角为原点

    void PlacePin()
    {
        if (compact || design.Slot.Count < 3) { pin.Hide(); return; }
        float s = PxPerPoint;
        if (slotShape == null || slotScale != s)
        {
            var box = design.SlotBox(s);
            slotLocal = new Rectangle((int)Math.Floor(box.X), (int)Math.Floor(box.Y), (int)Math.Ceiling(box.Width) + 1, (int)Math.Ceiling(box.Height) + 1);
            slotShape?.Dispose();
            slotShape = DeckDesign.PathOf(design.Slot, s, Math.Floor(box.X) / s, Math.Floor(box.Y) / s);
            slotScale = s;
            pin.Place(new Rectangle(Left + slotLocal.X, Top + slotLocal.Y, slotLocal.Width, slotLocal.Height), slotShape, s);
        }
        else pin.MoveTo(new Point(Left + slotLocal.X, Top + slotLocal.Y));
    }

    // 毛玻璃：自己把背后的壁纸模糊后画在最底下（原因见 Frost.cs）。系统毛玻璃两种接口都试过，四角都会露出矩形。
    Bitmap? frost;

    // reload：壁纸可能换了，重新读壁纸文件；拖动结束时只用缓存重新取那一块，不卡界面。
    void ApplyBackdrop(bool reload)
    {
        int round = Native.DWMWCP_DONOTROUND;
        Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        var wallpaper = Frost.WallpaperPath();
        var old = frost;
        using var frostShape = !compact && design.FrostShape.Count >= 3 ? DeckDesign.PathOf(design.FrostShape, PxPerPoint) : null;
        frost = Frost.Render(Bounds, Screen.FromRectangle(Bounds).Bounds, wallpaper, Frost.DesktopColor(), reload, design.FrostColor, frostShape);
        old?.Dispose();
        Invalidate();
        Diagnostics = System.Text.RegularExpressions.Regex.Replace(Diagnostics, @"frost=\S+ ", "") + $"frost={(wallpaper == null ? "color" : "wallpaper")} ";
    }

    // 挂到桌面（Program Manager）名下：这样按“显示桌面”时工卡不会被一起收起来。
    void AttachToDesktop()
    {
        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero) Native.SetWindowLongPtr(Handle, Native.GWLP_HWNDPARENT, progman);
        Diagnostics += $"progman={(progman != IntPtr.Zero)} ";
    }

    protected override void WndProc(ref Message m)
    {
        // 没钉住时：不管谁想把工卡往前提（包括点它），都把它放回最底层，所以它永远在普通窗口下面。
        if (m.Msg == Native.WM_WINDOWPOSCHANGING && !state.Pinned && m.LParam != IntPtr.Zero)
        {
            var pos = Marshal.PtrToStructure<Native.WINDOWPOS>(m.LParam);
            if ((pos.flags & Native.SWP_NOZORDER) == 0)
            {
                pos.hwndInsertAfter = Native.HWND_BOTTOM;
                Marshal.StructureToPtr(pos, m.LParam, false);
            }
        }
        if (m.Msg == Native.WM_EXITSIZEMOVE) { SavePosition(); ApplyBackdrop(false); }
        base.WndProc(ref m);
    }

    // 最底下画毛玻璃；网页的透明部分（半透明的壳）会透出它。
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (frost != null) e.Graphics.DrawImageUnscaled(frost, 0, 0);
        else e.Graphics.Clear(Color.Black);
    }

    void SavePosition()
    {
        state.X = Left; state.Top = Top;
        SaveState();
    }

    // 存不进去（磁盘满、文件被占用）不让程序崩，记一笔就行，下次挪动或钉住时再存。
    void SaveState()
    {
        try { state.Save(); }
        catch (Exception ex) { Diagnostics += $"save_error={ex.GetType().Name} "; }
    }

    // MARK: 网页

    async Task StartWebAsync()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Paths.WebViewDataDir);
        webEnv = env;   // 伸出板共用同一个浏览器环境
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("TASKDECK_DEVTOOLS") == "1";
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Paths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.Bridge);
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.DECK_DESIGN = {design.Json};");
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.AtDocumentEnd(WebScripts.DeckLayer(design) + "\n;" + CompactScript));
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.Input(0.5 * deckScale));
        core.WebMessageReceived += OnWebMessage;
        core.NavigationCompleted += async (_, args) =>
        {
            web.ZoomFactor = 0.5 * deckScale;
            if (!args.IsSuccess) { Diagnostics += $"nav_error={args.WebErrorStatus} "; return; }
            await Task.Delay(300);
            bool firstLoad = !ready;
            ready = true;
            Refresh(true);
            PushDuty();
            PushMemoLock();
            PushMeeting();
            PushTodo();
            Push(true);   // 照苹果版：打勾记录推过去以后再推一次，“件事等你办”才按本机的勾重算
            // 网页正常时不再弹旧的“欢迎使用工卡”小窗：名字和照片在八步设置框里填（照苹果版，它也没有单独的欢迎页）。
            // 旧小窗只在网页组件起不来、设置框也开不了的时候用（见 OnLoad）。
            if (firstLoad && SetupSelfTestFromMenu) OpenSetup();
            if (firstLoad && Environment.GetEnvironmentVariable("TASKDECK_DUTY_SELFTEST") != null) _ = DutySelfTestAsync();
            if (firstLoad) _ = BoardSelfTestsAsync();
            if (firstLoad) _ = RecSelfTestAsync();
            if (firstLoad) { HookRecorder(); StartRecapPipeline(); }
            PushRec();
            if (Paths.IsTestDir) { await Task.Delay(3500); await WriteDiagnosticsAsync(); }
        };
        web.ZoomFactor = 0.5 * deckScale;
        core.Navigate($"https://{Host}/workbench.html");
    }

    // 测试文件夹里运行时，把窗口位置、DPI、毛玻璃结果和网页层的排版报告写进 diag.txt，方便核对。
    public async Task WriteDiagnosticsAsync()
    {
        string report = "null";
        try { report = await web.CoreWebView2.ExecuteScriptAsync("JSON.stringify({report: window.__deckReport ? window.__deckReport() : null, errors: window.__deckErrors || null})"); }
        catch (Exception ex) { report = Json.Str(ex.Message); }
        var text = $"skin={design.Skin} bounds={Bounds} dpi={DeviceDpi} zoom={web.ZoomFactor} pinned={state.Pinned} topmost={TopMost} {Diagnostics}\npin={pin.Bounds} visible={pin.Visible}\nweb={report}\n";
        Directory.CreateDirectory(Paths.SupportDir);
        File.AppendAllText(Path.Combine(Paths.SupportDir, "diag.txt"), text);
    }

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        JsonObject? msg;
        try { msg = JsonNode.Parse(args.WebMessageAsJson) as JsonObject; } catch { return; }
        switch ((string?)msg?["type"])
        {
            case "drag":
                // 没钉住才能拖。交给系统去拖窗口（和拖标题栏一样）。
                if (state.Pinned) return;
                Native.ReleaseCapture();
                Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
                SavePosition();
                break;
            case "click":
                if (Paths.IsTestDir) { Directory.CreateDirectory(Paths.SupportDir); File.AppendAllText(Path.Combine(Paths.SupportDir, "diag.txt"), $"click hit={(string?)msg?["hit"]}\n"); }
                // 推到下一轮再处理：点上下班可能弹对话框，不在浏览器的事件里开嵌套消息循环。
                var hit = (string?)msg?["hit"] ?? "";
                lastHit = hit;
                BeginInvoke(() => OnDeckClick(hit));
                break;
            case "menu":
                menu.Show(Cursor.Position);
                break;
            case "host":
            {
                // 网页用 webkit.messageHandlers.<名字>.postMessage 发来的（WebScripts.Bridge 垫的那一层转成这个样子）。
                var handler = msg?["handler"] is JsonValue hv && hv.TryGetValue<string>(out var name) ? name : "";
                var body = msg?["body"]?.DeepClone();
                BeginInvoke(() => OnHostMessage(handler, body));
                break;
            }
        }
    }

    // 点在工卡上（照苹果版 DeckWebView.mouseUp）：上下班、录音、随手记、待办、回顾、每日总结、会议纪要各管各的；
    // 只有点在中间那片任务格子或头像上（full）才打开完整工作台；状态块写着“等你”时（wait）打开完整工作台并滚到等你处理的那件事；
    // 点在别处什么都不做（免得点下班、录音时误点进去）。
    void OnDeckClick(string hit)
    {
        if (compact)
        {
            if (hit == "expand") SetCompact(false);
            else if (hit == "compact-rec") ToggleRecording();
            return;
        }
        switch (hit)
        {
            case "collapse":
                _ = CollapseAsync();
                break;
            case "duty":
                ToggleDuty();
                break;
            case "rec":
                ToggleRecording();
                break;
            case "notebook":
                _ = ToggleBoardAsync("memo");
                break;
            case "todo": case "recap": case "daily": case "meeting":
                _ = ToggleBoardAsync(hit);
                break;
            case "full":
                OpenFull();
                break;
            case "wait":
                OpenFull();
                full?.ShowWaiting(12);
                break;
        }
    }

    // MARK: 数据

    bool scanning;

    // 扫描结果每 5 分钟更新一次；“立刻重新读取”时马上重扫。扫描放在后台线程，扫完再回到界面线程推给网页，
    // 任务计划服务没响应时工卡也不会卡住（还能拖、能开菜单）。
    public void Refresh(bool force)
    {
        if (!ready || web.CoreWebView2 == null) return;
        WatchStatusFile();
        PushMeeting();
        if (!Snapshot.UsesStatusFile(config) && (force || Scanner.IsStale) && !scanning)
        {
            scanning = true;
            Task.Run(() => { try { Scanner.Cached(force); } catch { } })
                .ContinueWith(_ => { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { scanning = false; Push(true); }); });
        }
        Push(force);
    }

    void WatchStatusFile()
    {
        var configured = Environment.GetEnvironmentVariable("TASKDECK_STATUS") ?? config.StatusFile;
        string path;
        try { path = string.IsNullOrWhiteSpace(configured) ? "" : Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured)); }
        catch { path = ""; }
        if (path.Equals(watchedStatusPath, StringComparison.OrdinalIgnoreCase) && (path.Length == 0 || statusWatcher != null)) return;
        statusWatcher?.Dispose(); statusWatcher = null;
        watchedStatusPath = path;
        if (path.Length == 0 || !Directory.Exists(Path.GetDirectoryName(path))) return;
        try
        {
            statusWatcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime, EnableRaisingEvents = true };
            FileSystemEventHandler changed = (_, _) => QueueStatusRefresh();
            RenamedEventHandler renamed = (_, _) => QueueStatusRefresh();
            statusWatcher.Changed += changed; statusWatcher.Created += changed; statusWatcher.Deleted += changed; statusWatcher.Renamed += renamed;
        }
        catch { statusWatcher?.Dispose(); statusWatcher = null; }
    }

    void QueueStatusRefresh()
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { statusDebounce.Stop(); statusDebounce.Start(); }); } catch { }
    }

    // “重新扫描自动任务”：马上重扫本机的三类自动任务，扫完推给工卡，再把结果用一句话告诉人。
    // 新建、暂停、删掉自动任务以后点它，工卡和“管理任务列表”就是最新的。
    public void Rescan(Action<string>? done = null)
    {
        if (Snapshot.UsesStatusFile(config)) { done?.Invoke("工卡现在读的是设置里指定的状态文件，不扫本机。"); return; }
        Task.Run(() => { try { return Scanner.Cached(true); } catch { return ""; } })
            .ContinueWith(t => OnUi(() =>
            {
                Push(true);
                CheckMail();   // 照苹果版“立刻重新读取”：邮件也马上查一次
                var text = ScanSummary(t.Result);
                if (done != null) done(text);
                else tray.ShowBalloonTip(6000, "重新扫描完成", text, ToolTipIcon.Info);
            }));
    }

    // 一句话说扫到了什么：总数、在跑、暂停、看不出状态，按类别分开。
    public static string ScanSummary(string json)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject o || o["counts"] is not System.Text.Json.Nodes.JsonObject c) return "没扫到结果，稍后再试。";
            int N(string k) => c[k] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
            var parts = new List<string> { $"{N("ok")} 个在跑" };
            if (N("paused") > 0) parts.Add($"{N("paused")} 个暂停");
            if (N("bad") > 0) parts.Add($"{N("bad")} 个出错");
            if (N("unknown") > 0) parts.Add($"{N("unknown")} 个看不出状态");
            var kinds = c["by_kind"] is System.Text.Json.Nodes.JsonObject k
                ? "（" + string.Join("，", k.Select(p => $"{p.Key} {p.Value}")) + "）" : "";
            var problems = o["scan_problems"] is System.Text.Json.Nodes.JsonArray pr && pr.Count > 0 ? "\n有一类没扫成功，见工卡上的“扫描失败”。" : "";
            return $"扫到 {N("total")} 个自动任务{kinds}：{string.Join("、", parts)}。{problems}";
        }
        catch { return "没扫到结果，稍后再试。"; }
    }

    // 用手上已有的数据推给网页，不扫描。
    void Push(bool force)
    {
        if (!ready || web.CoreWebView2 == null) return;
        var snapshot = Snapshot.Current(config, state.HiddenTasks ?? new(), scan: false);
        // 外部文件暂时读不到时主卡仍保留上一次结果。窄条单独提示，避免把旧结果一直显示为正常。
        if (force || sourceUnavailable != Snapshot.StatusFileUnavailable)
        {
            sourceUnavailable = Snapshot.StatusFileUnavailable;
            _ = web.CoreWebView2.ExecuteScriptAsync($"window.__compactSource?.({(sourceUnavailable ? "false" : "true")})");
        }
        if (snapshot == lastPushed && !force) return;
        // 还没有数据（第一次扫描没完成、status_file 读不到）时，也先把名字和头像填上。
        var push = snapshot.Length == 0 ? "" : $"window.__push && window.__push({snapshot}); ";
        if (snapshot.Length > 0) lastPushed = snapshot;
        _ = web.CoreWebView2.ExecuteScriptAsync($"{Snapshot.OperatorScript(config)} {push} true");
        full?.Push(snapshot);
        AfterPush(true);   // 数据变了：开着的待办、回顾、每日总结板原地刷新（和苹果版一样，不只是强制推送时）
    }

    // MARK: 钉住

    readonly System.Windows.Forms.Timer bounceTimer = new() { Interval = 90 };
    Point bounceOrigin;

    // 钉住时，同一块屏幕上有别的程序全屏（视频、游戏、演示）就先退到它下面；退出全屏再浮回来。
    readonly System.Windows.Forms.Timer fullscreenTimer = new() { Interval = 600 };
    bool yielding;

    void WatchFullscreen()
    {
        if (!state.Pinned || !IsHandleCreated) { yielding = false; return; }
        var fg = Native.GetForegroundWindow();
        bool full = IsOtherFullscreen(fg);
        if (full && !yielding)
        {
            yielding = true;
            var windows = new List<Form> { this, pin };
            if (board != null && !board.IsDisposed) windows.Add(board);
            foreach (var f in windows)
            {
                f.TopMost = false;
                Native.SetWindowPos(f.Handle, fg, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
        }
        else if (!full && yielding)
        {
            yielding = false;
            ApplyPin(false);
        }
    }

    bool IsOtherFullscreen(IntPtr fg)
    {
        if (fg == IntPtr.Zero || fg == Native.GetShellWindow() || fg == Native.GetDesktopWindow()) return false;
        Native.GetWindowThreadProcessId(fg, out var pid);
        if (pid == Environment.ProcessId) return false;
        var cls = new System.Text.StringBuilder(64);
        Native.GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (!Native.GetWindowRect(fg, out var r)) return false;
        var screen = Screen.FromHandle(fg);
        if (screen.DeviceName != Screen.FromHandle(Handle).DeviceName) return false;   // 别的屏幕全屏不影响这块屏上的工卡
        var b = screen.Bounds;
        return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
    }

    void TogglePin()
    {
        yielding = false;
        state.Pinned = !state.Pinned;
        SaveState();
        ApplyPin(true);
    }

    void ApplyPin(bool animated)
    {
        pin.Pinned = state.Pinned;
        TopMost = state.Pinned;
        pin.TopMost = state.Pinned;
        if (board != null && !board.IsDisposed) board.TopMost = state.Pinned;
        if (!state.Pinned) Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        pin.Redraw();
        if (animated)
        {
            // 钉下去的一下：整张卡往下顿 3 个点再弹回。连点两下时，先把上一下收尾回到原位再顿，免得越顿越偏。
            if (bounceTimer.Enabled) { bounceTimer.Stop(); Location = bounceOrigin; }
            bounceOrigin = Location;
            int dy = (int)Math.Round((state.Pinned ? 3 : -3) * PxPerPoint);
            Location = new Point(bounceOrigin.X, bounceOrigin.Y + dy);
            bounceTimer.Start();
        }
    }

    // MARK: 菜单

    void BuildMenu()
    {
        menu.Items.Clear();
        menu.Items.Add("打开完整工作台", null, (_, _) => OpenFull());
        AddEngineMenu();
        menu.Items.Add("打开随手记", null, (_, _) => _ = ToggleBoardAsync("memo"));   // 和苹果版一样：开着时再点就收回
        // 顺序照苹果版：上班/下班、改今天的上下班时间、（录音）、立刻重新读取。
        var duty = new ToolStripMenuItem("上班");
        duty.Click += (_, _) => ToggleDuty();
        menu.Items.Add(duty);
        menu.Items.Add("改今天的上下班时间…", null, (_, _) => EditDuty());
        AddRecordingMenu(menu.Items.Count);   // 开始录音 / 停止录音、打开录音文件夹、麦克风
        AddRecapMenu(menu.Items.Count);       // 转文字和总结
        menu.Opening += (_, _) => duty.Text = Attendance.OpenIndex(Attendance.Load()) == null ? "上班" : "下班";
        // 苹果版叫“立刻重新读取”；Huen 要一个明显的地方重新刷一遍自动任务，扫完告诉扫到几个。
        menu.Items.Add("重新扫描自动任务", null, (_, _) => Rescan());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置…（名字、照片、AI、录音、邮箱和提醒方式、皮肤）", null, (_, _) => OpenSetup());   // 设置框在 SetupForm.cs
        menu.Items.Add("设置名字…", null, (_, _) => AskName());
        menu.Items.Add("选择头像…", null, (_, _) => PickAvatar());
        var clearAvatar = new ToolStripMenuItem("去掉头像（显示名字的第一个字）");
        clearAvatar.Click += (_, _) => ClearAvatar();
        menu.Items.Add(clearAvatar);
        menu.Opening += (_, _) => clearAvatar.Visible = config.AvatarPath != null;
        menu.Items.Add("管理任务列表", null, (_, _) => ManageTasks());
        // 换皮肤（现在：X）：子菜单每次打开菜单时按最新的设置和皮肤文件夹重排（见 FillSkinMenu）。
        var skins = new ToolStripMenuItem("换皮肤");
        menu.Items.Add(skins);
        menu.Opening += (_, _) => FillSkinMenu(skins);
        FillSkinMenu(skins);
        // 和苹果版一样，“开机自动打开”和名字、头像在同一组。
        var login = new ToolStripMenuItem("开机自动打开") { Checked = Startup.IsEnabled() };
        login.Click += (_, _) =>
        {
            try { Startup.Set(!Startup.IsEnabled()); }
            catch (Exception ex) { Notice.Show("没有设置成功：" + ex.Message + "\n\n可以在“任务管理器 → 启动应用”里手动设置。"); }
            login.Checked = Startup.IsEnabled();
        };
        menu.Items.Add(login);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Close());
        menu.Opening += (_, _) => login.Checked = Startup.IsEnabled();
    }

    AiEngine? checkingEngine;
    readonly ToolStripMenuItem engineMenu = new();

    void AddEngineMenu()
    {
        menu.Items.Add(engineMenu);
        var hint = new ToolStripMenuItem { Enabled = false };
        engineMenu.DropDownItems.Add(hint);
        engineMenu.DropDownItems.Add(new ToolStripMenuItem("用于修复、总结和邮件筛选") { Enabled = false });
        engineMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (var engine in Ai.Engines)
        {
            var item = new ToolStripMenuItem(engine.Name) { Tag = engine };
            item.Click += async (_, _) => await ChooseEngineAsync(engine);
            engineMenu.DropDownItems.Add(item);
        }
        engineMenu.DropDownItems.Add(new ToolStripSeparator());
        engineMenu.DropDownItems.Add("安装、登录或试连…", null, (_, _) => OpenEngineSettings(null));
        void RefreshMenu()
        {
            var current = Ai.Engine(config.AiEngine) ?? Ai.Engines[0];
            engineMenu.Enabled = checkingEngine == null;
            engineMenu.Text = checkingEngine == null ? $"切换 AI 模型（当前：{current.Name}）" : $"正在试连 {checkingEngine.Name}…";
            hint.Text = setupForm is { IsDisposed: false } ? "设置已打开，请在第 03 项保存" : "点选后试连，连通后自动切换";
            foreach (ToolStripItem item in engineMenu.DropDownItems)
                if (item is ToolStripMenuItem { Tag: AiEngine engine } option)
                    option.Checked = engine == current;
        }
        RefreshMenu();
        menu.Opening += (_, _) => RefreshMenu();
    }

    void OpenEngineSettings(AiEngine? engine)
    {
        OpenSetup();
        setupForm?.FocusEngine(engine?.Id);
    }

    async Task ChooseEngineAsync(AiEngine engine)
    {
        if (checkingEngine != null) return;
        // 已经打开的设置页里可能有还没存的内容，交给同一个窗口保存，避免两处互相覆盖。
        if (setupForm is { IsDisposed: false }) { OpenEngineSettings(engine); return; }
        if (config.AiEngine == engine.Id) return;
        checkingEngine = engine;
        try
        {
            full?.Push(lastPushed);
            if (!await Task.Run(() => Ai.Locate(engine) != null))
            {
                checkingEngine = null;
                if (!IsDisposed) OpenEngineSettings(engine);
                return;
            }
            if (IsDisposed) return;
            EngineNotice($"正在试连 {engine.Name}，连通后自动切换。");
            var result = await Task.Run(() => Ai.Test(engine.Id));
            if (IsDisposed) return;
            if (!result.Ok)
            {
                EngineNotice($"{engine.Name} 没连通，保留原选择。请在“切换 AI 模型”里检查登录或试连。", true);
                return;
            }
            var fresh = Config.Load();
            if (fresh.LoadProblem != null) throw new InvalidOperationException(fresh.LoadProblem);
            if (fresh.AiEngine != config.AiEngine)
            {
                EngineNotice("试连期间设置已改变，保留最新选择。", true);
                config = fresh;
            }
            else
            {
                fresh.AiEngine = engine.Id;
                fresh.Save();
                config = fresh;
                EngineNotice($"已切换到 {engine.Name}。之后的修复、总结和邮件筛选都会用它。");
            }
        }
        catch (Exception ex) { EngineNotice($"切换时出错。{ex.Message}", true); }
        finally
        {
            checkingEngine = null;
            if (!IsDisposed) Push(true);
        }
    }

    void EngineNotice(string message, bool warning = false)
    {
        if (IsDisposed || Paths.IsTestDir) return;
        tray.ShowBalloonTip(6000, "TaskDeck 工卡", message, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    // MARK: 上下班（REQ-13，照苹果版 toggleDuty / askForgottenEnd / editDuty / pushDutyState）

    public void ToggleDuty()
    {
        var store = Attendance.Load();
        var now = DateTimeOffset.Now;
        if (Attendance.StaleIndex(store, now) is int index && !AskForgottenEnd(store, index, now)) return;
        var step = Attendance.Toggle(store, now);
        // 下班时自动把录音关掉；上班不会自动开录音。
        if (step == "out") OnClockOut?.Invoke();
        if (!Attendance.Save(store)) Notice.Show($"打卡记录没存上：记录文件读不懂，没有覆盖它。文件在 {Attendance.FilePath}");
        PushDuty();
        Push(true);   // 完整工作台的打卡记录（recap.attendance）跟着变
    }

    // 自检（门禁保证只在临时文件夹里跑）：像真人一样点“离开中”斜带上班，再点“下班”开关下班，
    // 走和手点一样的路径（网页里的鼠标事件 → __deckHit → 程序）。照苹果版 TASKDECK_DUTY_SELFTEST；打印结果后退出。
    async Task DutySelfTestAsync()
    {
        await Task.Delay(6000);
        // EVA 皮肤：先点“离开中”斜带上班，再点“下班”开关。苹果风、Loopy 没有斜带，上班下班是同一个按钮，点两次。
        bool soft = design.Layer == "soft";
        var band = await TapAsync(soft ? "#soft .duty-btn" : ".duty-band");
        bool openAfterIn = Attendance.Load().Segments is { Count: 1 } a && a[0].End == null;
        await Task.Delay(1500);
        var sw = await TapAsync(soft ? "#soft .duty-btn" : ".deck-duty .duty-btn");
        bool closedAfterOut = Attendance.Load().Segments is { Count: 1 } b && b[0].End != null;
        bool pass = band == "duty" && sw == "duty" && openAfterIn && closedAfterOut;
        var line = $"duty_selftest band={band} open_after_in={openAfterIn.ToString().ToLower()} switch={sw} closed_after_out={closedAfterOut.ToString().ToLower()} {(pass ? "PASS" : "FAIL")}";
        Cli.Out(line);
        Directory.CreateDirectory(Paths.SupportDir);
        File.AppendAllText(Path.Combine(Paths.SupportDir, "diag.txt"), line + "\n");
        Close();
    }

    // 在元素正中间造一次真实的鼠标按下和抬起（浏览器内核的输入接口，和真人点击走同一条路），1 秒后看打卡记录有没有变。
    async Task<string> TapAsync(string selector)
    {
        try
        {
            var js = $"(function(){{var b=document.querySelector({Json.Str(selector)});if(!b)return '';var r=b.getBoundingClientRect();if(!r.width)return 'hidden';return (r.left+r.width/2)+','+(r.top+r.height/2)}})()";
            var raw = System.Text.Json.JsonSerializer.Deserialize<string>(await web.CoreWebView2.ExecuteScriptAsync(js)) ?? "";
            if (raw.Length == 0) return "no-element";
            if (raw == "hidden") return "hidden";
            var xy = raw.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            string before = Attendance.Serialize(Attendance.Load());
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
            {
                var args = new System.Text.Json.Nodes.JsonObject { ["type"] = type, ["x"] = xy[0], ["y"] = xy[1], ["button"] = "left", ["buttons"] = type == "mousePressed" ? 1 : 0, ["clickCount"] = 1 };
                await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", args.ToJsonString());
            }
            await Task.Delay(1000);
            return Attendance.Serialize(Attendance.Load()) != before ? "duty" : "nothing-recorded";
        }
        catch (Exception ex) { return "no-event:" + ex.GetType().Name; }
    }

    // 下班时要做的事（录音做好后接上：停止录音）。
    public Action? OnClockOut;

    // 返回 false 是点了取消，这次什么都不记。
    bool AskForgottenEnd(Attendance.Store store, int index, DateTimeOffset now)
    {
        var segment = store.Segments[index];
        var parts = segment.Date.Split('-');
        var dayText = parts.Length == 3 && int.TryParse(parts[1], out var m) && int.TryParse(parts[2], out var d) ? $"{m}月{d}日" : segment.Date;
        while (true)
        {
            using var form = new ForgottenEndForm(dayText, Toronto.Clock(segment.Start));
            form.ShowDialog();
            switch (form.Result)
            {
                case ForgottenEndForm.Choice.Fill:
                    if (Attendance.CloseStale(store, index, form.Value, now)) return true;
                    Notice.Show("时间看不懂。写成 18:30 这样，而且不能晚于现在。");
                    break;
                case ForgottenEndForm.Choice.Forgot:
                    return Attendance.CloseStale(store, index, null, now);
                default:
                    return false;
            }
        }
    }

    void EditDuty()
    {
        var store = Attendance.Load();
        var now = DateTimeOffset.Now;
        var key = Toronto.Day(now);
        using var form = new EditDutyForm(Attendance.EditText(store, key));
        if (form.ShowDialog() != DialogResult.OK) return;
        if (Attendance.ApplyEdit(store, key, form.Value, now) is string problem) { Notice.Show(problem + "\n没有改动。"); return; }
        if (!Attendance.Save(store)) Notice.Show("没存上：记录文件读不懂，没有覆盖它。");
        PushDuty();
        Push(true);
    }

    readonly System.Windows.Forms.Timer dutyTimer = new() { Interval = 60_000 };

    void PushDuty()
    {
        if (!ready || web.CoreWebView2 == null) return;
        var state = Attendance.Today(Attendance.Load(), DateTimeOffset.Now);
        var since = state.Since is DateTimeOffset s ? s.ToUnixTimeMilliseconds().ToString() : "0";
        _ = web.CoreWebView2.ExecuteScriptAsync($"window.__deckDuty && window.__deckDuty({(state.Since != null ? "true" : "false")}, {state.Closed}, {since}, {(state.Missing ? "true" : "false")}); true");
    }

    // MARK: 名字和头像（REQ-06）

    WelcomeForm? welcome;

    // 第一次打开、还没设过名字和头像时弹引导页。弹过一次就记下来，以后不再弹。
    void MaybeWelcome()
    {
        if (config.SetupDone == true) return;   // 设置框里已经填过名字和照片了
        if (state.Welcomed || config.OperatorName != null || config.AvatarPath != null) return;
        state.Welcomed = true;
        SaveState();
        welcome = new WelcomeForm(config);
        welcome.FormClosed += (_, _) => { welcome = null; Push(true); };
        welcome.Show();
        welcome.Activate();
    }

    void AskName()
    {
        using var form = new NameForm(Identity.CurrentName(config));
        if (form.ShowDialog() != DialogResult.OK) return;
        try { Identity.SetName(config, form.Value); }
        catch (Exception ex) { Notice.Show("名字没有存进去：" + ex.Message); return; }
        Push(true);
    }

    void PickAvatar()
    {
        var file = AvatarPicker.Ask(null);
        if (file == null) return;
        if (Identity.SetAvatar(config, file) is string error) { Notice.Show(error); return; }
        Push(true);
    }

    void ClearAvatar()
    {
        try { Identity.ClearAvatar(config); }
        catch (Exception ex) { Notice.Show("没有存进去：" + ex.Message); return; }
        Push(true);
    }

    TaskListForm? taskList;

    void ManageTasks()
    {
        if (taskList != null && !taskList.IsDisposed) { taskList.Activate(); return; }
        // 用手上的扫描结果列出来，不在界面线程上重扫。
        taskList = new TaskListForm(Snapshot.Tasks(Snapshot.All(config, scan: false)), state.HiddenTasks ?? new(),
            reload => Rescan(text => reload(Snapshot.Tasks(Snapshot.All(config, scan: false)), text)));
        taskList.FormClosed += (_, _) =>
        {
            if (taskList.Saved)
            {
                state.HiddenTasks = taskList.Hidden.OrderBy(id => id, StringComparer.Ordinal).ToList();
                SaveState();
                Push(true);   // 只用缓存重新过滤，不重扫
            }
            taskList = null;
        };
        taskList.Show();
        taskList.Activate();
    }

    void OpenFull()
    {
        if (!string.IsNullOrWhiteSpace(config.FullPageUrl) && Uri.TryCreate(config.FullPageUrl, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http" || uri.IsFile))   // 苹果版也能开本地 file:// 页面
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            return;
        }
        if (full == null || full.IsDisposed) full = new FullPageForm(design, () => lastPushed,
            () => $"window.__checkingEngine={Json.Str(checkingEngine?.Name ?? "")};" + Snapshot.OperatorScript(config) + TodoStore.Script(), OnHostMessage);
        full.Show();
        if (!Paths.IsTestDir) full.Activate();   // 测试文件夹里不抢键盘
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        statusWatcher?.Dispose();
        statusDebounce.Dispose();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= preferenceHandler;
        tray.Visible = false;
        tray.Dispose();
        trayIcon?.Dispose();
        slotShape?.Dispose();
        frost?.Dispose();
        base.OnFormClosed(e);
    }

    // 托盘图标：橙色菱形（苹果版菜单栏里是“◆”）。
    static Icon MakeIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(Color.FromArgb(255, 255, 122, 26));
            g.FillPolygon(brush, new[] { new Point(16, 2), new Point(30, 16), new Point(16, 30), new Point(2, 16) });
        }
        // GetHicon 给的是系统图标句柄，复制成托管图标后马上释放原句柄。
        IntPtr handle = bitmap.GetHicon();
        try { using var temp = Icon.FromHandle(handle); return (Icon)temp.Clone(); }
        finally { Native.DestroyIcon(handle); }
    }
}

// 开机自动打开：写在当前用户的“启动”注册表项里，不需要管理员权限。
static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "TaskDeck";

    public static bool IsEnabled()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue(Name) is string;
    }

    public static void Set(bool on)
    {
        // 测试文件夹里跑的程序不许改开机启动，免得把测试版本挂到真实开机项上。
        if (Paths.IsTestDir) return;
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
        if (on) key.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else key.DeleteValue(Name, false);
    }
}
