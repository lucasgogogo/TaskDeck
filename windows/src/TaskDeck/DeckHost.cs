using System.Text.Json.Nodes;

namespace TaskDeck;

// 网页（工卡、完整页面、伸出板）发给程序的消息怎么处理，以及换皮肤。
// 照苹果版 main.swift 的 userContentController(didReceive:) / handleDeckRequest / deleteDaily / deleteMeeting / pushMeetingState /
// makeSkinMenu / pickSkin。重开工卡用 SetupForm.cs 里的 RelaunchAfterSetup。
sealed partial class DeckForm
{
    // 设置框（SetupForm）里要用到别的模块的三处，在这里接上真的。前两处是静态的：第一次启动的设置框在工卡之前就打开，
    // 所以 Program.cs 在弹它之前先调这个；第三处（工卡自己是不是正在下载转文字工具）要等工卡建好，在构造函数里接。
    public static void WireSetupHooks()
    {
        // 第 06 步的邮箱清单：经典 Outlook 里的邮箱。存进设置的是邮箱的名字（Mail.Check 按名字找）；读不到时把原因抛出去，设置框原样显示。
        SetupForm.Mailboxes ??= () =>
        {
            var (list, problem) = Mail.Accounts();
            if (problem != null) throw new InvalidOperationException(problem);
            return list.Select(a => (a.Name, a.Address.Length > 0 && !a.Address.Equals(a.Name, StringComparison.OrdinalIgnoreCase) ? $"{a.Name}（{a.Address}）" : a.Name)).ToList();
        };
        // 第 08 步“让 AI 做皮肤”：和菜单里那一项一样，在选好的 AI 里开一个写好内容的对话（照苹果版 setup.swift 调 SkinMaker.open）。
        // 设置框里写的“想要的样子”一起带过去。对话开出来就算这一步做完；皮肤文件由用户和 AI 在对话里做。
        SetupForm.MakeSkin ??= (want, done) =>
        {
            try { SkinMaker.Open(SetupForm.MakeSkinEngine ?? Config.Load().AiEngine ?? "claude", want); done(null); }
            catch (Exception ex) { done(ex.Message); }
        };
    }

