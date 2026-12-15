using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TaskDeck;

// 第一次打开的设置框（照苹果版 setup.swift）。
// 从上往下八步：01 名字、02 照片（可不选）、03 背后接哪个 AI、04 这台电脑上的自动任务（只看）、05 录音和转文字工具（可以不开）、
// 06 接哪个邮箱（可以不接）、07 邮件怎么提醒（选了邮箱才有）、08 皮肤。
// 选了 AI 要先装好它的命令行工具、登录，并试连成功，才能点“完成”。以后从菜单再打开时就是“设置”，原来那家 AI 算已连通，不用再试。
// 设置框是一个普通窗口里的网页（web\setup.html），样子和工卡一致；按钮通过 webkit.messageHandlers.setup 叫本程序做事。
sealed class SetupForm : Form
{
    // —— 留给别的模块接的口子。没接时给出合理的空结果，设置框照常能用。 ——
    // 第 06 步：这台电脑上经典 Outlook 里的邮箱。Id 是存进设置 mail_account 的值，Name 是给人看的名字。
    // 读不到时抛异常，异常的文字会原样显示在设置框里（文字里带 “Outlook” 时旁边多一个“打开 Outlook”按钮）。
    public static Func<List<(string Id, string Name)>>? Mailboxes;
    // 第 08 步：让 AI 做一个皮肤。第一个参数是用户写的“想要的样子”；做完（或没做成）调第二个参数，null 是成功，否则是原因。
    // 可以在任何线程上回调。用哪家 AI 看 MakeSkinEngine（设置还没保存时，设置框里选的那家可能和 config 里的不一样）。
    public static Action<string, Action<string?>>? MakeSkin;
    public static string? MakeSkinEngine { get; private set; }

    // 点了“完成 / 保存”、设置已经存盘以后调用。参数：皮肤变了（窗口形状要跟着变，工卡得重开一次）。
    public Action<bool>? OnFinished;
    public bool Finished { get; private set; }

    const string Host = "deck.taskdeck";
    const int DesignWidth = 880, DesignHeight = 820;   // 苹果版窗口的大小（点）

    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly Config config;
    readonly bool settings;                 // 已经设置过：这次是“设置”，按钮是“取消 / 保存”
    readonly string skinBefore;
    readonly Dictionary<string, bool> tested = new();   // 哪家 AI 试连成功了
    string? chosenPhoto;                    // 这次新选的照片（原文件）；点“完成”时才存进设置
    string lastMic = "";
    bool pageReady;
    bool focusEngine;
    string? pendingEngine;

    // 自检（门禁名单里的 TASKDECK_SETUP_SELFTEST，必须带临时数据文件夹）：不动真鼠标，由程序自己在网页里点一遍。
    // 自检时不打开 PowerShell、不碰剪贴板、不打开系统设置、不下载，只把“本来要做什么”记进临时文件夹。
    static string? SelfTest => Environment.GetEnvironmentVariable("TASKDECK_SETUP_SELFTEST");
    static bool DryRun => !string.IsNullOrWhiteSpace(SelfTest);

    // 什么时候第一次打开自动弹（照苹果版）：还没设置过；接现成状态文件（status_file）的电脑不弹；
    // 带别的自检开关运行时不弹（那些测试要直接看到工卡）。
    public static bool ShouldShow(Config config)
    {
        if (config.SetupDone == true || config.LoadProblem != null) return false;
        if (!string.IsNullOrWhiteSpace(config.StatusFile)) return false;
        if (DryRun) return true;
        return !SelfTestGate.Keys.Any(k => Environment.GetEnvironmentVariable(k) != null);
    }

    // 不用弹设置框的电脑（见上）：照苹果版直接记成“已设置”，默认接 Claude。自检时只改内存里的，不写文件。
    public static void MarkSkipped(Config config)
    {
        if (config.SetupDone == true || config.LoadProblem != null) return;
        config.AiEngine ??= "claude";
        config.SetupDone = true;
        if (SelfTestGate.Keys.Any(k => Environment.GetEnvironmentVariable(k) != null)) return;
        try { config.Save(); } catch { }
    }

    // 第一次打开：先弹设置框，填完才出工卡（照苹果版）。返回 false 是点了“退出”，程序不往下开工卡。
    public static bool RunFirstBoot()
    {
        using var form = new SetupForm(Config.Load());
        Application.Run(form);
        return form.Finished;
    }

