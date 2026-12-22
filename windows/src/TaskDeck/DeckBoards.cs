using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace TaskDeck;

// 工卡下沿伸出的板：待办、回顾、每日总结、会议纪要、随手记（照苹果版 toggleBoard / fillBoard / refitBoard / boardEdges）。
// 网页发来的消息在 DeckHost.cs 里处理。
sealed partial class DeckForm
{
    CoreWebView2Environment? webEnv;
    BoardForm? board;
    MemoController? memo;
    bool boardBusy;

    float BoardPxPerPoint => PxPerPoint;

    // 板子的左右边：工卡外轮廓最下沿那条边（点），左右再各缩进皮肤要求的那一点（board.inset，圆角卡的板子比卡窄一些）。
    (double Left, double Width, double Bottom) BoardEdges()
    {
        var outline = design.Outline;
        double bottomY = outline.Count > 0 ? outline.Max(p => p[1]) : design.Height;
        var edge = outline.Where(p => Math.Abs(p[1] - bottomY) < 0.5).Select(p => p[0]).ToList();
        double left = (edge.Count > 0 ? edge.Min() : 12) + design.BoardInset, right = (edge.Count > 0 ? edge.Max() : design.Width - 12) - design.BoardInset;
        return (left, right - left, bottomY);
    }

    // 板子上沿塞在工卡背后的那一段（board.tuck）：工卡盖住板子的那一块，换成板子自己的像素坐标（见 BoardForm.Cover）。
    // 算一次要把皮肤的图读一遍（Loopy），所以按“板子相对工卡的位置 + 缩放”记住，位置没变就用上次的。
    Region? boardCover;
    (int Dx, int Dy, float Scale) boardCoverKey;

    Region? BoardCover()
    {
        if (design.BoardTuck <= 0 || board == null || board.IsDisposed) return null;
        var key = (board.Left - Left, board.Top - Top, PxPerPoint);
        if (boardCover == null || key != boardCoverKey)
        {
            boardCover?.Dispose();
            boardCover = design.VisibleRegion(key.Item3, key.Item1 / (double)key.Item3, key.Item2 / (double)key.Item3);
            boardCoverKey = key;
        }
        return boardCover.Clone();
    }

    int BoardMaxHeight()
    {
        var screen = Screen.FromControl(this).WorkingArea;
        return (int)Math.Min(460 * deckScale * DeviceDpi / 96.0, Math.Max(160, screen.Height - 40));
    }

    void PlaceBoard()
    {
        if (board == null || board.IsDisposed) return;
        var (left, width, bottom) = BoardEdges();
        float s = BoardPxPerPoint;
        var before = (board.Left - Left, board.Top - Top, board.Width);
        board.Location = new Point(Left + (int)Math.Round(left * s), Top + (int)Math.Round((bottom - design.BoardTuck) * s) - 1);
        board.Width = (int)Math.Round(width * s);
        // 板子相对工卡的位置变了（刚摆上去、换了屏幕）：被工卡盖住的那一块要重算。只是跟着工卡挪时不用。
        if (design.BoardTuck > 0 && before != (board.Left - Left, board.Top - Top, board.Width)) board.ApplyShape();
    }

    JsonObject? CurrentRecap()
    {
        try { return JsonNode.Parse(lastPushed)?["recap"] as JsonObject; } catch { return null; }
    }