    static string Txt(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    // 工卡页面和完整页面发来的 {type:'host', handler, body}。
    void OnHostMessage(string handler, JsonNode? body)
    {
        if (IsDisposed) return;
        switch (handler)
        {
            case "taskdeck": if (body is JsonObject request) HandleDeckRequest(request); break;
            case "todo": _ = HandleTodoAsync(body, null); break;
            case "waitingSaved": Push(true); break;
        }
    }

    // 完整页面上的按钮（照苹果版 handleDeckRequest）：去 AI 回信、忽略、设置、叫 AI 来修。
    void HandleDeckRequest(JsonObject body)
    {
        // 邮件的“回复”和所有的“忽略”归邮件模块（DeckMail.cs）：忽略记进 ignored.json 并马上重推，工卡上的“等你 N”跟着变。
        if (HandleMailRequest(body)) return;
        string type = Txt(body["type"]), id = Txt(body["id"]);
        if (type == "settings") { OpenSetup(); return; }
        // 叫 AI 来修：接的是现成状态文件时不在这里修。
        if (type != "request" || id.Length == 0 || Snapshot.UsesStatusFile(config) || body["data"] is not JsonObject data || Txt(data["action"]) != "fix") return;
        if (checkingEngine != null) { EngineNotice($"正在试连 {checkingEngine.Name}，请在连通后再点修复。"); return; }
        var taskId = Txt(data["task_id"]);
        if (taskId.Length == 0) return;
        JsonObject? task = null;
        try
        {
            task = (JsonNode.Parse(Snapshot.All(config, scan: false))?["projects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .SelectMany(p => (p["tasks"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()).FirstOrDefault(t => Txt(t["id"]) == taskId);
        }
        catch { }
        if (task == null || Repairs.Running(taskId)) return;
        var note = Txt(data["note"]).Trim();
        if (note.Length > 2000) note = note[..2000];
        // 跑完（在后台线程上回调）回到界面线程重新推一次，网页上的“正在修”换成结果。
        Repairs.Start(id, (JsonObject)task.DeepClone(), config.AiEngine ?? "claude", note.Length == 0 ? null : note, () => OnUi(() => Push(true)));
        Push(true);
    }

    // MARK: 伸出板和待办的消息（todo 处理器）

    readonly HashSet<string> dailyOpenDates = new();   // 每日总结板上哪几天是展开的
    readonly HashSet<string> meetingOpen = new();      // 会议纪要板上哪几份是展开的

    // 字符串是待办的编号（打勾 / 取消）；对象是 {resize} {meetingOpen,open} {meetingDelete} {dailyOpen,open} {dailyDelete} {focus} {add} {memo}。
    // from：是哪块板发来的（工卡或完整页面发来的是 null）。
    async Task HandleTodoAsync(JsonNode? node, BoardForm? from)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var id))
        {
            if (id.Length == 0) return;
            try { TodoStore.Toggle(id); } catch (Exception ex) { Notice.Show("待办没存上：" + ex.Message); }
            PushTodo();
            Push(true);
            return;
        }
        if (node is not JsonObject o) return;
        if (o["memo"] != null) { if (memo != null && from != null) await memo.HandleAsync(o); return; }
        // 回顾板 / 每日总结板 / 会议纪要板展开或收起一块后，板子跟着变高变矮。
        if (o["resize"] != null) { await RefitBoardAsync(); return; }
        if (o["meetingOpen"] is JsonValue mo && mo.TryGetValue<string>(out var key))
        {
            if (o["open"] is JsonValue ov && ov.TryGetValue<bool>(out var on) && on) meetingOpen.Add(key); else meetingOpen.Remove(key);
            return;
        }
        if (o["meetingDelete"] is JsonObject md)
        {
            if (md["date"] is JsonValue && md["from"] is JsonValue && md["title"] is JsonValue) DeleteMeeting(Txt(md["date"]), Txt(md["from"]), Txt(md["title"]));
            return;
        }
        if (o["dailyOpen"] is JsonValue dv && dv.TryGetValue<string>(out var date))
        {
            if (o["open"] is JsonValue ov && ov.TryGetValue<bool>(out var on) && on) dailyOpenDates.Add(date); else dailyOpenDates.Remove(date);
            return;
        }
        if (o["dailyDelete"] is JsonObject dd)
        {
            if (Txt(dd["date"]) is { Length: > 0 } day)
                DeleteDaily(day, dd["index"] is JsonValue iv && iv.TryGetValue<double>(out var n) ? (int)n : null, dd["text"] is JsonValue ? Txt(dd["text"]) : null);
            return;
        }
        // 点了 ＋：板子要能接键盘，先把它变成当前窗口。
        if (o["focus"] != null) { (from ?? board)?.Activate(); return; }
        if (o["add"] is JsonValue add && add.TryGetValue<string>(out var text))
        {
            try { TodoStore.Add(text); } catch (Exception ex) { Notice.Show("待办没存上：" + ex.Message); }
            PushTodo();
            Push(true);
            if (board != null && board.Kind == "todo" && !boardBusy)
            {
                boardBusy = true;
                try { await FillBoardAsync("todo", false); } finally { FinishBoardChange(); }
            }
        }
    }

    // 删完以后让工卡和网页马上跟上（照苹果版 recapChanged）：文件已经由 Recap.DeleteDaily / DeleteMeeting 改好
    // （接现成状态文件的电脑，那份文件里的 recap 也改了），这里重推一次，开着的板子会原地刷新（见 AfterPush）。
    void RecapChanged()
    {
        PushMeeting();
        Push(true);
    }

