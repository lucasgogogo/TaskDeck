namespace TaskDeck;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // 门禁必须最先跑，在任何代码碰数据文件夹之前。
        int gate = SelfTestGate.Check();
        if (gate != 0) return gate;
        if (args.Contains("--check-gate")) { Cli.Out("gate ok: " + Paths.SupportDir); return 0; }
        // 上下班规则自测（照苹果版 --attendance-selftest）：只在给的文件夹里写 attendance.json。
        int att = Array.IndexOf(args, "--attendance-selftest");
        if (att >= 0)
        {
            if (att + 1 >= args.Length || args[att + 1].StartsWith("--")) { Cli.Err("--attendance-selftest 后面要跟一个临时文件夹"); return 1; }
            var dir = args[att + 1];
            if (Paths.TouchesRealData(dir)) { Cli.Err("自测不许在真实数据文件夹里跑。没有运行。"); return 2; }
            // 自测会写坏 attendance.json 来测“不覆盖”，所以只接受不存在或空的文件夹，免得盖掉别人放在那里的文件。
            if (File.Exists(dir) || (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())) { Cli.Err("自测要一个不存在或空的文件夹。没有运行。"); return 2; }
            Directory.CreateDirectory(dir);
            bool ok = Attendance.SelfTest(dir, Cli.Out);
            Cli.Out(ok ? "PASS" : "FAIL");
            return ok ? 0 : 1;
        }
        // 随手记加密自测（照苹果版 --notebook-selftest）：只在给的文件夹里写一个临时文件，测完删掉。
        int nb = Array.IndexOf(args, "--notebook-selftest");
        if (nb >= 0)
        {
            if (nb + 1 >= args.Length || args[nb + 1].StartsWith("--")) { Cli.Err("--notebook-selftest 后面要跟一个临时文件夹"); return 1; }
            if (Paths.TouchesRealData(args[nb + 1])) { Cli.Err("自测不许在真实数据文件夹里跑。没有运行。"); return 2; }
            bool ok = Memo.SelfTest(args[nb + 1], Cli.Out);
            Cli.Out(ok ? "PASS" : "FAIL");
            return ok ? 0 : 1;
        }
        // 叫 AI 的命令行入口（照苹果版 --ai）：题目从标准输入读，回答打到标准输出。
        if (Ai.TryCli(args) is int aiCode) return aiCode;
        if (Mail.TryCli(args) is int mailCode) return mailCode;
        if (args.Contains("--scanner-selftest")) return Scanner.SelfTest(Cli.Out) ? 0 : 1;
        // 录音回顾的命令行入口（照苹果版 --recap / --recap-selftest；--process-recordings 是手动补跑一遍）。见 Recap.TryCli。
        if (Recap.TryCli(args) is int recapCode) return recapCode;
        // 改名字、改头像（和右键菜单走同一段代码）：--set-name <名字>、--set-avatar <图片>、--clear-avatar。
        foreach (var flag in new[] { "--set-name", "--set-avatar" })
        {
            int at = Array.IndexOf(args, flag);
            if (at < 0) continue;
            if (at + 1 >= args.Length) { Cli.Err($"{flag} 后面要跟内容"); return 1; }
            try
            {
                var config = Config.Load();
                if (flag == "--set-name") { Identity.SetName(config, args[at + 1]); Cli.Out("name: " + Identity.CurrentName(config)); return 0; }
                if (Identity.SetAvatar(config, args[at + 1]) is string error) { Cli.Err(error); return 1; }
                Cli.Out("avatar: " + config.AvatarPath);
                return 0;
            }
            catch (Exception ex) { Cli.Err("没有存进去：" + ex.Message); return 5; }
        }
        if (args.Contains("--clear-avatar"))
        {
            try { Identity.ClearAvatar(Config.Load()); return 0; }
            catch (Exception ex) { Cli.Err("没有存进去：" + ex.Message); return 5; }
        }
        // 扫描测试用：把推给网页的数据（已去掉隐藏的任务）写进一个文件，不开窗口。只读任务信息，只写这一个文件。
        // --scan-summary：马上重扫，打印和“重新扫描自动任务”一样的一句话结果（只读）。
        if (args.Contains("--scan-summary"))
        {
            try { Cli.Out(DeckForm.ScanSummary(Scanner.Cached(true))); return 0; }
            catch (Exception ex) { Cli.Err("scan-failed：" + ex.Message); return 5; }
        }
        int dump = Array.IndexOf(args, "--dump-status");
        if (dump >= 0)
        {
            if (dump + 1 >= args.Length || args[dump + 1].StartsWith("--")) { Cli.Err("--dump-status 后面要跟输出文件的路径"); return 1; }
            try
            {
                var text = Snapshot.Current(Config.Load(), DeckState.Load().HiddenTasks ?? new());
                File.WriteAllText(args[dump + 1], text, new System.Text.UTF8Encoding(false));
                return 0;
            }
            catch (Exception ex) { Cli.Err("dump-failed：" + ex.Message); return 5; }
        }

        // 照苹果版 --install-script：只打印安装脚本，不运行。
        int ins = Array.IndexOf(args, "--install-script");
        if (ins >= 0)
        {
            if (ins + 1 < args.Length && Ai.Engine(args[ins + 1]) is { } engine) { Cli.Out(SetupForm.TerminalScript(engine.Install, $"{engine.Name} 安装", "install")); return 0; }
            Cli.Err("--install-script 后面要跟 AI 的 id（claude、codex、kimi、deepseek、grok）"); return 1;
        }
        // 让 AI 做皮肤（照苹果版 --skin-prompt / --skin-open）：前一个只打印交给 AI 的那段话；
        // 后一个走和菜单一样的路，但只许带着 TASKDECK_REPLY_DRYRUN=<文件> 跑（只把将要做的动作写进文件，不真的打开 AI）。
        if (args.Contains("--skin-prompt")) { Cli.Out(SkinMaker.Prompt()); return 0; }
        int skinOpen = Array.IndexOf(args, "--skin-open");
        if (skinOpen >= 0)
        {
            if (Environment.GetEnvironmentVariable("TASKDECK_REPLY_DRYRUN") == null) { Cli.Err("--skin-open 只在带 TASKDECK_REPLY_DRYRUN=<文件> 时运行。没有运行。"); return 2; }
            SkinMaker.Open(skinOpen + 1 < args.Length && !args[skinOpen + 1].StartsWith("--") ? args[skinOpen + 1] : Config.Load().AiEngine ?? "claude");
            return 0;
        }
        ApplicationConfiguration.Initialize();
        var job = RenderJob.Parse(args);
        // 用哪个皮肤：出图参数 → TASKDECK_SKIN → 设置里的 skin → 默认苹果风（出图不指定时用 EVA，和苹果版一样）。
        var designPath = job?.DesignPath ?? Environment.GetEnvironmentVariable("TASKDECK_DESIGN")
            ?? DeckDesign.PathOfSkin(job?.Skin ?? Environment.GetEnvironmentVariable("TASKDECK_SKIN") ?? Config.Load().Skin ?? (job == null ? DeckDesign.DefaultSkin : "eva"));
        var design = DeckDesign.Load(designPath);
        // 离屏出图：不开托盘、不读写窗口位置，也不和真工卡抢“只开一张”的锁。
        if (job != null) return Render.Run(job, design);

        // 同一个数据文件夹只开一张工卡。测试文件夹里的工卡和真工卡互不影响。
        var tag = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Paths.SupportDir).ToLowerInvariant())))[..16];
        // 安装、卸载时请正在运行的工卡自己退出（走正常的退出：随手记先存、录音收好），不硬关。
        if (args.Contains("--quit"))
        {
            try { using var quit = EventWaitHandle.OpenExisting($"Local\\TaskDeck.quit.{tag}"); quit.Set(); Cli.Out("quit sent"); }
            catch (WaitHandleCannotBeOpenedException) { Cli.Out("not running"); }
            return 0;
        }
        using var mutex = new Mutex(true, $"Local\\TaskDeck.{tag}", out bool first);
        // 界面线程上没接住的错误：记进诊断文件、提示一句，程序不崩（工卡开着可能正在录音）。
        Application.ThreadException += (_, e) =>
        {
            try { Directory.CreateDirectory(Paths.SupportDir); File.AppendAllText(Path.Combine(Paths.SupportDir, "errors.txt"), $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {e.Exception.GetType().Name}: {e.Exception.Message}\n"); } catch { }
            Notice.Show("工卡出了点问题（" + e.Exception.Message + "），已经记下来了，程序还在运行。");
        };
        if (!first) return 0;
        // 退出信号要在首次设置框之前就建好：设置框开着时安装程序发 --quit 也能请它退出（否则安装会卡在“工卡没有自己退出”）。
        using var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\TaskDeck.quit.{tag}");
        var quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent, (_, _) =>
        {
            try { foreach (var f in Application.OpenForms.Cast<Form>().Where(f => f is DeckForm or SetupForm).ToArray()) f.BeginInvoke(() => f.Close()); } catch { }
        }, null, -1, false);
        using var downloads = WhisperDownload.Current.Open(allowNetwork: !Paths.IsTestDir);
        // 设置框里“接哪个邮箱”“让 AI 做皮肤”两步要用别的模块：第一次启动的设置框在工卡之前就打开，所以在这里先接好。
        DeckForm.WireSetupHooks();
        // --setup：单独打开设置框（不开工卡）。自检和手动看设置框用。
        if (args.Contains("--setup")) { Application.Run(new SetupForm(Config.Load())); return 0; }
        // 第一次打开：先弹设置框，填完才出工卡（照苹果版）；点了“退出”就不往下开。皮肤可能在设置框里换了，重新读一遍。
        {
            var firstConfig = Config.Load();
            if (SetupForm.ShouldShow(firstConfig))
            {
                if (!SetupForm.RunFirstBoot()) return 0;
                design = DeckDesign.Load(Environment.GetEnvironmentVariable("TASKDECK_DESIGN")
                    ?? DeckDesign.PathOfSkin(Environment.GetEnvironmentVariable("TASKDECK_SKIN") ?? Config.Load().Skin ?? DeckDesign.DefaultSkin));
            }
            else SetupForm.MarkSkipped(firstConfig);
        }
        var deck = new DeckForm(design);
        Application.Run(deck);
        quitWait.Unregister(null);
        return 0;
    }
}

