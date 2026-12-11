using System.Drawing.Drawing2D;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TaskDeck;

// 从工卡下沿伸出来的板（照苹果版 toggleBoard / fillBoard / refitBoard，main.swift 1155~1274）。
// 宽度正好等于工卡外轮廓最下沿那条边；高度按内容量出来（随手记固定 370 点），超过上限就在板里滚动。
// 板子归工卡所有，跟着工卡挪；钉住时一起置顶。
sealed class BoardForm : Form
{
    // 苹果版网页用 webkit.messageHandlers.todo.postMessage 给程序发消息；这里垫一个同名的，转给 WebView2。
    // 苹果的滚动条平时是隐藏的，Windows 默认一直显示一条白色的：这里改成和苹果一样不显示（照样能用滚轮滚）。
    const string Shim = "window.webkit={messageHandlers:{todo:{postMessage:function(m){try{window.chrome.webview.postMessage(m)}catch(e){}}}}};" +
        "document.addEventListener('DOMContentLoaded',function(){var s=document.createElement('style');s.textContent='::-webkit-scrollbar{width:0!important;height:0!important;display:none!important}*{scrollbar-width:none!important}';document.head.appendChild(s);});";

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly Func<CoreWebView2Environment> environment;
    readonly double zoom;          // 网页缩放（和工卡一样：0.5 × 工卡放大倍数）
    public string Kind { get; private set; } = "";
    public event Action<BoardForm, string>? Message;   // 网页发来的消息（原样的 JSON 文本）
    bool started, allowNavigation, pageReady;
    TaskCompletionSource<bool>? navigated;
    readonly double cornerRadius;   // 苹果风、Loopy：下面两个圆角的半径（网页像素）；0 是 EVA 的切角
    // 板子上沿塞在工卡背后的那一段：苹果版把板子排在工卡窗口下面；Windows 的附属窗口只能在主人上面，
    // 所以改成把“被工卡盖住的那一块”从板子的形状里挖掉，看上去一样是塞在卡背后。坐标是板子自己的像素。
    public Func<Region?>? Cover;