    public SetupForm(Config config)
    {
        this.config = config;
        settings = config.SetupDone == true;
        skinBefore = config.Skin ?? DeckDesign.DefaultSkin;
        if (settings && config.AiEngine is { Length: > 0 } engine) tested[engine] = true;
        Text = settings ? "TaskDeck 设置" : "TaskDeck 初次设置";
        // 苹果版的窗口没有标题栏上的字和按钮，只能点框里的“退出 / 取消 / 完成”来关；按住空白处能拖。
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = !DryRun;
        StartPosition = FormStartPosition.Manual;
        BackColor = LookColor(DeckDesign.Look(skinBefore));
        web.DefaultBackgroundColor = BackColor;
        Controls.Add(web);
        DpiChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(() => ApplySize(false)); };
        // 去“设置”里开了麦克风再回来：窗口一回到前面就重看一遍，不用再点按钮。
        Activated += (_, _) => { if (pageReady && MicState() is var mic && mic != lastMic) Call($"window.onMic({Json.Str(lastMic = mic)})"); };
    }

    // 自检时窗口放在屏幕外面，不抢正在用的窗口。
    protected override bool ShowWithoutActivation => DryRun;

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // 无边框窗口也要圆角和阴影（Windows 11）；老系统不认这个设置，忽略就行。
        int round = 2;   // DWMWCP_ROUND
        try { Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4); } catch { }
        ApplySize(true);
        try { await StartWebAsync(); }
        catch (Exception ex)
        {
            Notice.Show("设置框的网页显示组件（Microsoft Edge WebView2 Runtime）启动失败。\n\n请先安装微软的 WebView2 Runtime，再重新打开 TaskDeck。\n\n详细原因：" + ex.Message, "TaskDeck", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Close();
        }
    }

    // 大小照苹果版 880×820 点，按这块屏幕的缩放换成像素；屏幕放不下就缩到工作区里（里面的网页自己能滚）。
    void ApplySize(bool center)
    {
        var area = Screen.FromPoint(center ? Cursor.Position : Location).WorkingArea;
        double s = DeviceDpi / 96.0;
        int w = Math.Min((int)Math.Round(DesignWidth * s), area.Width - 16), h = Math.Min((int)Math.Round(DesignHeight * s), area.Height - 16);
        if (DryRun) { Bounds = new Rectangle(-32000, -32000, w, h); return; }
        if (center) Bounds = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
        else Size = new Size(w, h);
    }

    static Color LookColor(string? look) => look switch
    {
        "apple" => Color.FromArgb(237, 237, 245),
        "loopy" => Color.FromArgb(255, 219, 232),
        _ => Color.Black,
    };

    // MARK: 网页

    async Task StartWebAsync()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Paths.WebViewDataDir);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = Environment.GetEnvironmentVariable("TASKDECK_DEVTOOLS") == "1";
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Paths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebScripts.Bridge);
        // 苹果版把开头的数据直接写进网页；这里在网页打开前放进一个变量。
        await core.AddScriptToExecuteOnDocumentCreatedAsync($"window.__SETUP_INITIAL = {Initial().ToJsonString()};");
        core.WebMessageReceived += OnWebMessage;
        // 网页里只有本程序自己的这一页，不许跳到别处。
        core.NavigationStarting += (_, args) => { if (!args.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) args.Cancel = true; };
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess || pageReady) return;
            pageReady = true;
            PushWhisper(); // 网页加载期间也可能刚好下载完。
            if (focusEngine) FocusEngine(pendingEngine);
            if (DryRun) _ = SelfTestAsync();
        };
        core.Navigate($"https://{Host}/setup.html");
    }

    JsonObject Initial()
    {
        var engines = new JsonArray();
        foreach (var e in Ai.Engines) engines.Add(new JsonObject { ["id"] = e.Id, ["name"] = e.Name, ["note"] = e.Note, ["install"] = e.Install, ["login"] = e.Login });
        var done = new JsonArray();
        foreach (var id in tested.Where(p => p.Value).Select(p => p.Key)) done.Add(id);
        return new JsonObject
        {
            ["name"] = Identity.CurrentName(config), ["engine"] = config.AiEngine ?? "", ["engines"] = engines,
            ["avatar"] = DataUrl(config.AvatarPath) ?? "",
            ["mic"] = lastMic = MicState(), ["whisper"] = WhisperState(), ["mailAccount"] = config.MailAccount ?? "", ["mailMode"] = config.MailMode ?? "important",
            ["tested"] = done, ["skin"] = skinBefore, ["settings"] = settings, ["skins"] = SkinList(),
        };
    }

    public void FocusEngine(string? engineId)
    {
        if (!pageReady) { pendingEngine = engineId; focusEngine = true; return; }
        var pick = Ai.Engine(engineId) is { } engine
            ? $"document.querySelector('#engines [data-id=\"{engine.Id}\"]')?.click();" : "";
        Call(pick + "document.getElementById('engines')?.closest('.step')?.scrollIntoView({block:'center'});");
    }

    void Call(string script)
    {
        if (IsDisposed || web.CoreWebView2 == null) return;
        try { _ = web.CoreWebView2.ExecuteScriptAsync(script); } catch { }
    }

    // 后台线程做完事，回界面线程。窗口已经关了就算了。
    void OnUi(Action action)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (!IsDisposed) action(); }); } catch { }
    }

    // 第 08 步每个皮肤的小样图（web\skins\previews\ 下，苹果版用真程序出的图缩小的）。自己做的皮肤没有小样图。
    static JsonArray SkinList()
    {
        var list = new JsonArray();
        foreach (var (id, name, note) in DeckDesign.AllSkins())
        {
            var preview = File.Exists(Path.Combine(Paths.WebDir, "skins", "previews", id + ".jpg")) ? $"skins/previews/{id}.jpg" : "";
            list.Add(new JsonObject { ["id"] = id, ["name"] = name, ["note"] = note, ["look"] = DeckDesign.Look(id), ["preview"] = preview });
        }
        return list;
    }

    // 图片文件 → 网页能直接显示的 data: 地址。读不到、太大（超过 5MB）就当没有。
    static string? DataUrl(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var file = new FileInfo(Environment.ExpandEnvironmentVariables(path));
            if (!file.Exists || file.Length > 5 * 1024 * 1024) return null;
            var bytes = File.ReadAllBytes(file.FullName);
            string type = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? "png"
                : bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "jpeg"
                : bytes.Length > 2 && bytes[0] == 0x47 && bytes[1] == 0x49 ? "gif"
                : bytes.Length > 1 && bytes[0] == 0x42 && bytes[1] == 0x4D ? "bmp" : "";
            return type.Length == 0 ? null : $"data:image/{type};base64,{Convert.ToBase64String(bytes)}";
        }
        catch { return null; }
    }

    // MARK: 麦克风、转文字工具

    // Windows 不会像 macOS 那样给桌面程序弹“要不要用麦克风”：开关在“设置 → 隐私和安全性 → 麦克风”，这里只读那几个开关。
    // granted 开着；denied 关着（整台电脑、这个账户、或“允许桌面应用访问麦克风”任何一个关了）；ask 读不出来。
    public static string MicState()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        static string? Read(Microsoft.Win32.RegistryKey root, string path)
        {
            try { using var k = root.OpenSubKey(path); return k?.GetValue("Value") as string; } catch { return null; }
        }
        var machine = Read(Microsoft.Win32.Registry.LocalMachine, key);
        var user = Read(Microsoft.Win32.Registry.CurrentUser, key);
        var desktop = Read(Microsoft.Win32.Registry.CurrentUser, key + @"\NonPackaged");
        if (new[] { machine, user, desktop }.Any(v => string.Equals(v, "Deny", StringComparison.OrdinalIgnoreCase))) return "denied";
        if (string.Equals(user, "Allow", StringComparison.OrdinalIgnoreCase) || string.Equals(desktop, "Allow", StringComparison.OrdinalIgnoreCase)) return "granted";
        return "ask";
    }

    static JsonObject WhisperState()
    {
        var state = WhisperDownload.Current.State;
        bool model = Whisper.HasModel;
        return new JsonObject
        {
            ["bin"] = Whisper.Exe() != null, ["model"] = model, ["busy"] = state.Busy,
            ["progress"] = state.Progress, ["problem"] = state.Problem, ["folder"] = Whisper.Folder,
            ["saved"] = model ? 0 : Whisper.SavedBytes, ["size"] = Whisper.ModelBytes,
            ["invalid"] = !model && File.Exists(Whisper.ModelFile)
        };
    }

    void PushWhisper()
    {
        if (pageReady) Call($"window.onWhisper({WhisperState().ToJsonString()})");
    }

    void OnWhisperChanged() => OnUi(PushWhisper);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WhisperDownload.Current.Changed += OnWhisperChanged;
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        WhisperDownload.Current.Changed -= OnWhisperChanged;
        base.OnHandleDestroyed(e);
    }

    // MARK: 网页发来的事

    void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        JsonObject? msg;
        try { msg = JsonNode.Parse(args.WebMessageAsJson) as JsonObject; } catch { return; }
        if ((string?)msg?["type"] == "drag")
        {
            // 交给系统去拖窗口（和拖标题栏一样）。
            Native.ReleaseCapture();
            Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
            return;
        }
        if ((string?)msg?["type"] != "host" || (string?)msg["handler"] != "setup" || msg["body"] is not JsonObject body) return;
        // 推到下一轮再处理：有的动作会弹对话框，不在浏览器的事件里开嵌套消息循环。
        BeginInvoke(() => { if (!IsDisposed) Dispatch(body); });
    }

    static string Str(JsonObject body, string key) => body[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    void Dispatch(JsonObject body)
    {
        var action = Str(body, "action");
        var engineId = Str(body, "engine");
        if (DryRun) Log("action " + action + (engineId.Length > 0 ? " " + engineId : ""));
        switch (action)
        {
            case "check":
            {
                // 看这家 AI 的命令行工具装了没有。
                var engine = Ai.Engine(engineId);
                Task.Run(() => engine != null && Ai.Locate(engine) != null).ContinueWith(t => OnUi(() =>
                    Call($"window.onCheck({new JsonObject { ["engine"] = engineId, ["installed"] = t.Status == TaskStatus.RanToCompletion && t.Result, ["tested"] = tested.GetValueOrDefault(engineId) }.ToJsonString()})")));
                break;
            }
            case "install": case "login":
            {
                if (Ai.Engine(engineId) is not { } engine) return;
                // 登录时用找到的那个程序的完整路径：装在个人文件夹里的工具，新开的 PowerShell 里不一定能直接找到它。
                var login = engine.Login;
                if (action == "login" && Ai.Locate(engine) is { } path && login.StartsWith(engine.Tool, StringComparison.Ordinal))
                    login = "& " + Quote(path) + login[engine.Tool.Length..];
                OpenTerminal(action == "install" ? engine.Install : login, $"{engine.Name} {(action == "install" ? "安装" : "登录")}", action);
                break;
            }
            case "copy":
                if (DryRun) { Log("copy " + Str(body, "text")); break; }
                try { if (Str(body, "text") is { Length: > 0 } text) Clipboard.SetText(text); } catch { }
                break;
            case "test":
                tested[engineId] = false;
                Task.Run(() => { try { return Ai.Test(engineId); } catch (Exception ex) { return new Ai.Result(false, "", "没跑起来：" + ex.Message); } })
                    .ContinueWith(t => OnUi(() =>
                    {
                        tested[engineId] = t.Result.Ok;
                        Call($"window.onTest({new JsonObject { ["engine"] = engineId, ["ok"] = t.Result.Ok, ["problem"] = t.Result.Problem ?? "" }.ToJsonString()})");
                    }));
                break;
            case "photo":
            {
                // 自检时不开选文件的对话框，直接用消息里给的测试图片。
                var file = DryRun ? Str(body, "path") : AvatarPicker.Ask(this);
                if (string.IsNullOrEmpty(file)) return;
                // 先只看能不能打开、给网页一张预览；点“完成”时才复制进工卡自己的文件夹（原图以后挪走也不影响）。
                try
                {
                    using var picture = Identity.Load(file);
                    using var stream = new MemoryStream();
                    picture.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    chosenPhoto = file;
                    Call($"window.onPhoto({new JsonObject { ["src"] = "data:image/png;base64," + Convert.ToBase64String(stream.ToArray()) }.ToJsonString()})");
                }
                catch (Exception ex)
                {
                    var why = ex is InvalidDataException && ex.Message.StartsWith("图片") ? ex.Message + "，换一张小一点的" : "这个文件不是能打开的图片（支持 png、jpg、bmp、gif）";
                    if (DryRun) Log("photo-error " + why); else Notice.Show(why);
                }
                break;
            }
            case "finish":
                Finish(body, engineId);
                break;
            case "look":
                // 设置框换了样子：窗口底色跟着换（网页还没画出来、拖动时露出来的就是这个颜色）。
                BackColor = LookColor(Str(body, "look"));
                web.DefaultBackgroundColor = BackColor;
                break;
            case "scan":
                ScanTasks();
                break;
            case "makeSkin":
            {
                // 第 08 步：让选好的 AI 照用户写的那句话做一个皮肤。
                if (!tested.GetValueOrDefault(engineId)) return;
                void Done(string? error) => OnUi(() =>
                {
                    Call($"window.onSkinMade({new JsonObject { ["error"] = error ?? "" }.ToJsonString()})");
                    if (error == null) Call($"window.onSkins({SkinList().ToJsonString()})");
                });
                if (MakeSkin == null) { Done("这个版本还不能让 AI 做皮肤。"); return; }
                MakeSkinEngine = engineId;
                try { Directory.CreateDirectory(DeckDesign.UserSkinsDir); MakeSkin(Str(body, "want").Trim(), Done); }
                catch (Exception ex) { Done(ex.Message); }
                break;
            }
            case "skins":
                Call($"window.onSkins({SkinList().ToJsonString()})");
                break;
            case "mic":
                // 苹果版这里弹系统的麦克风询问。Windows 没有这个询问：已经开着就直接报开着，否则打开“设置”里麦克风那一页。
                if (MicState() != "granted") OpenUri("ms-settings:privacy-microphone");
                Call($"window.onMic({Json.Str(lastMic = MicState())})");
                break;
            case "micSettings":
                OpenUri("ms-settings:privacy-microphone");
                break;
            case "wInstall": case "wModel":
                if (DryRun) Log("whisper-download (dry run, nothing downloaded)");
                else WhisperDownload.Current.Start();
                break;
            case "wPause":
                WhisperDownload.Current.Pause();
                break;
            case "wCheck":
                PushWhisper();
                break;
            case "mailboxes":
                // 第 06 步：读经典 Outlook 里的邮箱。
                Task.Run(() =>
                {
                    var list = new JsonArray();
                    try
                    {
                        foreach (var (id, name) in Mailboxes?.Invoke() ?? new())
                            list.Add(new JsonObject { ["id"] = id, ["name"] = name.Length > 0 ? name : id, ["address"] = id != name && name.Length > 0 ? id : "" });
                    }
                    catch (Exception ex) { return new JsonObject { ["list"] = new JsonArray(), ["problem"] = ex.Message }; }
                    return new JsonObject { ["list"] = list, ["problem"] = list.Count == 0 ? (Mailboxes == null ? "这个版本还不能读 Outlook 里的邮箱。" : "经典 Outlook 里还没有邮箱。先在 Outlook 里登录你的邮箱，再点一次。") : "" };
                }).ContinueWith(t => OnUi(() => Call($"window.onMailboxes({t.Result.ToJsonString()})")));
                break;
            case "automationSettings":
                // 苹果版是打开“自动化”权限那一页。Windows 没有这项权限：读不到邮箱多半是经典 Outlook 没开，所以改成把 Outlook 打开。
                OpenUri("outlook.exe");
                break;
            case "quit":
                // 第一次设置时点“退出”：什么都不存，程序也不往下开工卡。
                Close();
                break;
            case "cancel":
                // 装好以后再打开是“设置”：点“取消”只关掉这个框，什么都不改，工卡照常开着。
                Close();
                break;
        }
    }

    // 打开“设置”里的某一页，或者一个程序。打不开就算了。
    void OpenUri(string target)
    {
        if (DryRun) { Log("open " + target); return; }
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    // 第 04 步：马上扫一遍这台电脑上的三类任务，只给名字和数量。
    void ScanTasks()
    {
        Task.Run(() =>
        {
            var groups = new (string Id, string Name, bool CanTell)[] { ("local", "本机定时任务", true), ("claude", "Claude 定时任务", false), ("codex", "Codex 自动任务", false) };
            JsonArray? projects = null;
            try { projects = JsonNode.Parse(Scanner.Cached(true))?["projects"] as JsonArray; } catch { }
            var rows = new JsonArray();
            foreach (var (id, name, canTell) in groups)
            {
                var names = new JsonArray();
                var project = projects?.OfType<JsonObject>().FirstOrDefault(p => (string?)p["id"] == id);
                foreach (var task in (project?["tasks"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    // “这一类没扫成功”是扫描器垫的一行说明，不是任务，不算数。
                    if (((string?)task["id"] ?? "").StartsWith("scan-failed:")) continue;
                    names.Add((string?)task["name"] ?? (string?)task["id"] ?? "");
                }
                rows.Add(new JsonObject { ["name"] = name, ["count"] = names.Count, ["canTell"] = canTell, ["tasks"] = names });
            }
            return rows;
        }).ContinueWith(t => OnUi(() => Call($"window.onTasks({(t.Status == TaskStatus.RanToCompletion ? t.Result : new JsonArray()).ToJsonString()})")));
    }

    // 点了“完成 / 保存”：把选的结果写进 config.json（字段和苹果版一样），再告诉工卡。
    void Finish(JsonObject body, string engineId)
    {
        var name = Str(body, "name").Trim();
        if (name.Length == 0 || !tested.GetValueOrDefault(engineId)) return;   // 页面上也挡着；这里再挡一次
        var fresh = Config.Load();   // 设置框开着的时候，别处（右键菜单）可能改过设置：以文件里现在的为准，只盖这几项
        if (fresh.LoadProblem != null) { Notice.Show("没有存进去：" + fresh.LoadProblem); return; }
        try
        {
            // 照片先存：存不进去（磁盘满、图片坏了）就留在设置框里，别的也不写。
            if (chosenPhoto != null && Identity.SetAvatar(fresh, chosenPhoto) is string error) { Notice.Show(error); return; }
            fresh.AiEngine = engineId;
            var account = Str(body, "mailAccount").Trim();
            fresh.MailAccount = account.Length == 0 ? null : account;
            fresh.MailMode = account.Length == 0 ? null : Str(body, "mailMode") == "all" ? "all" : "important";
            var skin = Str(body, "skin");
            if (DeckDesign.AllSkins().Any(s => s.Id == skin)) fresh.Skin = skin;
            fresh.SetupDone = true;
            Identity.SetName(fresh, name);   // 按名字的规矩收拾一遍（去换行、最长 20 个字），并把上面几项一起存盘
        }
        catch (Exception ex) { Notice.Show("没有存进去：" + ex.Message); return; }
        Finished = true;
        bool skinChanged = (fresh.Skin ?? DeckDesign.DefaultSkin) != skinBefore;
        Hide();
        try { OnFinished?.Invoke(skinChanged); } catch { }
        Close();
    }

    // MARK: 在 PowerShell 窗口里跑安装、登录

    static string Quote(string text) => "'" + text.Replace("'", "''") + "'";

    // 打开一个 PowerShell 窗口跑一条命令：用户自己看着它装、自己在里面登录。本程序不经手任何密码。
    void OpenTerminal(string command, string title, string kind)
    {
        var script = TerminalScript(command, title, kind);
        try
        {
            if (DryRun)
            {
                Directory.CreateDirectory(Paths.SupportDir);
                File.WriteAllText(Path.Combine(Paths.SupportDir, $"setup-terminal-{kind}.ps1"), script, new UTF8Encoding(true));
                return;
            }
            var file = Path.Combine(Path.GetTempPath(), $"taskdeck-{Guid.NewGuid().ToString("N")[..8]}.ps1");
            File.WriteAllText(file, script, new UTF8Encoding(true));   // 带 BOM：Windows 自带的 PowerShell 5.1 才按 UTF-8 读，中文不乱码
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            foreach (var a in new[] { "-NoExit", "-NoLogo", "-ExecutionPolicy", "Bypass", "-File", file }) info.ArgumentList.Add(a);
            Process.Start(info);
        }
        catch (Exception ex) { Notice.Show("PowerShell 没打开：" + ex.Message + "\n\n可以点“复制”，自己打开 PowerShell 粘贴运行。"); }
    }

    // PowerShell 里跑的那段脚本（照苹果版 terminalScript）。kind：install（装 AI 工具）、login（登录）。
    // 全新的电脑上没有 npm：命令要用到它，就先把 Node.js 官方包装到个人文件夹里（不用管理员权限），再跑命令；
    // 跑完明说成了还是没成、下一步点哪里。写法只用 Windows 自带的 PowerShell 5.1 认识的。
    public static string TerminalScript(string command, string title, string kind)
    {
        var lines = new List<string>
        {
            "$Host.UI.RawUI.WindowTitle = " + Quote("TaskDeck · " + title),
            // 新开的 PowerShell 本来就带着系统的 PATH；这里只把工具常装的那几个个人文件夹补在前面（刚装完、PATH 还没刷新时也找得到）。
            "$env:Path = " + Quote(string.Join(";", Ai.SearchDirs().Except((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(d => d.Trim().Trim('"')), StringComparer.OrdinalIgnoreCase))) + " + ';' + $env:Path",
            "Write-Host " + Quote($"— {title} —"),
        };
        if (command.StartsWith("npm ", StringComparison.Ordinal))
            lines.Add("""
            if (-not (Get-Command npm -ErrorAction SilentlyContinue)) {
              Write-Host '这台电脑还没有 Node.js（npm 是它带的）。先装一份到你的个人文件夹，不用管理员密码，约 35 MB……'
              $arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
              $base = 'https://nodejs.org/dist/latest-v24.x'
              $tmp = Join-Path $env:TEMP ('taskdeck-node-' + [guid]::NewGuid().ToString('N'))
              try {
                [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
                $client = New-Object Net.WebClient
                $line = ($client.DownloadString("$base/SHASUMS256.txt") -split "`n") | Where-Object { $_ -match "win-$arch\.zip\s*$" } | Select-Object -First 1
                if (-not $line) { throw '没找到 Node.js 的 Windows 包' }
                $parts = $line.Trim() -split '\s+'
                $want = $parts[0]; $name = $parts[1]
                New-Item -ItemType Directory -Force $tmp | Out-Null
                $zip = Join-Path $tmp $name
                $client.DownloadFile("$base/$name", $zip)
                # 下载完对一遍官方给的校验值。
                if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $want.ToUpper()) { throw '下载的文件和官方的校验值对不上' }
                Expand-Archive $zip -DestinationPath $tmp
                $target = Join-Path $env:LOCALAPPDATA 'Programs\nodejs'
                New-Item -ItemType Directory -Force $target | Out-Null
                Copy-Item (Join-Path (Join-Path $tmp ($name -replace '\.zip$', '')) '*') $target -Recurse -Force
                $env:Path = "$target;$env:Path"
                Write-Host '✓ Node.js 装好了。'
              } catch {
                Write-Host "✗ Node.js 没下载成，多半是网络问题。（$_）"
              } finally {
                Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
              }
            }
            """);
        lines.Add("Write-Host " + Quote(command));
        if (kind == "login")
        {
            lines.Add(command);
            lines.Add("Write-Host");
            lines.Add("Write-Host " + Quote("登录完，回到工卡的设置框，点“试连”。"));
        }
        else
        {
            lines.Add("$global:LASTEXITCODE = 0; $ok = $false");
            lines.Add("try { " + command + "; $ok = $? -and ($LASTEXITCODE -eq 0) } catch { Write-Host $_ -ForegroundColor Red }");
            lines.Add("Write-Host");
            lines.Add("if ($ok) { Write-Host " + Quote("✓ 装好了。回到工卡的设置框，点“试连”。") + " } else { Write-Host " + Quote("✗ 没装成。把上面最后几行报错发给给你这个工卡的人。") + " }");
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    // MARK: 自检

    static void Log(string line)
    {
        try { Directory.CreateDirectory(Paths.SupportDir); File.AppendAllText(Path.Combine(Paths.SupportDir, "setup-selftest.txt"), line + "\n", new UTF8Encoding(false)); } catch { }
    }

    internal async Task<bool> CheckEngineAsync(string id, string dir)
    {
        if (!Paths.IsTestDir || !await Until("document.querySelector('#engines .engine[data-on]')?.dataset.id === " + Json.Str(id) + " && !!document.querySelector('#status .ok')")) return false;
        await Shot(dir, "engine-settings", null);
        return await Js("String(document.querySelector('#engines').getBoundingClientRect().bottom < window.innerHeight)") == "true";
    }

    async Task<string> Js(string script)
    {
        try
        {
            var raw = await web.CoreWebView2.ExecuteScriptAsync(script);
            try { return JsonSerializer.Deserialize<JsonElement>(raw) is { ValueKind: JsonValueKind.String } s ? s.GetString() ?? "" : raw; } catch { return raw; }
        }
        catch (Exception ex) { return "ERROR " + ex.GetType().Name; }
    }

    Task Tap(string selector) => Js($"(function(){{var n=document.querySelector({Json.Str(selector)}); if(n){{n.click(); return 'ok';}} return 'missing';}})()");

    // 等到网页里的一个条件成立（最多 seconds 秒）。
    async Task<bool> Until(string condition, int seconds = 20)
    {
        for (int i = 0; i < seconds * 5; i++)
        {
            if (await Js($"(function(){{try{{return ({condition})?'yes':'no';}}catch(e){{return 'no';}}}})()") == "yes") return true;
            await Task.Delay(200);
        }
        return false;
    }

    Task<string> TextOf(string selector) => Js($"(function(){{var n=document.querySelector({Json.Str(selector)}); return n ? n.innerText.replace(/\\s+/g,' ').trim() : 'missing';}})()");

    // 把第 index 步（0 起）滚到中间，存一张图。
    async Task Shot(string dir, string name, int? step)
    {
        if (step is int i) await Js($"document.querySelectorAll('.main .step')[{i}].scrollIntoView({{block:'center'}}); 'ok'");
        await Task.Delay(700);
        Directory.CreateDirectory(dir);
        using var stream = new FileStream(Path.Combine(dir, name + ".png"), FileMode.Create, FileAccess.Write);
        await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
    }

    // TASKDECK_SETUP_SELFTEST=walk：八步从头走到点“完成”，每步存一张图。=check：只选一家 AI、看装没装、试连，然后点“退出 / 取消”。
    // =save：（从工卡菜单打开的“设置”里）换成第三段写的皮肤，点“保存”。第二段（冒号后面）是要选哪家 AI，不写是 claude。
    async Task SelfTestAsync()
    {
        var parts = (SelfTest ?? "").Split(':');
        string mode = parts[0], engine = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "claude";
        var shots = Path.Combine(Paths.SupportDir, "setup-shots");
        try
        {
            await Task.Delay(1200);
            Log($"start mode={mode} engine={engine} settings={settings.ToString().ToLower()} dpi={DeviceDpi} client={ClientSize.Width}x{ClientSize.Height} inner={await Js("window.innerWidth+'x'+window.innerHeight+'@'+window.devicePixelRatio")}");
            Log("title " + await TextOf(".wrap > h1") + " | " + await TextOf(".wrap > .lead"));
            Log("look " + await Js("document.documentElement.getAttribute('data-look')") + " back=" + BackColor.Name);
            Log("progress0 " + await Js("window.__progress()"));
            if (mode == "model")
            {
                await Tap("#side-list [data-go='4']");
                await Task.Delay(500);
                await Tap("#whisper [data-run='wCheck']");
                await Task.Delay(300);
                Log("whisper " + await TextOf("#whisper"));
                Log("side " + await TextOf("#side-list [data-go='4']"));
                await Shot(shots, "model", 4);
                await Tap("#quit");
                return;
            }
            // 01 名字：先填上（带首尾空格，存盘时要去掉）。
            await Js("(function(){var n=document.getElementById('name'); n.value='  测试员小张  '; n.dispatchEvent(new Event('input',{bubbles:true})); return 'ok';})()");
            Log("progress1 " + await Js("window.__progress()"));
            // 03：选一家，看装没装；装了就试连。
            await Tap($".engine[data-id=\"{engine}\"]");
            await Until("!document.querySelector('#status .dots')");
            Log("check " + await TextOf("#status"));
            if (await Js("document.querySelector('#status [data-run=\"test\"]') ? 'yes' : 'no'") == "yes")
            {
                await Tap("#status [data-run=\"test\"]");
                await Task.Delay(300);
                await Until("!document.querySelector('#status .dots')", 200);
                Log("test " + await TextOf("#status"));
            }
            Log("why " + await TextOf("#why") + " finish_disabled=" + await Js("String(document.getElementById('finish').disabled)"));
            if (mode == "save")
            {
                // 从工卡菜单打开的“设置”：换一个皮肤（第三段写了的话），点“保存”。
                if (parts.Length > 2) { await Tap($"#skins [data-skin=\"{parts[2]}\"]"); await Task.Delay(400); }
                Log("save-title " + await TextOf(".wrap > h1") + " quit=" + await TextOf("#quit") + " finish=" + await TextOf("#finish"));
                await Shot(shots, "settings", null);
                await Tap("#finish");
                return;
            }
            if (mode != "walk")
            {
                await Shot(shots, "check-" + engine, 2);
                Log("progress " + await Js("window.__progress()"));
                await Tap("#quit");
                await Task.Delay(1500);
                if (!IsDisposed) Log("still-open-after-quit");   // 走到这里说明窗口没关
                return;
            }
            // 第 06、08 步要用别的模块的口子：还没人接时用假的，把网页这一侧走通。
            if (Mailboxes == null) Mailboxes = () => new() { ("zhang@example.com", "工作邮箱"), ("home@example.com", "home@example.com") };
            if (MakeSkin == null) MakeSkin = (want, done) => Task.Run(async () =>
            {
                await Task.Delay(800);
                File.WriteAllText(Path.Combine(DeckDesign.UserSkinsDir, "selftest-skin.json"), "{\"name\":\"自检做的皮肤\",\"base\":\"apple\"}", new UTF8Encoding(false));
                Log($"makeSkin want={want} engine={MakeSkinEngine}");
                done(null);
            });
            // 01 名字
            await Js("(function(){var n=document.getElementById('name'); n.value='  测试员小张  '; n.dispatchEvent(new Event('input',{bubbles:true})); return 'ok';})()");
            await Shot(shots, "step1", 0);
            await Js("window.scrollTo(0,0); 'ok'");
            await Shot(shots, "top-apple", null);
            // 02 照片
            var photo = Path.Combine(Paths.SupportDir, "selftest-photo.png");
            using (var bitmap = new Bitmap(300, 200))
            {
                using (var g = Graphics.FromImage(bitmap)) { g.Clear(Color.SteelBlue); using var brush = new SolidBrush(Color.Gold); g.FillEllipse(brush, 90, 40, 120, 120); }
                bitmap.Save(photo, System.Drawing.Imaging.ImageFormat.Png);
            }
            await Js($"webkit.messageHandlers.setup.postMessage({{action:'photo', path:{Json.Str(photo)}}}); 'ok'");
            Log("photo " + (await Until("document.getElementById('pic').style.backgroundImage.indexOf('data:image') >= 0") ? "shown" : "NOT shown"));
            await Shot(shots, "step2", 1);
            // 03：复制、打开 PowerShell（自检里只记下来，不真的开）
            await Shot(shots, "step3", 2);
            // 04 自动任务
            Log("scan " + (await Until("!document.querySelector('#groups .dots')", 60) ? await TextOf("#groups") : "TIMEOUT"));
            await Shot(shots, "step4", 3);
            // 05 录音
            Log("mic " + await TextOf("#mic"));
            Log("whisper " + await TextOf("#whisper"));
            await Shot(shots, "step5", 4);
            // 06 邮箱
            Log("boxes-before " + await TextOf("#box-status"));
            await Tap("#box-status [data-run=\"mailboxes\"]");
            await Until("document.getElementById('box-status').innerText.indexOf('找到') >= 0 || document.querySelector('#box-status [data-run=\"mailboxes\"]') && !document.querySelector('#box-status .dots')");
            Log("boxes " + await TextOf("#box-status") + " | " + await TextOf("#boxes"));
            Log("step7-hidden-before-pick " + await Js("document.getElementById('step7').style.display"));
            await Tap("#boxes [data-pick=\"box:zhang@example.com\"]");
            await Shot(shots, "step6", 5);
            // 07 提醒方式
            await Tap("#modes [data-pick=\"mode:all\"]");
            Log("modes " + await TextOf("#modes"));
            await Shot(shots, "step7", 6);
            // 08 皮肤：三个自带的各点一下（整个框跟着换样子），让 AI 做一个，最后选 Loopy。
            Log("skins " + await TextOf("#skins"));
            await Shot(shots, "step8", 7);
            foreach (var skin in new[] { "eva", "loopy" })
            {
                await Tap($"#skins [data-skin=\"{skin}\"]");
                await Task.Delay(500);
                Log($"look-{skin} " + await Js("document.documentElement.getAttribute('data-look')") + " back=" + BackColor.Name);
                await Shot(shots, "step8-" + skin, 7);
                await Js("window.scrollTo(0,0); 'ok'");
                await Shot(shots, "top-" + skin, null);
            }
            await Tap("#make-skin");
            await Js("(function(){var n=document.getElementById('make-want'); n.value='深蓝色，安静一点'; return 'ok';})()");
            await Tap("#make-go");
            await Until("document.querySelector('#skins [data-skin=\"selftest-skin\"]')", 15);
            Log("made " + await TextOf("#make-note") + " | " + await TextOf("#skins"));
            await Shot(shots, "step8-made", 7);
            // 03 的按钮：复制、打开 PowerShell 登录。只有“还没试连成功”的状态才有，这里另选一家没试过的来点。
            var other = Ai.Engines.First(e => e.Id != engine).Id;
            await Tap($".engine[data-id=\"{other}\"]");
            await Until("!document.querySelector('#status .dots')");
            Log("other " + await TextOf("#status") + " | why " + await TextOf("#why"));
            await Tap("#status [data-copy]");
            await Tap("#status [data-run=\"login\"]");
            await Shot(shots, "step3-other", 2);
            await Tap($".engine[data-id=\"{engine}\"]");
            await Until("!document.querySelector('#status .dots')");
            await Js("window.scrollTo(0,0); 'ok'");
            await Shot(shots, "top-final", null);
            Log("progress " + await Js("window.__progress()"));
            Log("side " + await TextOf(".side"));
            Log("overflow " + await Js("(function(){var bad=[]; document.querySelectorAll('.main *, .side *').forEach(function(n){ if(n.tagName==='CODE') return; if(n.scrollWidth>n.clientWidth+1 && getComputedStyle(n).overflowX!=='visible' && n.clientWidth>0) bad.push(n.tagName+'.'+n.className); }); return 'doc='+document.documentElement.scrollWidth+'/'+document.documentElement.clientWidth+' clipped='+bad.join(',');})()"));
            await Tap("#finish");
            await Task.Delay(1500);
            if (!IsDisposed) Log("still-open-after-finish");
        }
        catch (Exception ex) { Log("selftest-error " + ex.GetType().Name + ": " + ex.Message); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (DryRun) Log($"closing finished={Finished.ToString().ToLower()}");
        base.OnFormClosing(e);
    }
}

// 工卡这一头：菜单“设置…”打开设置框，保存后重载（照苹果版 changeAI）。
sealed partial class DeckForm
{
    SetupForm? setupForm;

    // 自检：TASKDECK_SETUP_SELFTEST=save… 时，工卡打开后自己走一遍“菜单 → 设置… → 保存”。
    static bool SetupSelfTestFromMenu => (Environment.GetEnvironmentVariable("TASKDECK_SETUP_SELFTEST") ?? "").StartsWith("save", StringComparison.Ordinal);

    void OpenSetup()
    {
        if (checkingEngine != null) { EngineNotice($"正在试连 {checkingEngine.Name}，试连结束后再打开设置。"); return; }
        if (setupForm != null && !setupForm.IsDisposed) { setupForm.Activate(); return; }
        setupForm = new SetupForm(Config.Load());
        setupForm.OnFinished = skinChanged =>
        {
            config = Config.Load();
            WatchStatusFile();
            // 在设置框里换了皮肤：窗口的形状要跟着变，把工卡重开一次。
            if (skinChanged) { RelaunchAfterSetup(); return; }
            Push(true);  // 工作台也可能开着，先同步“叫谁来修”。
            // 名字、照片、AI、邮箱可能都变了：整页重载，重载完会照常把数据全部重推一遍。
            try { web.CoreWebView2?.Reload(); } catch { Push(true); }
        };
        setupForm.FormClosed += (_, _) => setupForm = null;
        setupForm.Show();
        setupForm.Activate();
    }

    // 重开工卡。新的一张要等这一张退出、放开“只开一张”的锁才开得起来，所以让它晚两秒再启动。
    // 测试用的环境变量（临时文件夹这些）原样带给新的一张；“设置框自检”这一个不带，免得来回重开（照苹果版）。
    void RelaunchAfterSetup()
    {
        try
        {
            // 用外壳启动（不继承本进程的输出句柄）：否则新工卡会一直占着启动旧工卡的那个程序的输出，
            // 安装程序、测试脚本会一直等它。外壳启动用本进程当前的环境变量，所以先把自检开关从本进程里去掉。
            Environment.SetEnvironmentVariable("TASKDECK_SETUP_SELFTEST", null);
            var info = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c ping -n 3 127.0.0.1 >nul & start \"\" \"{Environment.ProcessPath}\"")
            { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
            System.Diagnostics.Process.Start(info);
        }
        catch (Exception ex) { Notice.Show("皮肤已经存好了，但工卡没能自己重开：" + ex.Message + "\n\n请退出后再打开一次 TaskDeck。"); return; }
        Close();
    }
}