// 自检门禁（REQ-24）：自检绝不碰真实的随手记、待办、录音、打卡或密码本文件。
// 苹果版 2026-11-19 的教训：一次随手记自检在真实文件夹里跑，把真实的随手记覆盖删掉了。
static class SelfTestGate
{
    // 和苹果版同一份名单。以后加新的自检开关，必须加进这里。
    public static readonly string[] Keys =
    {
        "TASKDECK_DUTY_SELFTEST", "TASKDECK_TODO_UNTICK_SELFTEST", "TASKDECK_TODO_ADD_SELFTEST", "TASKDECK_REC_SELFTEST",
        "TASKDECK_MEMO_FLOW", "TASKDECK_MEMO_SELFTEST", "TASKDECK_TODO_SELFTEST", "TASKDECK_UI_SELFTEST",
        "TASKDECK_OPEN_TODO", "TASKDECK_OPEN_RECAP", "TASKDECK_OPEN_NOTEBOOK", "TASKDECK_OPEN_DAILY",
        // Windows 版加的扫描测试开关（TASK-003）：换掉用户文件夹、用测试文件代替系统计划任务。
        "TASKDECK_HOME", "TASKDECK_SCHEDULED_FIXTURE",
        // 换一份设置文件（苹果版用来“模拟同事的电脑”）。程序会往里面写名字和头像，所以也必须带临时数据文件夹（TASK-004）。
        "TASKDECK_CONFIG",
        // 换成假的转文字程序、假的 claude（TASK-009）。
        "TASKDECK_WHISPER", "TASKDECK_CLAUDE",
        // 换成假的 AI 命令行工具（五家都认这一个开关）。
        "TASKDECK_AI_TOOL",
        // 换加密随手记的文件位置（苹果版就有，但没进门禁名单；自检会把它加密、上锁、删掉，所以必须在临时文件夹里）。
        "TASKDECK_NOTEBOOK",
        // 用测试文件代替 Outlook。
        "TASKDECK_MAIL_FIXTURE",
        // 设置框自检（SetupForm）：程序自己在设置框里点一遍，不开 PowerShell、不碰剪贴板、不下载。
        "TASKDECK_SETUP_SELFTEST",
        // 界面这一块的自检（照苹果版的开关名）：点开会议纪要板、删一份会议纪要、删每日总结、打开完整页面、换皮肤、“去 AI”只演不做。
        "TASKDECK_OPEN_MEETING", "TASKDECK_MEETING_DELETE_SELFTEST", "TASKDECK_DAILY_DELETE_SELFTEST", "TASKDECK_OPEN_FULL",
        "TASKDECK_SKIN_SWITCH_SELFTEST", "TASKDECK_REPLY_DRYRUN",
        // Windows 版加的：把工卡上每一格点一遍并存图、在完整页面上点“叫 AI 来修”和“忽略”。
        "TASKDECK_TOUR_SELFTEST", "TASKDECK_FIX_SELFTEST", "TASKDECK_IGNORE_SELFTEST", "TASKDECK_COMPACT_SELFTEST",
    };

