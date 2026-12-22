using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace TaskDeck;

// 界面这一块的自检（门禁保证只在临时文件夹里跑）。点击一律走浏览器内核的输入接口（和真人点一样的路），不动真的鼠标键盘；
// 存图不抓屏幕（不会拍到桌面上别的东西）：把网页截图按窗口的形状拼在一张灰底图上，存进临时文件夹的 shots 里。
//   TASKDECK_TOUR_SELFTEST          把工卡上每一格点一遍：空白处、待办、回顾、每日总结、会议纪要、随手记、完整页面、“等你”，每步存图
//   TASKDECK_FIX_SELFTEST           在完整页面上点“叫 AI 来修”，看修理记录和网页上的状态怎么变；再带一段补充说明重修一次
//   TASKDECK_IGNORE_SELFTEST        在完整页面上点“忽略”
//   TASKDECK_MEETING_DELETE_SELFTEST / TASKDECK_DAILY_DELETE_SELFTEST / TASKDECK_OPEN_FULL / TASKDECK_SKIN_SWITCH_SELFTEST   照苹果版
sealed partial class DeckForm
{
    string? lastHit;   // 最近一次点在工卡上，网页说点到了什么（自检用）

    static string? TestEnv(string key) => Environment.GetEnvironmentVariable(key);

    static bool HostSelfTestWanted => new[] { "TASKDECK_TOUR_SELFTEST", "TASKDECK_FIX_SELFTEST", "TASKDECK_IGNORE_SELFTEST", "TASKDECK_MEETING_DELETE_SELFTEST",
        "TASKDECK_DAILY_DELETE_SELFTEST", "TASKDECK_SKIN_SWITCH_SELFTEST", "TASKDECK_OPEN_FULL" }.Any(k => TestEnv(k) != null);

    async Task HostSelfTestsAsync()
    {
        var lines = new List<string>();
        bool stay = false;
        try
        {
            if (TestEnv("TASKDECK_SKIN_SWITCH_SELFTEST") is string skin)
            {
                // 和菜单里点一下是同一条路：记下选择、把工卡重开。重开出来的那一张不带这个开关，会一直开着，由测试脚本用 --quit 关掉。
                await Task.Delay(4000);
                var before = config.Skin ?? DeckDesign.DefaultSkin;
                Out($"skin_switch_selftest from={before} pick={skin} pid={Environment.ProcessId}");
                PickSkin(skin);
                return;
            }
            await Task.Delay(6000);
            if (TestEnv("TASKDECK_OPEN_FULL") is string scroll)
            {
                OpenFull(); await Task.Delay(5000);
                if (full != null)
                {
                    await full.EvalAsync($"window.scrollTo(0, {(int.TryParse(scroll, out var y) ? y : 0)}); true");
                    await Task.Delay(800);
                    lines.Add($"open_full shown={Low(full.Visible)} {await FullInfoAsync()} shot={await SaveFullShotAsync("open-full")}");
                }
            }
            if (TestEnv("TASKDECK_TOUR_SELFTEST") != null) await TourAsync(lines);
            if (TestEnv("TASKDECK_FIX_SELFTEST") is string mode)
            {
                if (mode is "switch" or "reopen") await EngineSelfTestAsync(lines, mode);
                else await FixSelfTestAsync(lines);
            }
            if (TestEnv("TASKDECK_IGNORE_SELFTEST") != null) await IgnoreSelfTestAsync(lines);
            if (TestEnv("TASKDECK_MEETING_DELETE_SELFTEST") != null) await MeetingDeleteSelfTestAsync(lines);
            if (TestEnv("TASKDECK_DAILY_DELETE_SELFTEST") != null) await DailyDeleteSelfTestAsync(lines);
        }
        catch (Exception ex) { lines.Add("host_selftest error=" + ex.GetType().Name + ":" + ex.Message); }
        foreach (var line in lines) Out(line);
        if (!stay) Close();
    }

    static string Low(bool value) => value ? "true" : "false";

    static void Out(string line)
    {
        Cli.Out(line);
        try { Directory.CreateDirectory(Paths.SupportDir); File.AppendAllText(Path.Combine(Paths.SupportDir, "diag.txt"), line + "\n"); } catch { }
    }