    // 真删：整天删掉时每日总结清空、只留“已删”记号，这一天的每小时回顾也一起删；删一条时从文件里去掉那一条。卡上马上消失。
    void DeleteDaily(string date, int? index, string? text)
    {
        if (Recap.DeleteDaily(config, date, index, text)) RecapChanged();
    }

    // 真删：从那天的 meetings.json 里去掉这一份，并记下“删改过”；网页那份也跟着没有。
    void DeleteMeeting(string date, string from, string title)
    {
        if (!Recap.DeleteMeeting(config, date, from, title)) return;
        meetingOpen.Remove(BoardHtml.MeetingKey(date, from, title));
        RecapChanged();
    }

    // 工卡上“会议纪要”那一格的数字（照苹果版 pushMeetingState）。
    void PushMeeting()
    {
        if (!ready || web.CoreWebView2 == null) return;
        int count = 0;
        try { count = Recap.Meetings().Count; } catch { }
        _ = web.CoreWebView2.ExecuteScriptAsync($"window.__meetingCount = {count}; window.__meetingPaint && window.__meetingPaint(); true");
    }

    // MARK: 换皮肤

    // “换皮肤”那一栏：三套自带的加上自己做的，现在用的打勾；下面是“让 AI 帮我做一个”和“打开皮肤文件夹”。每次打开菜单时重排。
    void FillSkinMenu(ToolStripMenuItem skinItem)
    {
        var all = DeckDesign.AllSkins();
        var currentId = config.Skin ?? DeckDesign.DefaultSkin;
        var current = all.Any(s => s.Id == currentId) ? all.First(s => s.Id == currentId) : DeckDesign.Skins[0];
        skinItem.Text = $"换皮肤（现在：{current.Name}）";
        skinItem.DropDownItems.Clear();
        foreach (var skin in all)
        {
            var item = new ToolStripMenuItem($"{skin.Name}　{skin.Note}") { Checked = skin.Id == current.Id };
            var id = skin.Id;
            item.Click += (_, _) => PickSkin(id);
            skinItem.DropDownItems.Add(item);
        }
        skinItem.DropDownItems.Add(new ToolStripSeparator());
        skinItem.DropDownItems.Add($"让 {Ai.Engine(config.AiEngine)?.Name ?? "AI"} 帮我做一个自己的皮肤…", null, (_, _) => SkinMaker.Open(config.AiEngine ?? "claude"));
        skinItem.DropDownItems.Add("打开自己做的皮肤的文件夹", null, (_, _) => OpenSkinsFolder());
    }

    // 换皮肤：记下选的皮肤，然后把工卡重开一次（窗口的大小、形状、毛玻璃都跟着皮肤变）。正在录音时先问一句，因为重开会停下录音。
    void PickSkin(string id)
    {
        if (id == (config.Skin ?? DeckDesign.DefaultSkin)) return;
        if (recorder.IsRecording && Notice.Show("换皮肤要把工卡重开一次，录音会先停下并存好。换完后要接着录，再点一次“录音”。\n\n点“是”停下录音并换皮肤，点“否”先不换。",
                "正在录音", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try { config = Config.Load(); config.Skin = id; config.Save(); }
        catch (Exception ex) { Notice.Show("皮肤没有记下来：" + ex.Message); return; }
        // 重开用设置框那边的同一个办法（SetupForm.cs 的 RelaunchAfterSetup）。“换皮肤自检”这个开关不带给新开的那一张，免得来回重开。
        Environment.SetEnvironmentVariable("TASKDECK_SKIN_SWITCH_SELFTEST", null);
        RelaunchAfterSetup();
    }

    void OpenSkinsFolder()
    {
        try
        {
            Directory.CreateDirectory(DeckDesign.UserSkinsDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DeckDesign.UserSkinsDir) { UseShellExecute = true });
        }
        catch (Exception ex) { Notice.Show("皮肤文件夹打不开：" + ex.Message); }
    }
}
