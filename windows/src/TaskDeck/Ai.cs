using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 工卡背后接的 AI（照苹果版 ai.swift）。五家都用各自官方的命令行工具，一次性跑一个任务：
//   Claude    claude -p          Codex   codex exec          Kimi   kimi -p
//   DeepSeek  dsh --profile headless                          Grok   grok -p
// 总结：只要文字，不让它动文件。修理：允许改文件、跑命令（不弹确认），因为没人在电脑前点确认。
// 用的是这台电脑上装好、登录好的那家工具；工卡自己不读、不存任何登录信息。
enum AiMode { Summary, Repair, Test }

sealed record AiEngine(string Id, string Name, string Tool, string Install, string Login, string Note);

static class Ai
{
    // 安装、登录命令是给 PowerShell 用的（设置框里给用户复制，或一键在 PowerShell 窗口里运行）。
    public static readonly AiEngine[] Engines =
    {
        new("claude", "Claude", "claude", "irm https://claude.ai/install.ps1 | iex", "claude", "Anthropic 的 Claude Code。装好后在 PowerShell 里运行一次 claude，按提示登录。"),
        new("codex", "Codex", "codex", "npm install -g @openai/codex", "codex login", "OpenAI 的 Codex 命令行工具。"),
        new("kimi", "Kimi", "kimi", "irm https://code.kimi.com/kimi-code/install.ps1 | iex", "kimi login", "Moonshot 的 Kimi Code 命令行工具。Windows 上要先装好 Git for Windows。"),
        new("deepseek", "DeepSeek", "dsh", "npm install -g @deepseek-ai/dsh", "dsh web", "DeepSeek 官方的 DeepSeek Harness，还在早期测试，以后可能有大改动。需要 Node.js 24.9 以上；运行 dsh web 后在网页里登录。"),
        new("grok", "Grok", "grok", "irm https://x.ai/cli/install.ps1 | iex", "grok login", "xAI 的 Grok Build 命令行工具，需要 Grok 付费会员。"),
    };

    public static AiEngine? Engine(string? id) => Engines.FirstOrDefault(e => e.Id == id);

    static string Home => Environment.GetEnvironmentVariable("TASKDECK_HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // 图形程序启动时 PATH 可能不全，常见的安装位置都补上。
    public static IEnumerable<string> SearchDirs()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var extra = new[]
        {
            Path.Combine(Home, ".local", "bin"), Path.Combine(appData, "npm"), Path.Combine(Home, ".bun", "bin"),
            Path.Combine(Home, ".grok", "bin"), Path.Combine(Home, ".kimi-code", "bin"), Path.Combine(local, "Programs", "OpenAI", "Codex", "bin"), Path.Combine(local, "Programs", "nodejs"),
        };
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim().Trim('"'));
        return extra.Concat(path).Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static string SearchPath => string.Join(";", SearchDirs());

    // 找这家的命令行工具：先找真正的程序（.exe），再找 npm 装出来的外壳（.cmd）。
    // 测试时 TASKDECK_AI_TOOL（任何一家）或 TASKDECK_CLAUDE（只对 Claude）换成假的，这两个开关都在门禁名单里。
    public static string? Locate(AiEngine engine)
    {
        var fake = Environment.GetEnvironmentVariable("TASKDECK_AI_TOOL");
        if (string.IsNullOrWhiteSpace(fake) && engine.Id == "claude") fake = Environment.GetEnvironmentVariable("TASKDECK_CLAUDE");
        if (!string.IsNullOrWhiteSpace(fake)) return File.Exists(fake) ? fake : null;
        // 优先使用桌面版自带的工具，避免残留的 npm 外壳指向已经卸掉的旧版本。
        if (engine.Id == "codex" && DesktopCodex() is string bundled) return bundled;
        foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
            foreach (var dir in SearchDirs())
            {
                try { var candidate = Path.Combine(dir, engine.Tool + ext); if (File.Exists(candidate)) return candidate; } catch { }
            }
        return null;
    }