    // 点同一块再点一下就收回；开着一块时点另一块，原地换内容（随手记例外：先收再伸）。
    // openOnly：菜单里的“打开随手记”，已经开着就不收。
    public async Task ToggleBoardAsync(string kind, bool openOnly = false)
    {
        if (boardBusy || webEnv == null) return;
        if (compact) SetCompact(false);  // 右键菜单打开随手记时，先恢复原卡
        boardBusy = true;
        try
        {
            if (board != null && !board.IsDisposed)
            {
                var was = board.Kind;
                if (was == kind && openOnly) { board.Activate(); return; }
                if (was != kind && was != "memo" && kind != "memo") { await FillBoardAsync(kind, true); return; }
                // 随手记没存上就不收起：内容还在板子里，提示先复制出来。
                if (was == "memo" && memo != null && !await memo.CloseAsync()) { Notice.Show("随手记没保存成功，板子先不收起。把内容复制出来，或者过一会儿再收。"); return; }
                var closing = board;
                board = null; memo = null;
                await closing.AnimateHeightAsync(1, 350, true);
                closing.Close();
                if (was == kind) return;
                await Task.Delay(400);
            }
            board = new BoardForm(() => webEnv!, 0.5 * deckScale, design) { Cover = BoardCover };
            board.Message += OnBoardMessage;
            board.TopMost = state.Pinned && !yielding;
            // 工卡没钉住时贴在最底层；板子用完（失去焦点）也退回去，不浮在别的程序上面。
            var created = board;
            created.Deactivate += (_, _) => { if (!state.Pinned && !created.IsDisposed) Native.SetWindowPos(created.Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); };
            await FillBoardAsync(kind, true);
        }
        finally { FinishBoardChange(); }
    }

    async Task FillBoardAsync(string kind, bool animate)
    {
        var b = board;
        if (b == null || b.IsDisposed) return;
        if (kind == "todo" && !animate)
        {
            // 状态刷新不能重载正在输入的待办，也不能让藏起来的板子重新弹出。
            if (compact || await b.RunAsync("!!document.getElementById('addin')?.value") != "false" || b.IsDisposed) return;
        }
        var recap = CurrentRecap();
        string html;
        if (kind == "memo")
        {
            memo = new MemoController(script => b.RunAsync(script), PushMemoLock);
            html = MemoController.Html();
        }
        else html = kind == "recap" ? BoardHtml.RecapBoard(recap, !animate) : kind == "daily" ? BoardHtml.Daily(recap, !animate, dailyOpenDates)
            : kind == "meeting" ? BoardHtml.Meeting(!animate, meetingOpen) : BoardHtml.Todo(recap, !animate).Html;
        bool first = !b.Visible;
        if (first)
        {
            PlaceBoard();
            b.Height = BoardMaxHeight();   // 先按最大高度排版，量出内容多高
            b.Opacity = 0;
            b.Show(this);
        }
        await b.LoadAsync(kind, html);
        if (board != b) return;
        int target;
        if (kind == "memo")
        {
            target = (int)Math.Round(370 * deckScale * DeviceDpi / 96.0);
            await b.RunAsync($"window.__memoInit({memo!.InitialJson}); true");
        }
        else
        {
            await Task.Delay(250);
            var px = await b.MeasureAsync();
            target = Math.Min(BoardMaxHeight(), (int)Math.Ceiling(px * 0.5 * deckScale * DeviceDpi / 96.0));
        }
        if (board != b) return;
        if (first) { b.Height = 1; b.Opacity = 1; }
        await b.AnimateHeightAsync(target, animate ? 600 : 0, false);
        if (kind == "memo" && !Paths.IsTestDir) { b.Activate(); await b.RunAsync("document.getElementById('paper')&&!document.getElementById('ed').hidden&&document.getElementById('paper').focus(); true"); }
    }

    async Task RefitBoardAsync()
    {
        var b = board;
        if (b == null || b.IsDisposed || b.Kind == "memo" || boardBusy) return;   // 正在换内容时不插手，免得打断它的动画
        var px = await b.MeasureAsync();
        await b.AnimateHeightAsync(Math.Min(BoardMaxHeight(), (int)Math.Ceiling(px * 0.5 * deckScale * DeviceDpi / 96.0)), 300, false);
    }