    // 返回 0 表示可以继续；2 表示不许运行。
    public static int Check()
    {
        var selfTest = Keys.Where(k => Environment.GetEnvironmentVariable(k) != null).ToList();
        if (selfTest.Count == 0) return 0;
        var keys = string.Join(",", selfTest);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_SUPPORT_DIR")))
            return Refuse($"自检开关 {keys} 必须同时带 TASKDECK_SUPPORT_DIR=<临时文件夹>，不碰真实文件。没有运行。");
        if (Paths.SupportDirError != null)
            return Refuse($"TASKDECK_SUPPORT_DIR 不是有效的路径（{Paths.SupportDirError}）。没有运行。");
        // 临时文件夹不能是真实数据文件夹、在它里面，或者是它的上级（%APPDATA%\TaskDeck 和 %LOCALAPPDATA%\TaskDeck 都算）。
        if (!Paths.IsTestDir)
            return Refuse($"TASKDECK_SUPPORT_DIR={Paths.SupportDir} 碰到了真实数据文件夹（{Paths.RealSupportDir} 或 {Paths.RealLocalDir}），自检不许在这里跑。没有运行。");
        if (selfTest.Contains("TASKDECK_COMPACT_SELFTEST"))
        {
            // 建窗口前必须锁定示例文件，避免漏传时退回本机扫描和邮箱。
            var sample = Path.Combine(Paths.SupportDir, "compact-status.json");
            if (Environment.GetEnvironmentVariable("TASKDECK_STATUS") != sample || !File.Exists(sample)
                || (File.GetAttributes(sample) & FileAttributes.ReparsePoint) != 0)
                return Refuse("窄条自检需要临时目录里的 compact-status.json。没有运行。");
        }
        return 0;
    }