    // 从桌面启动工卡时，PATH 里通常没有商店版 Codex 附带的命令行。
    // 通过 Windows 查询当前用户的已注册包，每次更新后安装目录都会变。
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagesByPackageFamily(string family, ref uint count, [Out] IntPtr[]? names,
        ref uint length, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int GetPackagePathByFullName(string name, ref uint length, [Out] StringBuilder? path);

    static string? DesktopCodex()
    {
        const string family = "OpenAI.Codex_2p2nqsd0c76g0";
        const int moreSpace = 122;
        uint count = 0, length = 0;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (GetPackagesByPackageFamily(family, ref count, null, ref length, buffer) != moreSpace ||
                count == 0 || length == 0) return null;
            var names = new IntPtr[count];
            buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
            if (GetPackagesByPackageFamily(family, ref count, names, ref length, buffer) != 0) return null;
            foreach (var p in names)
            {
                if (Marshal.PtrToStringUni(p) is not string name) continue;
                uint size = 0;
                if (GetPackagePathByFullName(name, ref size, null) != moreSpace) continue;
                var path = new StringBuilder(checked((int)size));
                if (GetPackagePathByFullName(name, ref size, path) != 0) continue;
                var exe = Path.Combine(path.ToString(), "app", "resources", "codex.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch (EntryPointNotFoundException) { }
        finally { Marshal.FreeHGlobal(buffer); }
        return null;
    }

    // npm 装的工具是一个 .cmd 外壳，里面再去跑 node。经过 cmd.exe 的话，提示词里的引号、% 和换行会被它改坏，
    // 所以读出外壳里真正要跑的那个文件，直接启动：是 .exe 就跑它；是 .js 就用旁边（或 PATH 里）的 node 跑。读不出来才退回 cmd。
    static (string File, List<string> Prefix) Launcher(string tool)
    {
        var ext = Path.GetExtension(tool).ToLowerInvariant();
        if (ext is ".ps1")
            return ("powershell.exe", new() { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", tool });
        if (ext is not (".cmd" or ".bat")) return (tool, new());
        try
        {
            var text = File.ReadAllText(tool);
            var dir = Path.GetDirectoryName(tool)!;
            var m = System.Text.RegularExpressions.Regex.Match(text, "\"%(?:~)?dp0%?\\\\(node_modules\\\\[^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var target = Path.Combine(dir, m.Groups[1].Value);
                if (File.Exists(target))
                {
                    if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return (target, new());
                    var node = File.Exists(Path.Combine(dir, "node.exe")) ? Path.Combine(dir, "node.exe")
                        : SearchDirs().Select(d => Path.Combine(d, "node.exe")).FirstOrDefault(File.Exists);
                    if (node != null) return (node, new() { target });
                }
            }
        }
        catch { }
        return (Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", new() { "/d", "/c", tool });
    }

    // 每家的参数。提示词太长放不进命令行（Windows 一条命令最多三万多字）时，Claude 和 Codex 改从标准输入读（stdin 不为空）。
    // outFile 只有 Codex 用（它把最后一句回答写进文件，屏幕输出里夹着过程）。
    static List<string> Arguments(AiEngine engine, AiMode mode, string prompt, string cwd, string outFile, out string? stdin)
    {
        bool repair = mode == AiMode.Repair;
        stdin = null;
        switch (engine.Id)
        {
            case "claude":
                stdin = prompt;   // claude -p 不带提示词时从标准输入读
                return repair ? new() { "-p", "--dangerously-skip-permissions", "--output-format", "text" }
                              : new() { "-p", "--tools", "", "--no-session-persistence", "--output-format", "text" };
            case "codex":
            {
                stdin = prompt;   // codex exec 的提示词写成 - 就是从标准输入读
                var args = new List<string> { "exec", "--skip-git-repo-check", "-C", cwd, "-o", outFile };
                args.AddRange(repair ? new[] { "--dangerously-bypass-approvals-and-sandbox" } : new[] { "--sandbox", "read-only", "--ephemeral" });
                args.Add("-");
                return args;
            }
            case "kimi":
                return new() { "-p", prompt };   // 官方：-p 模式本来就自动放行，不能再加 --yolo
            case "deepseek":
                return new() { "--profile", "headless", "--patch", DeepseekPatch(), "--approval-policy", "never", prompt };
            case "grok":
            {
                var args = new List<string> { "--no-auto-update", "-p", prompt, "--cwd", cwd };
                if (repair) args.Add("--always-approve");
                return args;
            }
            default:
                return new() { prompt };
        }
    }

    // DeepSeek 的无人值守模式默认关掉了登录服务，只认环境变量里的 API 密钥。
    // 用户多半是在 dsh web 里登录的，这里加一层覆盖把登录服务打开；存的是账号登录，就让它用账号。
    // 账号由命令行工具自己读取。工卡不打开该工具的凭据文件。
    static string DeepseekPatch()
    {
        var yaml = "- id: authorization\n  name: \"@deepseek-ai/dsh-authorization\"\n  disabled: false\n" +
                   "- id: deepseek-account\n  name: \"@deepseek-ai/dsh-deepseek-account\"\n  disabled: false\n" +
                   "- id: credentials\n  name: \"@deepseek-ai/dsh-credentials-local\"\n  disabled: false\n";
        if (!new ProcessStartInfo().Environment.ContainsKey("DEEPSEEK_API_KEY"))
            yaml += "- id: agent-default-model\n  name: \"@deepseek-ai/dsh-agent-default-model\"\n  config:\n    provider: deepseek-account\n    model: deepseek-flash\n";
        var file = Path.Combine(Paths.SupportDir, "deepseek-headless.yml");
        try { AtomicFile.Write(file, yaml); } catch { }
        return file;
    }

    // Kimi 出错时屏幕上只说“failed”，真正原因（比如会员没开通）写在它最新一次会话的日志里。
    static string? KimiReason()
    {
        try
        {
            var root = Path.Combine(Home, ".kimi-code", "sessions");
            if (!Directory.Exists(root)) return null;
            var newest = Directory.EnumerateFiles(root, "kimi-code.log", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "logs")
                .Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest == null || DateTime.UtcNow - newest.LastWriteTimeUtc > TimeSpan.FromMinutes(10)) return null;
            var line = File.ReadLines(newest.FullName).LastOrDefault(l => l.Contains("errorMessage=\""));
            if (line == null) return null;
            var rest = line[(line.IndexOf("errorMessage=\"", StringComparison.Ordinal) + 14)..];
            int end = rest.IndexOf('"');
            var message = end >= 0 ? rest[..end] : rest;
            if (message.Contains("subscription", StringComparison.OrdinalIgnoreCase))
                return $"这个 Kimi 账号没开通 Kimi Code 会员，要在 kimi.com/code 开通后才能用（官方原话：{Cut(message, 120)}）";
            return message.Length == 0 ? null : Cut(message, 200);
        }
        catch { return null; }
    }

    static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    public readonly record struct Result(bool Ok, string Text, string? Problem);

    // 跑一次。超时就结束进程（连它起的子进程一起）。不打印、不保存任何登录信息。
    // Codex：用户自己的设置里指定了账号用不了的模型时（会报 model … not supported），不改他的设置，这一次改用 Codex 默认设置再跑一遍。
    public static Result Run(string? engineId, AiMode mode, string prompt, string? cwd = null, TimeSpan? timeout = null)
    {
        var first = RunOnce(engineId, mode, prompt, cwd, timeout, plain: false);
        if (engineId == "codex" && !first.Ok && first.Problem is { } p && p.Contains("model", StringComparison.OrdinalIgnoreCase) && p.Contains("not supported", StringComparison.OrdinalIgnoreCase))
            return RunOnce(engineId, mode, prompt, cwd, timeout, plain: true);
        return first;
    }

    const int MaxCommandLine = 30000;   // Windows 一条命令最多 32767 个字，留些余量

    static Result RunOnce(string? engineId, AiMode mode, string prompt, string? cwd, TimeSpan? timeout, bool plain)
    {
        var engine = Engine(engineId);
        if (engine == null) return new(false, "", "没有选 AI");
        var tool = Locate(engine);
        if (tool == null) return new(false, "", $"没找到 {engine.Tool} 命令，先装 {engine.Name} 的命令行工具");
        // 总结和试连在一个空的临时文件夹里跑：那里没有项目设置，也没有文件可读。修理在用户文件夹里跑。
        string? scratch = null;
        var folder = cwd ?? (mode == AiMode.Repair ? Home : scratch = Path.Combine(Path.GetTempPath(), "TaskDeck-ai-" + Guid.NewGuid().ToString("N")));
        var outFile = Path.Combine(Path.GetTempPath(), $"taskdeck-ai-{Guid.NewGuid():N}.txt");
        try
        {
            if (scratch != null) Directory.CreateDirectory(scratch);
            var args = Arguments(engine, mode, prompt, folder, outFile, out var stdin);
            if (plain && engine.Id == "codex") args.Insert(1, "--ignore-user-config");
            var (file, prefix) = Launcher(tool);
            bool batch = prefix.Count == 3 && prefix[1] == "/c";
            // 提示词太长、命令行放不下时（Claude、Codex 本来就走标准输入）：DeepSeek 官方支持把任务写成 - 从标准输入读；
            // Grok 不读标准输入，但能用 --prompt-file 从文件读；Kimi 两样都没有，只能如实说放不下。
            if ((batch && stdin == null && (engine.Id is "deepseek" or "grok")) ||
                file.Length + prefix.Concat(args).Sum(a => a.Length + 3) > MaxCommandLine)
            {
                int at = args.LastIndexOf(prompt);
                if (engine.Id == "deepseek" && at >= 0) { args[at] = "-"; stdin = prompt; }
                else if (engine.Id == "grok" && at >= 1 && args[at - 1] == "-p")
                {
                    File.WriteAllText(outFile, prompt, new UTF8Encoding(false));
                    args[at - 1] = "--prompt-file"; args[at] = outFile;
                }
                else return new(false, "", $"要交给 {engine.Name} 的内容太长（{prompt.Length} 字），Windows 的命令行放不下");
            }
            var info = new ProcessStartInfo(file)
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false),
            };
            if (batch)
            {
                // cmd /c 会剥去第一对引号，路径里有空格就找不到程序。外层再包一对引号。
                // 不让批处理解释录音稿中的换行、引号、变量和命令字符。
                if (args.Any(a => a.IndexOfAny(['"', '\r', '\n', '%', '&', '|', '<', '>', '^']) >= 0))
                    return new(false, "", $"无法安全地把这段内容传给 {engine.Name} 的批处理文件，请使用可执行程序。");
                info.Environment["TASKDECK_CLI_PATH"] = tool;
                var tail = string.Join(" ", args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? "\"" + a + "\"" : a));
                info.Arguments = "/d /v:off /s /c \"\"%TASKDECK_CLI_PATH%\" " + tail + "\"";
            }
            else foreach (var a in prefix.Concat(args)) info.ArgumentList.Add(a);
            foreach (var name in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT" }) info.Environment.Remove(name);
            info.Environment["PATH"] = SearchPath;
            Process process;
            try { process = Process.Start(info)!; }
            catch (Exception ex) { return new(false, "", $"{engine.Name} 启动失败：{ex.Message}"); }
            using (process)
            {
                // 两路输出各用一个任务读到底，免得管道写满卡住。
                var outTask = process.StandardOutput.ReadToEndAsync();
                var errTask = process.StandardError.ReadToEndAsync();
                try { if (stdin != null) process.StandardInput.Write(stdin); process.StandardInput.Close(); } catch { }
                var limit = timeout ?? (mode == AiMode.Repair ? TimeSpan.FromMinutes(30) : mode == AiMode.Test ? TimeSpan.FromSeconds(180) : TimeSpan.FromMinutes(10));
                bool timedOut = !process.WaitForExit((int)limit.TotalMilliseconds);
                if (timedOut) { try { process.Kill(true); } catch { } }
                // 被结束以后，它起的孙进程可能还占着管道；最多再等 5 秒，读到多少算多少。
                Task.WaitAll(new Task[] { outTask, errTask }, timedOut ? 5000 : 15000);
                var text = outTask.IsCompletedSuccessfully ? outTask.Result : "";
                var errors = errTask.IsCompletedSuccessfully ? errTask.Result : "";
                if (engine.Id == "codex")
                    try { var saved = File.ReadAllText(outFile); if (saved.Length > 0) text = saved; } catch { }
                if (engine.Id == "kimi")
                    text = string.Join("\n", text.Replace("\r\n", "\n").Split('\n').Select(l => l.StartsWith("• ") ? l[2..] : l));
                text = text.Trim();
                if (timedOut) return new(false, text, $"{engine.Name} 超过 {(int)(limit.TotalSeconds / 60)} 分钟没跑完，已停下");
                if (process.ExitCode != 0)
                {
                    var tail = string.Join(" ", errors.Trim().Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
                    if (tail.Length == 0) tail = string.Join(" ", text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
                    if (engine.Id == "kimi" && KimiReason() is { } reason) return new(false, text, "Kimi 用不了：" + reason);
                    var hint = tail.Contains("login", StringComparison.OrdinalIgnoreCase) || tail.Contains("auth", StringComparison.OrdinalIgnoreCase) || tail.Contains("登录") ? "（看起来没登录）" : "";
                    return new(false, text, $"{engine.Name} 出错退出（退出码 {process.ExitCode}）{hint}：{Cut(tail, 160)}");
                }
                return new(text.Length > 0, text, text.Length == 0 ? $"{engine.Name} 没有回答" : null);
            }
        }
        finally
        {
            try { File.Delete(outFile); } catch { }
            if (scratch != null) try { Directory.Delete(scratch, true); } catch { }
        }
    }

    // 试连：让它只回一个词。用来确认装好了、登录了。
    public static Result Test(string? engineId)
    {
        var result = Run(engineId, AiMode.Test, "Reply with exactly the word TASKDECK-OK and nothing else.");
        if (result.Ok && !result.Text.Contains("TASKDECK-OK", StringComparison.OrdinalIgnoreCase))
            return new(false, result.Text, "连上了，但回答不对：" + Cut(result.Text, 80));
        return result;
    }

    // 命令行入口（照苹果版）：TaskDeck.exe --ai summary|test [--engine 名字]，题目从标准输入读，回答打到标准输出。
    // 这个入口不给修理权限（repair 降成 summary）。
    public static int? TryCli(string[] args)
    {
        int at = Array.IndexOf(args, "--ai");
        if (at < 0) return null;
        var mode = at + 1 < args.Length && args[at + 1] == "test" ? AiMode.Test : AiMode.Summary;
        int e = Array.IndexOf(args, "--engine");
        var engine = e >= 0 && e + 1 < args.Length ? args[e + 1] : Config.Load().AiEngine ?? "claude";
        Result result;
        if (mode == AiMode.Test) result = Test(engine);
        else
        {
            string prompt;
            using (var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false))) prompt = reader.ReadToEnd();
            result = Run(engine, AiMode.Summary, prompt);
        }
        if (result.Ok) { Cli.Out(result.Text); return 0; }
        Cli.Err(result.Problem ?? "失败");
        return 1;
    }
}

// 修理（照苹果版 ai.swift 的后半段）：网页上点“叫 AI 来修”，交给选中的 AI 在后台跑，结果记在 repairs.json，下次推送时显示在网页上。
static class Repairs
{
    public sealed class Record
    {
        public string id { get; set; } = "";
        public string task_id { get; set; } = "";
        public string action { get; set; } = "fix";
        public string action_name { get; set; } = "";
        public string source { get; set; } = "taskdeck";
        public string requested_at { get; set; } = "";
        public string status { get; set; } = "";
        public string message { get; set; } = "";
        public string? finished_at { get; set; }
        public string? note { get; set; }
    }

    public static string FilePath => Path.Combine(Paths.SupportDir, "repairs.json");
    static readonly object Gate = new();

    public static List<Record> Load()
    {
        try { return JsonSerializer.Deserialize<List<Record>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    static void Save(Record record)
    {
        lock (Gate)
        {
            var rows = Load().Where(r => r.id != record.id).ToList();
            rows.Add(record);
            if (rows.Count > 60) rows = rows.Skip(rows.Count - 60).ToList();
            try { AtomicFile.Write(FilePath, JsonSerializer.Serialize(rows)); } catch { }
        }
    }

    static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    static string Str(JsonObject task, string key) => task[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    // 交给 AI 的话。任务在哪、怎么看状态、怎么重跑，按 Windows 上的实际位置写。
    public static string Prompt(JsonObject task, string? note, IReadOnlyList<Record> earlier)
    {
        string id = Str(task, "id"), name = Str(task, "name"), kind = Str(task, "kind");
        if (name.Length == 0) name = id;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string where;
        if (id.StartsWith("claude:"))
            where = $"这是 Claude 应用里的定时任务，任务说明在 {home}\\.claude\\scheduled-tasks\\{id[7..]}\\SKILL.md，运行记录在 {appData}\\Claude\\claude-code-sessions\\ 下带 scheduledTaskId 的会话文件里。";
        else if (id.StartsWith("codex:"))
            where = $"这是 Codex 应用里的自动任务（id {id[6..]}），任务说明在 {home}\\.codex\\automations\\{id[6..]}\\automation.toml。";
        else
            where = $"这是 Windows“任务计划程序”里的定时任务（任务路径 {id}）。可以用 schtasks /Query /TN \"{id}\" /V /FO LIST 看它的状态、上次结果和要运行的命令，用 schtasks /Run /TN \"{id}\" 重跑。";
        var lines = new List<string>
        {
            "你是这台电脑上自动任务的维修员。下面这个自动任务出问题了，请查清原因并修好它。",
            "任务名：" + name, "类型：" + kind, "计划：" + Str(task, "schedule"), "现在的问题：" + Str(task, "detail"), where,
        };
        if (earlier.Count > 0)
            lines.Add($"之前修过 {earlier.Count} 次没修好，当时的结果：" + string.Join("；", earlier.Select(r => r.message + (r.note != null ? $"（用户当时补充：{r.note}）" : ""))) + "。别再走同一条没走通的路。");
        if (note != null) lines.Add("用户这次补充的说明（以这个为准，照着查和修）：" + note);
        lines.Add("规矩：只恢复它原来的功能；不新增功能、不改别的任务；不删除用户数据；不读取、不打印密码和密钥；不对外发送任何消息。");
        if (id.StartsWith("claude:"))
            lines.Add("如果上次是停在等人点“允许”、没人点才停的，说明白是哪一步要允许。修好后用定时任务工具把它“立即运行”一次，确认这次跑成功（工卡看的是最近一次运行的结果，跑成功才会变回正常）。");
        lines.Add("修完后确认它能正常运行。最后一行只写一句结果，用这个格式：结果：已修好，<一句话>  或  结果：没修好，<原因>");
        return string.Join("\n", lines);
    }

    public static bool Running(string taskId) => Load().Any(r => r.task_id == taskId && r.status == "running");

    // 开始修：先记一条“正在查原因”，后台跑，跑完改成结果，再回调（在后台线程上回调，由调用方切回界面线程）。
    public static void Start(string id, JsonObject task, string engineId, string? note, Action onDone)
    {
        var name = Ai.Engine(engineId)?.Name ?? engineId;
        var now = DateTimeOffset.UtcNow;
        var taskId = Str(task, "id");
        var record = new Record { id = id, task_id = taskId, action_name = $"叫 {name} 来修", requested_at = Iso(now), status = "running", message = $"{name} 正在查原因", note = note };
        var dayAgo = Iso(now.AddDays(-1));
        var earlier = Load().Where(r => r.task_id == taskId && r.status == "failed" && string.CompareOrdinal(r.requested_at, dayAgo) >= 0).TakeLast(3).ToList();
        var prompt = Prompt(task, note, earlier);
        // Huen 2026-12-08：选的是 Claude、电脑上装了 Claude 桌面应用时，照他用的苹果版：直接打开 Claude 的新对话，
        // 修理说明已经填在输入框里，他按回车开始。要他允许的操作、修的过程都在那个对话里，不在后台悄悄跑。
        // 自检换了假的 AI（TASKDECK_AI_TOOL / TASKDECK_CLAUDE）时仍走后台，测得到结果。
        if (engineId == "claude" && Environment.GetEnvironmentVariable("TASKDECK_AI_TOOL") == null
            && Environment.GetEnvironmentVariable("TASKDECK_CLAUDE") == null && AiChat.ProtocolRegistered("claude"))
        {
            AiChat.Open(prompt, engineId, "叫 Claude 来修");
            record.status = "opened";
            record.message = "已在 Claude 里打开修理对话，按回车开始；要你允许的就在那边点。修好、重跑成功后这里自动变回正常";
            record.finished_at = Iso(DateTimeOffset.UtcNow);
            Save(record);
            try { onDone(); } catch { }
            return;
        }
        Save(record);
        Task.Run(() =>
        {
            Ai.Result result;
            try { result = Ai.Run(engineId, AiMode.Repair, prompt); }
            catch (Exception ex) { result = new(false, "", "没跑起来：" + ex.Message); }
            var last = result.Text.Replace("\r\n", "\n").Split('\n').LastOrDefault(l => l.Contains("结果："));
            record.finished_at = Iso(DateTimeOffset.UtcNow);
            if (!result.Ok) { record.status = "failed"; record.message = result.Problem ?? "没修好"; }
            else if (last != null && last.Contains("已修好")) { record.status = "done"; record.message = last.Length > 160 ? last[..160] : last; }
            else { record.status = "failed"; var m = last ?? "没有说修好没有"; record.message = m.Length > 160 ? m[..160] : m; }
            Save(record);
            try { onDone(); } catch { }
        });
    }

    // 上次工卡是被强行关掉的话，会留下永远“正在修”的记录；启动时把它们记成没修完。
    public static void CloseStale()
    {
        foreach (var r in Load().Where(r => r.status == "running"))
        {
            r.status = "failed"; r.message = "修到一半工卡被关掉了，没有修完"; r.finished_at = Iso(DateTimeOffset.UtcNow);
            Save(r);
        }
    }

    // 把修理记录合进推给网页的数据（照苹果版 Scanner.withRepairs）：出错的任务可以点“叫 AI 来修”，正在修的标成 fixing。
    public static void Merge(JsonObject root, string engineId)
    {
        var rows = Load();
        var running = rows.Where(r => r.status == "running").Select(r => r.task_id).ToHashSet();
        int fixing = 0;
        foreach (var project in (root["projects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            foreach (var task in (project["tasks"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                bool bad = Str(task, "state") == "bad";
                task["can_fix"] = bad;
                if (bad && running.Contains(Str(task, "id"))) { task["state"] = "fixing"; fixing++; }
            }
        if (root["counts"] is JsonObject counts)
        {
            counts["fixing"] = fixing;
            if (counts["bad"] is JsonValue b && b.TryGetValue<int>(out var n)) counts["bad"] = Math.Max(0, n - fixing);
        }
        root["requests"] = JsonSerializer.SerializeToNode(rows);
        root["ai_name"] = Ai.Engine(engineId)?.Name ?? engineId;
    }
}
