using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TaskDeck;

// 没有填 full_page_url 时，在本机窗口里打开完整工作台页面（照苹果版 makeWebView(deck:false) / openFull / showWaiting）。
// 页面上的按钮（忽略、去 AI 回、设置、叫 AI 来修）通过 webkit.messageHandlers.taskdeck 发消息，这里原样交给工卡处理。
sealed class FullPageForm : Form
{
    const string Origin = "https://deck.taskdeck/";

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly DeckDesign design;
    readonly Func<string> snapshot;
    readonly Func<string> operatorScript;   // 名字和头像，和工卡一样（苹果版 push 对两个页面都填）
    readonly Action<string, JsonNode?> onHost;   // 页面发来的消息：(处理器名字 taskdeck/todo/setup, 内容)
    bool ready;

    public FullPageForm(DeckDesign design, Func<string> snapshot, Func<string> operatorScript, Action<string, JsonNode?> onHost)
    {
        this.design = design;
        this.snapshot = snapshot;
        this.operatorScript = operatorScript;
        this.onHost = onHost;
        Text = "自动任务工作台";
        // 苹果风、Loopy 的完整页面是浅色的，窗口底色跟着换，页面没画出来时不闪黑。
        var back = design.Layer == "soft" ? Color.White : Color.Black;
        BackColor = back;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(LogicalToDeviceUnits(1100), LogicalToDeviceUnits(820));
        web.DefaultBackgroundColor = back;
        Controls.Add(web);
        Load += async (_, _) => await StartAsync();
    }

    // 测试文件夹里打开时不抢键盘（免得自检时打断正在别的窗口里打字的人）。
    protected override bool ShowWithoutActivation => Paths.IsTestDir;