    public BoardForm(Func<CoreWebView2Environment> environment, double zoom, DeckDesign design)
    {
        this.environment = environment;
        this.zoom = zoom;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        // 底色跟着皮肤走（和 BoardHtml.SkinStyle 里的 --bg 同一个颜色），网页还没画出来时不会闪一下黑。
        var back = design.Layer != "soft" ? Color.FromArgb(6, 6, 8) : design.Skin == "loopy" ? Color.FromArgb(255, 243, 247) : Color.FromArgb(245, 245, 247);
        cornerRadius = design.Layer != "soft" ? 0 : design.Skin == "loopy" ? 26 : 22;
        BackColor = back;
        web.DefaultBackgroundColor = back;
        Controls.Add(web);
        // 板子从别的窗口切回来时，第一下点击只把窗口切到前面，网页拿不到键盘，要点第二下才能打字。
        // 窗口一被激活就把焦点交给网页，第一下就能打字。
        Activated += (_, _) => { if (!web.IsDisposed) web.Focus(); };
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_TOOLWINDOW; return cp; }
    }

    // 板子平时不抢焦点；要打字时（随手记、加待办）程序会主动 Activate。
    protected override bool ShowWithoutActivation => true;

    public CoreWebView2? Core => web.CoreWebView2;

    async Task EnsureAsync()
    {
        if (started) return;
        started = true;
        await web.EnsureCoreWebView2Async(environment());
        var core = web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("TASKDECK_DEVTOOLS") == "1";
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // 关掉浏览器快捷键（F5 重载会丢掉没存的字、Ctrl+P 能把随手记打印出去）和自动填充（不把名字、待办记进浏览器）。
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        web.AllowExternalDrop = false;   // 拖一个网页文件进来不会打开它
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Shim);
        // 只认程序自己放进去的那一页发来的消息；板子不许跳到别的页面（别的页面拿不到给程序发消息的通道）。
        core.NavigationStarting += (_, e) => { if (!allowNavigation) e.Cancel = true; allowNavigation = false; };
        core.WebMessageReceived += (_, e) => { if (pageReady) Message?.Invoke(this, e.WebMessageAsJson); };
        core.NavigationCompleted += (_, _) => { pageReady = true; navigated?.TrySetResult(true); };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        web.ZoomFactor = zoom;
    }

    // 换内容。返回时网页已经加载完。
    public async Task LoadAsync(string kind, string html)
    {
        Kind = kind;
        await EnsureAsync();
        navigated = new TaskCompletionSource<bool>();
        pageReady = false;
        allowNavigation = true;
        web.CoreWebView2.NavigateToString(html);
        await Task.WhenAny(navigated.Task, Task.Delay(3000));
        web.ZoomFactor = zoom;
    }

    // 内容有多高（网页像素），量 #c 的 scrollHeight。
    public async Task<double> MeasureAsync()
    {
        try
        {
            var raw = await web.CoreWebView2.ExecuteScriptAsync("document.getElementById('c') ? document.getElementById('c').scrollHeight : 200");
            return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 200;
        }
        catch { return 200; }
    }

    public Task<string> RunAsync(string script) => web.CoreWebView2.ExecuteScriptAsync(script);

    // EVA：下面两角切掉 18 个网页像素（和网页里 clip-path 一样）；苹果风、Loopy：下面两角是圆的（和网页里 border-radius 一样）。
    // 露出后面的桌面。再把被工卡盖住的那一块挖掉（见 Cover）。
    public void ApplyShape()
    {
        double px = zoom * DeviceDpi / 96.0;
        int cut = (int)Math.Round((cornerRadius > 0 ? cornerRadius : 18) * px);
        int w = Width, h = Height;
        Region region;
        if (h <= cut * 2 || w <= cut * 2) region = new Region(new Rectangle(0, 0, w, h));
        else if (cornerRadius > 0)
        {
            using var path = new GraphicsPath();
            int d = cut * 2;
            path.AddLine(0, 0, w, 0);
            path.AddArc(w - d, h - d, d, d, 0, 90);
            path.AddArc(0, h - d, d, d, 90, 90);
            path.CloseFigure();
            region = new Region(path);
        }
        else
        {
            using var path = new GraphicsPath();
            path.AddPolygon(new[] { new Point(0, 0), new Point(w, 0), new Point(w, h - cut), new Point(w - cut, h), new Point(cut, h), new Point(0, h - cut) });
            region = new Region(path);
        }
        try { using var cover = Cover?.Invoke(); if (cover != null) region.Exclude(cover); } catch { }
        var old = Region;
        Region = region;
        old?.Dispose();
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ApplyShape(); }

    // 伸出 / 收回的动画：上沿不动，高度从 from 变到 to（easeOut 伸出 0.6 秒，easeIn 收回 0.35 秒，和苹果版一样）。
    System.Windows.Forms.Timer? anim;

    TaskCompletionSource<bool>? animDone;

    public Task AnimateHeightAsync(int to, int milliseconds, bool easeIn)
    {
        anim?.Stop(); anim?.Dispose();
        animDone?.TrySetResult(false);   // 被新动画打断的旧动画也要“做完”，不然等它的人会一直等下去
        var done = animDone = new TaskCompletionSource<bool>();
        int from = Height;
        if (milliseconds <= 0 || from == to) { Height = Math.Max(1, to); done.SetResult(true); return done.Task; }
        var start = Environment.TickCount64;
        anim = new System.Windows.Forms.Timer { Interval = 15 };
        anim.Tick += (_, _) =>
        {
            double t = Math.Min(1, (Environment.TickCount64 - start) / (double)milliseconds);
            double k = easeIn ? t * t : 1 - (1 - t) * (1 - t);
            Height = Math.Max(1, (int)Math.Round(from + (to - from) * k));
            if (t >= 1) { anim!.Stop(); done.TrySetResult(true); }
        };
        anim.Start();
        return done.Task;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        anim?.Stop(); anim?.Dispose();
        base.OnFormClosed(e);
    }
}