    // 推完新数据后：开着的待办、回顾、每日总结、会议纪要板原地重画（随手记不刷，免得冲掉正在打的字）。
    void AfterPush(bool force)
    {
        if (!force || board == null || board.IsDisposed || board.Kind == "memo" || boardBusy) return;
        var kind = board.Kind;
        _ = Task.Delay(500).ContinueWith(_ => BeginInvoke(async () =>
        {
            if (board == null || board.Kind != kind || boardBusy) return;
            boardBusy = true;
            try { await FillBoardAsync(kind, false); } finally { FinishBoardChange(); }
        }));
    }

    // 板子里的网页发来的消息。苹果版网页用 webkit.messageHandlers.todo.postMessage(x) 发；板子里垫的那一层原样转过来（见 BoardForm.Shim），
    // 包成 {type:'host', handler, body} 的也认。内容怎么处理见 DeckHost.cs 的 HandleTodoAsync。
    async void OnBoardMessage(BoardForm from, string json)
    {
        if (from != board) return;
        JsonNode? node;
        try { node = JsonNode.Parse(json); } catch { return; }
        if (node is JsonObject wrapped && wrapped["type"] is JsonValue tv && tv.TryGetValue<string>(out var type) && type == "host")
        {
            var handler = wrapped["handler"] is JsonValue hv && hv.TryGetValue<string>(out var name) ? name : "";
            if (handler != "todo") { OnHostMessage(handler, wrapped["body"]?.DeepClone()); return; }
            node = wrapped["body"];
        }
        try { await HandleTodoAsync(node, from); }
        catch (Exception ex) { Diagnostics += $"board_message_error={ex.GetType().Name} "; }
    }

    void PushMemoLock()
    {
        if (!ready || web.CoreWebView2 == null) return;
        _ = web.CoreWebView2.ExecuteScriptAsync($"window.__memoLocked = {(Memo.Locked ? "true" : "false")}; window.__memoPaint && window.__memoPaint(); true");
    }

    void PushTodo()
    {
        if (!ready || web.CoreWebView2 == null) return;
        var script = TodoStore.Script();
        _ = web.CoreWebView2.ExecuteScriptAsync(script + " true");
        full?.RunScript(script);
    }