    // MARK: 点击

    // 在工卡网页的 (x, y) 处造一次真实的鼠标按下和抬起，返回网页说点到了什么（"" 是点在不管事的地方）。
    async Task<string> ClickDeckAtAsync(double x, double y)
    {
        lastHit = null;
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
        {
            var args = new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = "left", ["buttons"] = type == "mousePressed" ? 1 : 0, ["clickCount"] = 1 };
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", args.ToJsonString());
        }
        for (int i = 0; i < 30 && lastHit == null; i++) await Task.Delay(50);
        return lastHit ?? "no-click";
    }

    // 点在元素上。同一个类名在页面里可能有好几个（苹果风、Loopy 的卡面是叠在原来那层上面的，下面那层的同名元素看不见），
    // 所以挑看得见的那一个；元素中间可能被别的东西压着（EVA 的“离开中”斜带压在任务格子上），所以在元素里找一个真正点得到它的点。
    // 找不到元素返回 no-element，都看不见返回 hidden。
    async Task<string> ClickDeckAsync(string selector)
    {
        var js = "(function(){var all=document.querySelectorAll(" + Json.Str(selector) + ");if(!all.length)return '';" +
            "for(var k=0;k<all.length;k++){var b=all[k],r=b.getBoundingClientRect();if(r.width<2||r.height<2)continue;" +
            "var f=[0.5,0.25,0.75,0.12,0.88];for(var i=0;i<f.length;i++)for(var j=0;j<f.length;j++){var x=r.left+r.width*f[j],y=r.top+r.height*f[i];" +
            "var st=document.elementsFromPoint(x,y).filter(function(n){return n.closest&&!n.closest('.boot')});if(st.length&&(st[0]===b||b.contains(st[0])))return x+','+y}}" +
            "return 'hidden'})()";
        var raw = Str(await web.CoreWebView2.ExecuteScriptAsync(js));
        if (raw.Length == 0) return "no-element";
        if (raw == "hidden") return "hidden";
        var xy = raw.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return await ClickDeckAtAsync(xy[0], xy[1]);
    }

    // 工卡上一处“不管事”的地方：卡面上、但不在任何一格里。
    async Task<string> ClickBlankAsync()
    {
        const string js = """
            (function(){var sel='.deck-rec,.mq-head,.deck-notebook,.deck-todo,.deck-recap,.deck-daily,.deck-meeting,#wall,.badge-photo,.s-tasks,.s-ava,.s-status,.title-card,.deck-why,.duty-band,.duty-btn,.deck-duty';
            for(var y=10;y<innerHeight;y+=14)for(var x=10;x<innerWidth;x+=14){
              var st=document.elementsFromPoint(x,y).filter(function(n){return n.closest&&!n.closest('.boot')});
              if(st.length<3)continue;
              if(st.some(function(n){return n.closest(sel)}))continue;
              try{if(window.__deckHit&&window.__deckHit(x,y))continue}catch(e){}
              return x+','+y}
            return ''})()
            """;
        var raw = Str(await web.CoreWebView2.ExecuteScriptAsync(js));
        if (raw.Length == 0) return "no-blank-spot";
        var xy = raw.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var hit = await ClickDeckAtAsync(xy[0], xy[1]);
        return hit.Length == 0 ? "nothing" : hit;
    }

    async Task<bool> WaitBoardAsync(string? kind, int seconds = 8)
    {
        for (int i = 0; i < seconds * 10; i++)
        {
            bool ok = kind == null ? board == null && !boardBusy : board is { IsDisposed: false, Visible: true } && board.Kind == kind && !boardBusy;
            if (ok) return true;
            await Task.Delay(100);
        }
        return false;
    }

    async Task<string> BoardJsAsync(string script) => board == null ? "no-board" : Str(await board.RunAsync(script));

    // MARK: 存图

    static string ShotsDir => Path.Combine(Paths.SupportDir, "shots");

    static async Task<byte[]> CaptureAsync(CoreWebView2? core)
    {
        if (core == null) return Array.Empty<byte>();
        try
        {
            using var stream = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            return stream.ToArray();
        }
        catch { return Array.Empty<byte>(); }
    }

    // 工卡和伸出的板拼成一张图：灰底，每个窗口按自己的形状画（工卡底下先画毛玻璃，板子先画底色），位置和屏幕上一样。
    async Task<string> SaveSceneAsync(string name)
    {
        try
        {
            Directory.CreateDirectory(ShotsDir);
            var deckPng = await CaptureAsync(web.CoreWebView2);
            var b = board is { IsDisposed: false, Visible: true } ? board : null;
            var boardPng = b != null ? await CaptureAsync(b.Core) : Array.Empty<byte>();
            var area = b != null ? Rectangle.Union(Bounds, b.Bounds) : Bounds;
            area.Inflate(24, 24);
            using var bmp = new Bitmap(area.Width, area.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(128, 128, 128));
                // 板子塞在卡背后的那一段已经从板子的形状里挖掉了，所以先画哪个都一样。
                DrawWindow(g, this, area, deckPng, frost);
                if (pin.Visible && design.Slot.Count >= 3)
                {
                    var saved = g.Save();
                    g.TranslateTransform(Left - area.Left, Top - area.Top);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using var slot = DeckDesign.PathOf(design.Slot, PxPerPoint);
                    PinOverlay.PaintSlot(g, slot, state.Pinned, false, PxPerPoint);
                    g.Restore(saved);
                }
                if (b != null) DrawWindow(g, b, area, boardPng, null);
            }
            var file = Path.Combine(ShotsDir, name + ".png");
            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            return Path.GetFileName(file);
        }
        catch (Exception ex) { return "failed:" + ex.GetType().Name; }
    }

    static void DrawWindow(Graphics g, Form form, Rectangle area, byte[] png, Bitmap? under)
    {
        int dx = form.Left - area.Left, dy = form.Top - area.Top;
        var saved = g.Save();
        using var clip = form.Region?.Clone() ?? new Region(new Rectangle(0, 0, form.Width, form.Height));
        clip.Translate(dx, dy);
        g.Clip = clip;
        if (under != null) g.DrawImageUnscaled(under, dx, dy);
        else { using var brush = new SolidBrush(form.BackColor); g.FillRectangle(brush, dx, dy, form.Width, form.Height); }
        if (png.Length > 0)
        {
            using var stream = new MemoryStream(png);
            using var image = Image.FromStream(stream);
            g.DrawImage(image, new Rectangle(dx, dy, form.Width, form.Height));
        }
        g.Restore(saved);
    }

    async Task<string> SaveFullShotAsync(string name)
    {
        if (full == null || full.IsDisposed) return "no-window";
        var (_, png) = await full.ProbeAsync();
        if (png.Length == 0) return "failed";
        Directory.CreateDirectory(ShotsDir);
        File.WriteAllBytes(Path.Combine(ShotsDir, name + ".png"), png);
        return name + ".png";
    }

    async Task<string> FullInfoAsync()
    {
        if (full == null || full.IsDisposed) return "full=none";
        var raw = await full.EvalAsync("'name=' + ((document.getElementById('badge-name')||{}).textContent||'') + ' design=' + (window.DECK_DESIGN ? window.DECK_DESIGN.skin || 'yes' : 'none') + ' ai=' + (window.__aiName||'') + ' bridge=' + !!(window.webkit && webkit.messageHandlers && webkit.messageHandlers.taskdeck)");
        return Str(raw);
    }

    // 菜单里现在有哪些项（不真的弹出菜单）：先走一遍“菜单要打开了”那一步，让各项按当前状态更新，再把文字列出来。打勾的前面带 ✓。
    string MenuDump()
    {
        try
        {
            typeof(ToolStripDropDown).GetMethod("OnOpening", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.Invoke(menu, new object[] { new System.ComponentModel.CancelEventArgs() });
        }
        catch { }
        static string One(ToolStripItem item) => item is ToolStripSeparator ? "—"
            : (item is ToolStripMenuItem { Checked: true } ? "✓" : "") + item.Text + (item.Available ? "" : "(不显示)")
              + (item is ToolStripMenuItem { HasDropDownItems: true } sub ? " {" + string.Join(" | ", sub.DropDownItems.Cast<ToolStripItem>().Select(One)) + "}" : "");
        return string.Join(" | ", menu.Items.Cast<ToolStripItem>().Select(One));
    }

    // MARK: 把工卡上每一格点一遍

    async Task TourAsync(List<string> lines)
    {
        string skin = design.Skin;
        lines.Add($"tour skin={skin} layer={design.Layer} board_tuck={design.BoardTuck} board_inset={design.BoardInset} shot={await SaveSceneAsync($"{skin}-0-deck")}");

        // 点在不管事的地方：什么都不开。
        var blank = await ClickBlankAsync();
        await Task.Delay(1200);
        lines.Add($"tour_blank hit={blank} board={(board == null ? "none" : board.Kind)} full={(full == null ? "none" : "open")} {(blank == "nothing" && board == null && full == null ? "PASS" : "FAIL")}");

        int step = 1;
        foreach (var kind in new[] { "todo", "recap", "daily", "meeting" })
        {
            var hit = await ClickDeckAsync(".deck-" + kind);
            // “回顾”那一格只在有回顾可看的时候才显示在卡上；没显示就没处点，直接把板子伸出来看样子。
            bool direct = kind == "recap" && hit == "hidden";
            if (direct) { await ToggleBoardAsync(kind); hit = kind; }
            bool opened = await WaitBoardAsync(kind);
            await Task.Delay(1500);
            // 每日总结、会议纪要：把第一块点开，看展开后的样子。
            if (kind == "daily") { await BoardJsAsync("var n=document.querySelector('.rc.can');n&&n.click();'ok'"); await Task.Delay(1200); }
            if (kind == "meeting") { await BoardJsAsync("var n=document.querySelector('.mt-title');n&&n.click();'ok'"); await Task.Delay(1200); }
            var info = await BoardJsAsync("document.querySelector('.head').textContent.trim().replace(/\\s+/g,' ') + ' items=' + document.querySelectorAll('.item').length + ' open=' + document.querySelectorAll('.rc.open,.mt.open').length");
            lines.Add($"tour_{kind} hit={hit} opened={Low(opened)} size={board?.Width}x{board?.Height} head=[{info}] shot={await SaveSceneAsync($"{skin}-{step}-{kind}")} {(hit == kind && opened ? "PASS" : "FAIL")}{(direct ? "（卡上这一格没显示，没走点击，直接伸出的）" : "")}");
            step++;
        }

        // 随手记：点开、打一行字、存图；再点一下收回（收回时会存）。
        {
            var hit = await ClickDeckAsync(".deck-notebook");
            bool opened = await WaitBoardAsync("memo");
            await Task.Delay(1500);
            await BoardJsAsync("var p=document.getElementById('paper');p.focus();document.execCommand('insertText',false,'自检写的一行随手记');'ok'");
            await Task.Delay(600);
            var title = await BoardJsAsync("document.getElementById('mt').textContent + ' tabs=' + document.querySelectorAll('.tab').length + ' buttons=' + Array.from(document.querySelectorAll('#mb button')).map(function(b){return b.textContent}).join('/')");
            var shot = await SaveSceneAsync($"{skin}-5-memo");
            var again = await ClickDeckAsync(".deck-notebook");
            bool closed = await WaitBoardAsync(null);
            var saved = Memo.LoadPlain()?.Draft.Text ?? "";
            lines.Add($"tour_memo hit={hit} opened={Low(opened)} head=[{title}] shot={shot} second_click={again} closed={Low(closed)} saved=[{saved}] {(hit == "notebook" && opened && closed && saved == "自检写的一行随手记" ? "PASS" : "FAIL")}");
        }

        // 任务格子（或头像）：打开完整页面。
        {
            var hit = await ClickDeckAsync("#wall,.s-tasks");
            await Task.Delay(6000);
            bool shown = full is { IsDisposed: false, Visible: true };
            lines.Add($"tour_full hit={hit} shown={Low(shown)} {await FullInfoAsync()} shot={await SaveFullShotAsync($"{skin}-6-full")} {(hit == "full" && shown ? "PASS" : "FAIL")}");
            full?.Close();
            await Task.Delay(500);
        }

        // 状态块写着“等你”时点它：打开完整页面并滚到等你处理的那件事。
        {
            var big = Str(await web.CoreWebView2.ExecuteScriptAsync("(document.getElementById('tc-big')||{}).textContent||''")).Trim();
            var hit = await ClickDeckAsync(".s-status,.title-card");
            await Task.Delay(7000);
            bool shown = full is { IsDisposed: false, Visible: true };
            var where = shown ? Str(await full!.EvalAsync("'scrollY=' + Math.round(scrollY) + ' open_items=' + document.querySelectorAll('article.item[data-wait-id][data-status=\"open\"], #waiting-open > *').length")) : "";
            lines.Add($"tour_wait status=[{big}] hit={hit} shown={Low(shown)} {where} shot={await SaveFullShotAsync($"{skin}-7-wait")} {(big != "等你" ? "SKIP（状态块不是“等你”）" : hit == "wait" && shown ? "PASS" : "FAIL")}");
            full?.Close();
        }

        lines.Add("tour_menu " + MenuDump());
    }

    // MARK: 叫 AI 来修

    async Task EngineSelfTestAsync(List<string> lines, string mode)
    {
        if (!Paths.IsTestDir || !File.Exists(TestEnv("TASKDECK_AI_TOOL")) || !File.Exists(TestEnv("TASKDECK_MAIL_FIXTURE"))
            || !Directory.Exists(TestEnv("TASKDECK_HOME")) || !File.Exists(TestEnv("TASKDECK_SCHEDULED_FIXTURE")))
            throw new InvalidOperationException("切换自检需要临时数据、模拟任务、邮箱和助手。");
        void Check(bool ok, string what)
        {
            lines.Add($"engine_{mode} {what} {(ok ? "PASS" : "FAIL")}");
            if (!ok) throw new InvalidOperationException(what);
        }
        const string button = "document.querySelector('button.ctl[data-kind=\"fix\"]')";
        async Task MenuAsync(string current, string? pick)
        {
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
                await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    new JsonObject { ["type"] = type, ["x"] = 100, ["y"] = 100, ["button"] = "right", ["buttons"] = type == "mousePressed" ? 2 : 0, ["clickCount"] = 1 }.ToJsonString());
            for (int i = 0; i < 40 && !menu.Visible; i++) await Task.Delay(100);
            Check(menu.Visible, "right-click");
            engineMenu.ShowDropDown();
            await Task.Delay(400);
            var sub = engineMenu.DropDown;
            var choices = sub.Items.OfType<ToolStripMenuItem>().Where(x => x.Tag is AiEngine).ToList();
            Check(sub.Visible && choices.Count == 5 && choices.Single(x => x.Checked).Tag is AiEngine e && e.Id == current, "checked=" + current);
            if (pick == null)
            {
                Directory.CreateDirectory(ShotsDir);
                using var bmp = new Bitmap(menu.Width + sub.Width, Math.Max(menu.Height, sub.Height + engineMenu.Bounds.Top));
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.White);
                menu.DrawToBitmap(bmp, new Rectangle(Point.Empty, menu.Size));
                sub.DrawToBitmap(bmp, new Rectangle(menu.Width, engineMenu.Bounds.Top, sub.Width, sub.Height));
                bmp.Save(Path.Combine(ShotsDir, "engine-menu.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            else if (pick == "settings") sub.Items[sub.Items.Count - 1].PerformClick();
            else choices.Single(x => ((AiEngine)x.Tag!).Id == pick).PerformClick();
            menu.Close();
            if (pick == "codex")
            {
                for (int i = 0; i < 20 && await full!.EvalAsync(button + "?.disabled") != "true"; i++) await Task.Delay(30);
                Check(await full!.EvalAsync(button + "?.disabled") == "true", "old-repair-disabled");
            }
            for (int i = 0; i < 150 && checkingEngine != null; i++) await Task.Delay(100);
            Check(checkingEngine == null, "picked=" + (pick ?? "none"));
        }
        OpenFull();
        if (full == null) throw new InvalidOperationException("没有打开工作台");
        async Task LabelAsync(string who)
        {
            string label = "";
            for (int i = 0; i < 100; i++)
            {
                label = Str(await full.EvalAsync(button + "?.textContent || ''"));
                if (label.Contains(who)) break;
                await Task.Delay(150);
            }
            Check(label.Contains(who), "button=" + label);
        }
        if (mode == "switch")
        {
            await LabelAsync("Claude");
            await MenuAsync("claude", "codex");
            Check(config.AiEngine == "codex" && Config.Load().AiEngine == "codex", "saved");
            await LabelAsync("Codex");
            await MenuAsync("codex", "grok"); // 假工具对这一次试连返回失败
            Check(config.AiEngine == "codex" && Config.Load().AiEngine == "codex", "failed-trial-kept-codex");
            await LabelAsync("Codex");
            await MenuAsync("codex", "settings");
            Check(setupForm != null && await setupForm.CheckEngineAsync("codex", ShotsDir), "settings-step-03");
            setupForm!.Close();
            return;
        }
        await LabelAsync("Codex");
        await MenuAsync("codex", null);
        for (int i = 0; i < 100 && await full.EvalAsync("document.querySelector('#boot')?.hidden") != "true"; i++) await Task.Delay(150);
        await full.EvalAsync("for (let p = " + button + "; p; p = p.parentElement) if (p.tagName === 'DETAILS') p.open = true;true");
        await full.EvalAsync(button + ".scrollIntoView({block:'center'});true");
        await Task.Delay(700);
        Check(await full.EvalAsync("(()=>{let b=" + button + ",r=b.getBoundingClientRect();return !b.disabled && b.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))})()") == "true", "button-visible");
        await SaveFullShotAsync("engine-button");
        await full.EvalAsync(button + ".click();true");
        for (int i = 0; i < 30 && !Str(await full.EvalAsync("document.querySelector('.op-word')?.textContent || ''")).Contains("Codex"); i++)
            await Task.Delay(100);
        var running = Str(await full.EvalAsync("document.querySelector('.op-word')?.textContent || ''"));
        Check(running == "Codex 正在修", "running=" + running);
        await SaveFullShotAsync("engine-running");
        for (int i = 0; i < 150 && Repairs.Load().LastOrDefault()?.status != "done"; i++) await Task.Delay(100);
        Check(Repairs.Load().LastOrDefault() is { action_name: "叫 Codex 来修", status: "done" }, "codex-repair");
    }

    async Task FixSelfTestAsync(List<string> lines)
    {
        OpenFull();
        if (full == null) { lines.Add("fix_selftest full=none FAIL"); return; }
        const string count = "document.querySelectorAll('button.ctl[data-kind=\"fix\"]:not(.refix button)').length";
        // 第一次扫描在后台跑，等出错的任务和它的“叫 AI 来修”按钮出现。
        for (int i = 0; i < 80 && await full.EvalAsync(count) is "0" or "\"not-ready\""; i++) await Task.Delay(500);
        var label = Str(await full.EvalAsync("(function(){var b=document.querySelector('button.ctl[data-kind=\"fix\"]');return b?b.textContent+(b.disabled?' (disabled)':''):'none'})()"));
        lines.Add($"fix_button label=[{label}] {await FullInfoAsync()} shot={await SaveFullShotAsync("fix-0-before")}");
        if (label == "none") { lines.Add("fix_selftest button=none FAIL"); return; }

        // 点一下，然后每 0.2 秒看一次修理记录和网页，状态一变就记一行。
        async Task<List<string>> RoundAsync(string click, string tag)
        {
            var seen = new List<string>();
            int before = Repairs.Load().Count;
            await full!.EvalAsync(click);
            string last = "";
            for (int i = 0; i < 300; i++)
            {
                var rows = Repairs.Load();
                var row = rows.Count > before ? rows[^1] : null;
                var page = Str(await full.EvalAsync("'panel=' + document.querySelectorAll('.op[data-kind=\"fix\"]').length + ' result=[' + ((document.querySelector('.ctl-result')||{}).textContent||'') + ']'"));
                var deckBig = Str(await web.CoreWebView2.ExecuteScriptAsync("(document.getElementById('tc-big')||{}).textContent||''")).Trim();
                var now = $"file={(row == null ? "none" : row.status)} note=[{row?.note}] message=[{row?.message}] page: {page} deck=[{deckBig}]";
                if (now != last) { last = now; lines.Add($"fix_{tag} t={i * 0.2:0.0}s {now}"); seen.Add(row?.status ?? "none"); if (row?.status == "running" && !seen.Contains("shot")) { seen.Add("shot"); await SaveFullShotAsync($"fix-{tag}-running"); await SaveSceneAsync($"fix-{tag}-running-deck"); } }
                // 记录收尾以后再等网页跟上（重推是回到界面线程做的）。
                if (row != null && row.status != "running" && page.Contains("panel=0") && !page.Contains("result=[]")) break;
                await Task.Delay(200);
            }
            await Task.Delay(800);
            await SaveFullShotAsync($"fix-{tag}-after");
            return seen;
        }

        var first = await RoundAsync("document.querySelector('button.ctl[data-kind=\"fix\"]').click(); true", "1");
        // 没修好：写一段补充说明，点“带着这段话再修”。
        var refix = Str(await full.EvalAsync("(function(){var t=document.querySelector('textarea.refix-note');if(!t)return 'no-textarea';t.value='自检补充：先看日志最后十行';t.dispatchEvent(new Event('input',{bubbles:true}));var b=document.querySelector('.refix button.ctl');return b?(b.disabled?'disabled':'ready'):'no-button'})()"));
        lines.Add($"fix_refix_box {refix}");
        var second = refix == "ready" ? await RoundAsync("document.querySelector('.refix button.ctl').click(); true", "2") : new List<string>();
        var final = Repairs.Load();
        bool pass = first.Contains("running") && first.Contains("failed") && second.Contains("running") && second.Contains("done")
            && final.Count == 2 && final[1].note == "自检补充：先看日志最后十行";
        lines.Add($"fix_selftest first=[{string.Join(">", first.Where(s => s != "shot"))}] second=[{string.Join(">", second.Where(s => s != "shot"))}] records={final.Count} {(pass ? "PASS" : "FAIL")}");
    }

    // MARK: 忽略

    async Task IgnoreSelfTestAsync(List<string> lines)
    {
        OpenFull(); await Task.Delay(6000);
        if (full == null) { lines.Add("ignore_selftest full=none FAIL"); return; }
        const string waitingOnDeck = "(document.getElementById('tc-big')||{}).textContent||''";
        var before = Str(await web.CoreWebView2.ExecuteScriptAsync(waitingOnDeck)).Trim();
        int listed = (JsonNode.Parse(lastPushed)?["waiting"] as JsonArray)?.Count ?? -1;
        var action = TestEnv("TASKDECK_IGNORE_SELFTEST") == "done" ? "done" : "ignore";
        var label = action == "done" ? "标为已完成" : "忽略";
        var clicked = Str(await full.EvalAsync($"(function(){{var b=Array.from(document.querySelectorAll('button.choice')).find(x=>x.textContent.includes('{label}'));if(!b)return 'no-button';var p=b.closest('details');if(p)p.open=true;b.click();return 'clicked'}})()"));
        await Task.Delay(2500);
        var after = Str(await web.CoreWebView2.ExecuteScriptAsync(waitingOnDeck)).Trim();
        int listedAfter = (JsonNode.Parse(lastPushed)?["waiting"] as JsonArray)?.Count ?? -1;
        var saved = Ignored.Load();
        bool pass = clicked == "clicked" && saved.Count == 1 && saved.Values.Single().EndsWith(" " + action) && listedAfter == listed - 1;
        lines.Add($"ignore_selftest action={action} {clicked} deck_before=[{before}] deck_after=[{after}] waiting_before={listed} waiting_after={listedAfter} ignored=[{string.Join(",", saved.Keys)}] shot={await SaveFullShotAsync("ignore-after")} {(pass ? "PASS" : "FAIL")}");
        var statusFile = TestEnv("TASKDECK_STATUS");
        if (statusFile != null && Path.GetFullPath(statusFile).StartsWith(Paths.SupportDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var next = JsonNode.Parse(File.ReadAllText(statusFile))!.AsObject();
            next["waiting"]![0]!["id"] = "wait-2";
            var temporary = statusFile + ".new";
            File.WriteAllText(temporary, next.ToJsonString());
            File.Move(temporary, statusFile, true);
            await Task.Delay(1400);
            bool watched = (JsonNode.Parse(lastPushed)?["waiting"] as JsonArray)?.OfType<JsonObject>().Any(x => (string?)x["id"] == "wait-2") == true;
            lines.Add($"status_watch_selftest atomic_replace_updated={(watched ? "true" : "false")} {(watched ? "PASS" : "FAIL")}");
        }
    }

    // MARK: 删会议纪要、删每日总结（照苹果版同名自检）

    async Task MeetingDeleteSelfTestAsync(List<string> lines)
    {
        // 软皮肤（苹果风、Loopy）看得见的那格在 #soft 里，数字是 .num；EVA 的是 .readout-number。先找看得见的那一格。
        const string cell = "(document.querySelector('#soft .deck-meeting .num')||document.querySelector('.deck-meeting .readout-number')||{}).textContent||''";
        int filesBefore = Recap.Meetings().Count;
        var cellBefore = Str(await web.CoreWebView2.ExecuteScriptAsync(cell));
        await ToggleBoardAsync("meeting"); await Task.Delay(2000);
        var first = await BoardJsAsync("(document.querySelector('.mt-title')||{}).textContent||''");
        await BoardJsAsync("var n=document.querySelector('.mdel');n&&n.click();'ok'");
        await Task.Delay(3500);
        var shown = await BoardJsAsync("document.querySelectorAll('.mt').length + ' ' + ((document.querySelector('.head b')||{}).textContent||'')");
        var cellAfter = Str(await web.CoreWebView2.ExecuteScriptAsync(cell));
        var left = Recap.Meetings();
        bool pass = left.Count == filesBefore - 1 && left.All(m => (string?)m["title"] != first) && shown == $"{left.Count} {left.Count}" && cellAfter.Trim() == left.Count.ToString();
        lines.Add($"meeting_delete_selftest deleted=[{first}] board=[{shown}] cell={cellBefore.Trim()}>{cellAfter.Trim()} files={filesBefore}>{left.Count} shot={await SaveSceneAsync("meeting-delete-after")} {(pass ? "PASS" : "FAIL")}");
    }

    async Task DailyDeleteSelfTestAsync(List<string> lines)
    {
        const string shownJs = "document.querySelectorAll('.rc,.rq').length+' days, '+document.querySelectorAll('.rc ul li').length+' notes, open='+document.querySelectorAll('.rc.open').length";
        await ToggleBoardAsync("daily"); await Task.Delay(2000);
        var start = await BoardJsAsync(shownJs);
        await BoardJsAsync("var n=document.querySelector('.rc.can');n&&n.click();'ok'"); await Task.Delay(1500);
        // 删第一天的第一条重点：板子重画以后那一天还是展开的。
        await BoardJsAsync("var n=document.querySelector('.rc ul .del');n&&n.click();'ok'"); await Task.Delay(3500);
        var afterNote = await BoardJsAsync(shownJs);
        // 再把第二天整天删掉。
        var secondDay = await BoardJsAsync("(function(){var d=document.querySelectorAll('.rc-head .del')[1];if(!d)return '';var date=d.getAttribute('data-date');d.click();return date})()");
        await Task.Delay(3500);
        var afterDay = await BoardJsAsync(shownJs);
        string marker = "";
        try { marker = (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(Paths.SupportDir, "recap", secondDay, "day.json")))?["status"] ?? ""; } catch { }
        lines.Add($"daily_delete_selftest start=[{start}] after_note=[{afterNote}] deleted_day={secondDay} after_day=[{afterDay}] day_file_status={marker} shot={await SaveSceneAsync("daily-delete-after")}");
    }
}