    async Task StartAsync()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Paths.WebViewDataDir);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("TASKDECK_DEVTOOLS") == "1";
        core.SetVirtualHostNameToFolderMapping("deck.taskdeck", Paths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.Bridge);
        // 软皮肤（苹果风、Loopy）：完整页面也跟着皮肤走。先给设计数据，文档结束时再叠 page-soft.js（顺序和苹果版一样）。
        if (design.Layer == "soft")
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.DECK_DESIGN = {design.Json};");
            await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.AtDocumentEnd(WebScripts.PageSoftJs()));
        }
        // 苹果版的滚动条平时看不见；这里换成贴边的细条，不用时几乎看不出来，还能拖。颜色跟着皮肤走。
        var thumb = design.Layer != "soft" ? "255,122,26" : design.Skin == "loopy" ? "224,53,111" : "0,122,255";
        await core.AddScriptToExecuteOnDocumentCreatedAsync("document.addEventListener('DOMContentLoaded',function(){var s=document.createElement('style');s.textContent='::-webkit-scrollbar{width:6px;height:6px;background:transparent}::-webkit-scrollbar-track{background:transparent}::-webkit-scrollbar-thumb{background:rgba(" + thumb + ",.25);border-radius:3px}::-webkit-scrollbar-thumb:hover{background:rgba(" + thumb + ",.6)}';document.head.appendChild(s);});");
        core.WebMessageReceived += OnWebMessage;
        core.NavigationCompleted += async (_, args) =>
        {
            if (!args.IsSuccess) return;
            await Task.Delay(300);
            ready = true;
            Push(snapshot());
        };
        core.Navigate(Origin + "workbench.html");
    }

    // 只认自己那一页发来的、{type:'host', handler, body} 这种消息（WebScripts.Bridge 垫的那一层发的）。
    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!args.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        JsonObject? msg;
        try { msg = JsonNode.Parse(args.WebMessageAsJson) as JsonObject; } catch { return; }
        if ((string?)msg?["type"] == "waiting")
        {
            var requestId = msg?["id"] is JsonValue rv && rv.TryGetValue<int>(out var n) ? n : 0;
            var waitingBody = msg?["body"] as JsonObject;
            if (requestId <= 0) return;
            BeginInvoke(() =>
            {
                bool ok = false;
                string? error = null;
                try
                {
                    if (waitingBody == null || (string?)waitingBody["id"] is not { Length: > 0 } id ||
                        (string?)waitingBody["action"] is not ("done" or "ignore")) throw new InvalidOperationException("没有读到可处理的事项。");
                    Ignored.Add(id, (string)waitingBody["action"]!);
                    onHost("waitingSaved", null);
                    ok = true;
                }
                catch { error = "没有保存，事项仍在列表里。请再试一次。"; }
                web.CoreWebView2?.PostWebMessageAsJson(new JsonObject { ["type"] = "waitingResult", ["id"] = requestId, ["ok"] = ok, ["error"] = error }.ToJsonString());
            });
            return;
        }
        if (msg == null || !(msg["type"] is JsonValue t && t.TryGetValue<string>(out var type) && type == "host")) return;
        if (msg["handler"] is not JsonValue h || !h.TryGetValue<string>(out var handler)) return;
        var body = msg["body"]?.DeepClone();
        // 推到下一轮再处理：处理时可能弹对话框，不在浏览器的事件里开嵌套消息循环。
        BeginInvoke(() => onHost(handler, body));
    }

    public void RunScript(string script)
    {
        if (ready && web.CoreWebView2 != null) _ = web.CoreWebView2.ExecuteScriptAsync(script + " true");
    }

    // 在页面里跑一段脚本并拿结果（自检用）。
    public async Task<string> EvalAsync(string script)
    {
        if (!ready || web.CoreWebView2 == null) return "\"not-ready\"";
        try { return await web.CoreWebView2.ExecuteScriptAsync(script); } catch (Exception ex) { return Json.Str("error:" + ex.GetType().Name); }
    }

    public void ReloadPage()
    {
        if (web.CoreWebView2 == null) return;
        ready = false;
        web.CoreWebView2.Reload();
    }

    // 把页面滚到第一件还在等的事，展开它所在的项目，闪一下（照苹果版 showWaiting）。
    // 页面刚打开时内容还没画完、位置会变，所以隔半秒再对一次，连续对准几次才停。
    public async void ShowWaiting(int tries, int settled = 0)
    {
        const string js = "(function(){var all=Array.prototype.slice.call(document.querySelectorAll('article.item[data-wait-id][data-status=\"open\"], #waiting-open > *'));if(!all.length)return false;all.forEach(function(n){var p=n.closest('details');if(p&&!p.open)p.open=true});var e=all.filter(function(n){return n.getClientRects().length>0})[0];if(!e)return false;e.scrollIntoView({block:'center'});if(!e.classList.contains('flash')){e.classList.add('flash');setTimeout(function(){e.classList.remove('flash')},2400)}return true})()";
        bool found = false;
        try { if (ready && web.CoreWebView2 != null) found = await web.CoreWebView2.ExecuteScriptAsync(js) == "true"; } catch { }
        if (tries <= 1 || (found && settled >= 3) || IsDisposed) return;
        await Task.Delay(500);
        if (!IsDisposed) ShowWaiting(tries - 1, found ? settled + 1 : 0);
    }

    // 界面自检用：网页里能看到的名字和截图。
    public async Task<(string Name, byte[] Png)> ProbeAsync()
    {
        if (!ready || web.CoreWebView2 == null) return ("not-ready", Array.Empty<byte>());
        var raw = await web.CoreWebView2.ExecuteScriptAsync("(document.getElementById('badge-name')||{}).textContent||''");
        string name; try { name = System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? ""; } catch { name = raw; }
        using var stream = new MemoryStream();
        try { await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream); } catch { }
        return (name, stream.ToArray());
    }

    public void Push(string json)
    {
        if (!ready || web.CoreWebView2 == null) return;
        var push = string.IsNullOrEmpty(json) ? "" : $"window.__push && window.__push({json}); ";
        // __push 会同步画出“叫谁来修”，先把当前助手写进去。
        _ = web.CoreWebView2.ExecuteScriptAsync($"{operatorScript()} {push} true");
    }
}