    // 退出程序时随手记开着：先存好再关。
    bool memoSavedOnExit;

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        // 关机、注销时不拦（拦了系统会弹“阻止关机”）；随手记停手 1.5 秒就自动存过了。
        if (memo != null && !memoSavedOnExit && e.CloseReason != CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            memoSavedOnExit = true;
            if (!await memo.CloseAsync())
            {
                memoSavedOnExit = false;
                Notice.Show("随手记没保存成功，程序先不退出。把内容复制出来，或者过一会儿再退出。");
                return;
            }
            memo = null;
            Close();
            return;
        }
        base.OnFormClosing(e);
    }

    // MARK: 自检（门禁保证只在临时文件夹里跑）。都照苹果版的开关名；Windows 版做完会把板子截图存进临时文件夹并退出。

    async Task BoardSelfTestsAsync()
    {
        string? Env(string k) => Environment.GetEnvironmentVariable(k);
        string? kind = Env("TASKDECK_OPEN_TODO") != null ? "todo" : Env("TASKDECK_OPEN_RECAP") != null ? "recap" : Env("TASKDECK_OPEN_DAILY") != null ? "daily"
            : Env("TASKDECK_OPEN_NOTEBOOK") != null ? "memo" : Env("TASKDECK_OPEN_MEETING") != null ? "meeting" : null;
        bool todoTick = Env("TASKDECK_TODO_SELFTEST") != null, todoAdd = Env("TASKDECK_TODO_ADD_SELFTEST") != null, untick = Env("TASKDECK_TODO_UNTICK_SELFTEST") != null;
        bool memoFlow = Env("TASKDECK_MEMO_FLOW") != null;
        if (Env("TASKDECK_COMPACT_SELFTEST") != null) { await CompactSelfTestAsync(); return; }
        if (Env("TASKDECK_UI_SELFTEST") != null) { await UiSelfTestAsync(); return; }
        if (HostSelfTestWanted) { await HostSelfTestsAsync(); return; }
        if (kind == null && !todoTick && !todoAdd && !untick && !memoFlow) return;
        await Task.Delay(6000);
        var lines = new List<string>();
        try
        {
            if (kind != null) { await ToggleBoardAsync(kind); await Task.Delay(1500); lines.Add($"open_{kind} shown={(board?.Visible == true).ToString().ToLower()} height={board?.Height}"); }
            // 照苹果版：TASKDECK_OPEN_MEETING=open 再把第一份点开。
            if (kind == "meeting" && Env("TASKDECK_OPEN_MEETING") == "open" && board != null) { await board.RunAsync("var n=document.querySelector('.mt-title');n&&n.click();true"); await Task.Delay(1200); }
            if (todoTick)
            {
                await ToggleBoardAsync("todo"); await Task.Delay(1500);
                var clicked = Str(await board!.RunAsync("var n=document.querySelector('.todo[data-id]'); n && n.click(); n ? n.querySelector('span').textContent : 'none'"));
                await Task.Delay(1000);
                lines.Add($"todo_selftest clicked={clicked} saved=[{string.Join(",", TodoStore.ReadDone().Keys.OrderBy(k => k, StringComparer.Ordinal))}]");
            }
            if (todoAdd)
            {
                await ToggleBoardAsync("todo"); await Task.Delay(1500);
                var step = Str(await board!.RunAsync("document.querySelector('.addbtn').click(); var i=document.getElementById('addin'); i.value='自测加的一条'; i.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'})); 'rowHidden=' + document.querySelector('.addrow').hidden + ' handler=' + (window.webkit && webkit.messageHandlers && !!webkit.messageHandlers.todo)"));
                await Task.Delay(2500);
                var shown = Str(await board!.RunAsync("Array.from(document.querySelectorAll('.todo span')).map(function(n){return n.textContent}).join(' / ')"));
                lines.Add($"todo_add_selftest step1={step} saved=[{string.Join(",", TodoStore.ReadManual().Select(i => i.What))}] shown={shown}");
            }
            if (untick)
            {
                await ToggleBoardAsync("todo"); await Task.Delay(1500);
                const string read = "document.querySelector('#stats > .readout:nth-child(2) .readout-number').textContent";
                var before = Str(await web.CoreWebView2.ExecuteScriptAsync(read));
                var clicked = Str(await board!.RunAsync("var n=document.querySelector('.todo.done[data-id]'); n && n.click(); n ? 'clicked' : 'none'"));
                await Task.Delay(3000);
                var after = Str(await web.CoreWebView2.ExecuteScriptAsync(read));
                lines.Add($"todo_untick_selftest before={before} {clicked} after={after}");
            }
            if (memoFlow) lines.Add(await MemoFlowAsync());
            if (board != null) await SaveBoardShotAsync(board.Kind);
        }
        catch (Exception ex) { lines.Add("board_selftest error=" + ex.GetType().Name + ":" + ex.Message); }
        Directory.CreateDirectory(Paths.SupportDir);
        foreach (var line in lines) { Cli.Out(line); File.AppendAllText(Path.Combine(Paths.SupportDir, "diag.txt"), line + "\n"); }
        Close();
    }

    static string Str(string raw) { try { return JsonSerializer.Deserialize<string>(raw) ?? ""; } catch { return raw; } }

    // 界面自检（TASKDECK_UI_SELFTEST）：把清单里不走网页的几个入口真开一遍并截图——
    // 完整工作台、管理任务列表里的“重新扫描”、改今天的上下班时间窗口、托盘左键弹菜单用的那一步。
    async Task UiSelfTestAsync()
    {
        await Task.Delay(6000);
        var lines = new List<string>();
        void Shot(Form f, string name)
        {
            try { using var bmp = new Bitmap(f.Width, f.Height); f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(Path.Combine(Paths.SupportDir, name), System.Drawing.Imaging.ImageFormat.Png); } catch { }
        }
        try
        {
            // 1. 完整工作台：打开、名字对上、截图
            OpenFull(); await Task.Delay(5000);
            if (full != null) { var (name, png) = await full.ProbeAsync(); if (png.Length > 0) File.WriteAllBytes(Path.Combine(Paths.SupportDir, "ui-full.png"), png); lines.Add($"ui_full shown={full.Visible.ToString().ToLower()} name={name} expected={Identity.CurrentName(config)} shot={png.Length > 0}"); full.Close(); }
            // 2. 管理任务列表：点“重新扫描”，等结果
            ManageTasks(); await Task.Delay(800);
            if (taskList != null)
            {
                var again = taskList.Controls.OfType<FlowLayoutPanel>().SelectMany(p => p.Controls.OfType<Button>()).FirstOrDefault(b => b.Text == "重新扫描");
                again?.PerformClick();
                for (int i = 0; i < 60 && again is { Enabled: false }; i++) await Task.Delay(500);
                var note = taskList.Controls.OfType<Label>().FirstOrDefault()?.Text ?? "";
                var count = taskList.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<CheckedListBox>()).FirstOrDefault()?.Items.Count ?? -1;
                Shot(taskList, "ui-tasklist.png");
                lines.Add($"ui_rescan button={again != null} done={again?.Enabled == true} items={count} note={note.Replace('\n', ' ')}");
                taskList.Close();
            }
            // 3. 改今天的上下班时间：窗口能打开、带着今天的时段（不保存）
            using (var edit = new EditDutyForm(Attendance.EditText(Attendance.Load(), Toronto.Day(DateTimeOffset.Now))))
            {
                edit.Show(); await Task.Delay(800); Shot(edit, "ui-editduty.png");
                lines.Add($"ui_editduty shown={edit.Visible.ToString().ToLower()}"); edit.Close();
            }
            // 3b. 欢迎页、改名字、忘了下班：只打开截图看排版（不点保存）
            foreach (var (f, file) in new (Form, string)[] { (new WelcomeForm(config), "ui-welcome.png"), (new NameForm(Identity.CurrentName(config)), "ui-name.png"), (new ForgottenEndForm("11月22日", "09:02"), "ui-forgot.png") })
            {
                using (f) { f.Show(); await Task.Delay(800); Shot(f, file); f.Close(); }
            }
            lines.Add("ui_dialogs shown=true");
            // 4. 托盘左键：.NET 里弹菜单的那一步存在
            var show = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            lines.Add($"ui_tray_left_click method={(show != null).ToString().ToLower()} menu_items={menu.Items.Count} rescan_item={menu.Items.OfType<ToolStripItem>().Any(i => i.Text == "重新扫描自动任务").ToString().ToLower()}");
        }
        catch (Exception ex) { lines.Add("ui_selftest error=" + ex.GetType().Name + ":" + ex.Message); }
        Directory.CreateDirectory(Paths.SupportDir);
        foreach (var line in lines) { Cli.Out(line); File.AppendAllText(Path.Combine(Paths.SupportDir, "diag.txt"), line + "\n"); }
        Close();
    }

    // 随手记流程（照苹果版 TASKDECK_MEMO_FLOW）：打字、取名、换签、粗体、加密码、上锁、输错、输对、去掉密码。
    async Task<string> MemoFlowAsync()
    {
        await ToggleBoardAsync("memo"); await Task.Delay(1500);
        var b = board!;
        async Task<string> Js(string s) => Str(await b.RunAsync(s));
        async Task Wait(int ms = 700) => await Task.Delay(ms);
        await Js("var p=document.getElementById('paper');p.focus();document.execCommand('insertText',false,'第一条的内容');'ok'");
        await Js("document.getElementById('act').click();'ok'"); await Wait();
        await Js("var n=document.getElementById('nm');n.value='测试标签';n.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'}));'ok'"); await Wait(1200);
        var notesAfterName = Memo.LoadPlain()!.Notes.Select(n => n.Name).ToList();
        await Js("document.querySelectorAll('.tab')[0].click();'ok'"); await Wait();
        await Js("var p=document.getElementById('paper');p.focus();document.execCommand('insertText',false,'草稿里的字');var r=document.createRange();r.setStart(p.firstChild,0);r.setEnd(p.firstChild,2);var s=getSelection();s.removeAllRanges();s.addRange(r);document.execCommand('bold');'ok'"); await Wait(2200);
        var draftHtml = Memo.LoadPlain()!.Draft.Html ?? "";
        await Js("document.querySelectorAll('.tab')[1].click();'ok'"); await Wait();
        var reopened = await Js("document.getElementById('paper').innerText");
        await Js("document.querySelectorAll('.tab')[0].click();'ok'"); await Wait();
        var boldKept = await Js("document.getElementById('paper').innerHTML");
        // 加密码 → 设密码 → 文件变成加密的
        await Js("document.querySelector('#mb button').click();'ok'"); await Wait();
        await Js("document.getElementById('sp1').value='abcd1234';document.getElementById('sp2').value='abcd1234';document.getElementById('spok').click();'ok'"); await Wait(2500);
        bool encrypted = Memo.Locked && !File.Exists(Memo.PlainFile) && !File.ReadAllText(Memo.EncryptedFile).Contains("第一条");
        // 上锁 → 输错 → 输对
        await Js("document.querySelector('#mb button').click();'ok'"); await Wait(2500);
        var lockedTitle = await Js("document.getElementById('mt').textContent");
        await Js("document.getElementById('unpw').value='wrong';document.getElementById('unok').click();'ok'"); await Wait(2500);
        var wrongHint = await Js("document.getElementById('unhint').textContent");
        await Js("document.getElementById('unpw').value='abcd1234';document.getElementById('unok').click();'ok'"); await Wait(2500);
        var tabsAfterUnlock = await Js("Array.from(document.querySelectorAll('.tab')).map(function(t){return t.textContent}).join('/')");
        // 去掉密码 → 回到明文
        await Js("document.querySelectorAll('#mb button')[1].click();'ok'"); await Wait(1500);
        bool plainAgain = !Memo.Locked && Memo.LoadPlain()?.Notes.Count == 1;
        bool pass = notesAfterName.SequenceEqual(new[] { "测试标签" }) && reopened.Trim() == "第一条的内容" && draftHtml.Contains("<b>草稿</b>") && boldKept.Contains("<b>草稿</b>")
            && encrypted && lockedTitle == "随手记 · 已上锁" && wrongHint == "密码不对，再试一次" && tabsAfterUnlock == "草稿/测试标签" && plainAgain;
        return $"memo_flow notes=[{string.Join(",", notesAfterName)}] reopened={reopened.Trim()} bold_saved={draftHtml.Contains("<b>草稿</b>").ToString().ToLower()} bold_kept_after_reopen={boldKept.Contains("<b>草稿</b>").ToString().ToLower()} encrypted={encrypted.ToString().ToLower()} locked_title={lockedTitle} wrong_hint={wrongHint} after_unlock={tabsAfterUnlock} plain_again={plainAgain.ToString().ToLower()} {(pass ? "PASS" : "FAIL")}";
    }

    // 把板子截一张图存进临时文件夹，统一检查时看样子。
    async Task SaveBoardShotAsync(string kind)
    {
        if (board?.Core == null) return;
        try
        {
            using var stream = new MemoryStream();
            await board.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            File.WriteAllBytes(Path.Combine(Paths.SupportDir, $"board-{kind}.png"), stream.ToArray());
        }
        catch { }
    }
}