    static int Refuse(string message)
    {
        Cli.Err(message);
        return 2;
    }
}

// 命令行输出。程序是窗口程序，从命令行运行时先接上启动它的那个控制台；输出被重定向到文件或管道时直接写。
static class Cli
{
    static bool attached;

    // 一律按 UTF-8 输出，中文在管道和文件里不乱码。
    // 标准输出和标准错误分开判断：只重定向了其中一个时，另一个接到启动它的控制台（CONOUT$）上，报错不会悄悄丢掉。
    static void Write(int which, string line)
    {
        try
        {
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(line + Environment.NewLine);
            if (Native.GetStdHandle(which) != IntPtr.Zero)
            {
                using var stream = which == Native.STD_ERROR_HANDLE ? Console.OpenStandardError() : Console.OpenStandardOutput();
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
                return;
            }
            if (!attached) { attached = true; Native.AttachConsole(Native.ATTACH_PARENT_PROCESS); }
            const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
            using var handle = Native.CreateFile("CONOUT$", GENERIC_WRITE, FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) return;   // 没有控制台（比如双击运行），没处可写
            using var console = new FileStream(handle, FileAccess.Write);
            console.Write(bytes, 0, bytes.Length);
            console.Flush();
        }
        catch { }
    }

    public static void Out(string line) => Write(Native.STD_OUTPUT_HANDLE, line);
    public static void Err(string line) => Write(Native.STD_ERROR_HANDLE, line);
}
