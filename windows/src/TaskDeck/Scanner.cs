using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TaskDeck;

// 扫描这台电脑上的自动任务（REQ-09~12），照苹果版 Scanner：本机计划任务、Claude 定时任务、Codex 自动任务。
// 结果整理成和 demo-status.json 一样的结构。
// 隐私：任务的参数、Codex 的 prompt、SKILL.md 的正文只在内存里用来判断，不显示、不保存、不写日志。
static class Scanner
{
    // 用户文件夹。测试时用 TASKDECK_HOME 换成临时文件夹（这个开关在门禁名单里，必须同时带临时数据文件夹）。
    static string Home
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("TASKDECK_HOME");
            var home = string.IsNullOrWhiteSpace(custom) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : custom;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        }
    }

    // 和苹果版一样，扫描结果放 290 秒（差不多 5 分钟）。
    static string cached = "";
    static DateTime lastScan = DateTime.MinValue;
    static readonly object gate = new();

    public static bool IsStale => cached.Length == 0 || DateTime.UtcNow - lastScan > TimeSpan.FromSeconds(290);

    // 不扫描，只拿上次的结果（界面线程用，不会卡）。
    public static string Peek() => cached;

    // 需要时扫描。工卡在后台线程调用；命令行和出图直接调用。
    public static string Cached(bool force = false)
    {
        lock (gate)
        {
            if (force || IsStale)
            {
                cached = Snapshot().ToJsonString();
                lastScan = DateTime.UtcNow;
            }
            return cached;
        }
    }

    // 三类任务各自扫，一类出错不影响另外两类。出错的那一类显示成一个灰色“扫描失败”任务，
    // 这样工卡不会在什么都没扫到时显示“正常”。
    public static JsonObject Snapshot()
    {
        var groups = new (string id, string name, string goal, Func<List<JsonObject>> scan)[]
        {
            ("local", "本机定时任务", "这台电脑上按时间自动运行的程序", WindowsTasks),
            ("claude", "Claude 定时任务", "Claude 应用里设好的定时任务", ClaudeTasks),
            ("codex", "Codex 自动任务", "Codex 应用里设好的自动任务", CodexTasks),
        };
        var projects = new JsonArray();
        var problems = new JsonArray();
        foreach (var (id, name, goal, scan) in groups)
        {
            List<JsonObject> tasks;
            try { tasks = scan(); }
            catch (Exception ex)
            {
                // 只记异常类型，不记异常内容（内容里可能带路径或参数）。
                problems.Add($"{name}：{ex.GetType().Name}");
                tasks = new() { Row($"scan-failed:{id}", $"{name}扫描失败", name, "—", "unknown", false, $"这一类任务这次没扫成功（{ex.GetType().Name}），5 分钟后再试") };
            }
            if (tasks.Count == 0) continue;
            var array = new JsonArray();
            foreach (var t in tasks) array.Add(t);
            projects.Add(new JsonObject { ["id"] = id, ["name"] = name, ["goal"] = goal, ["tasks"] = array });
        }
        var now = DateTimeOffset.Now;
        var root = new JsonObject
        {
            ["schema_version"] = 1,
            ["checked_at"] = now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
            ["checked_at_toronto"] = now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            ["machine"] = Environment.MachineName,
            ["requests"] = new JsonArray(), ["unregistered"] = new JsonArray(), ["projects"] = projects,
            ["waiting"] = new JsonArray(), ["today"] = new JsonArray(),
        };
        if (problems.Count > 0)
        {
            root["scan_problems"] = problems;
            // 网页没有 overall 时按 counts 判断，灰色任务不影响“正常”。扫描失败必须让人看见，所以直接给出总状态：异常，并写明原因。
            var reasons = new JsonArray();
            foreach (var p in problems) reasons.Add(new JsonObject { ["title"] = "扫描失败：" + (string?)p });
            root["overall"] = new JsonObject { ["state"] = "bad", ["headline"] = "扫描失败", ["reasons"] = reasons };
        }
        Recount(root);
        return root;
    }

    // 按现在的任务重新算每组的状态和总数。隐藏任务以后也要重算。
    public static void Recount(JsonObject root)
    {
        var counts = new Dictionary<string, int> { ["total"] = 0, ["ok"] = 0, ["bad"] = 0, ["unknown"] = 0, ["paused"] = 0, ["fixing"] = 0 };
        var byKind = new JsonObject();
        if (root["projects"] is JsonArray projects)
            foreach (var p in projects.OfType<JsonObject>())
            {
                var states = (p["tasks"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(t => (string?)t["state"] ?? "unknown").ToList();
                p["state"] = states.Contains("bad") ? "bad" : states.All(s => s == "ok") ? "ok" : "partial";
                p["paused_count"] = states.Count(s => s == "paused");
                foreach (var s in states) { counts["total"]++; counts[s] = counts.GetValueOrDefault(s) + 1; }
                var kind = (string?)p["name"] ?? "";
                byKind[kind] = (byKind[kind]?.GetValue<int>() ?? 0) + states.Count;
            }
        var node = new JsonObject();
        foreach (var (k, v) in counts) node[k] = v;
        node["waiting"] = (root["waiting"] as JsonArray)?.Count ?? 0;
        node["unregistered"] = (root["unregistered"] as JsonArray)?.Count ?? 0;
        node["by_kind"] = byKind;
        root["counts"] = node;
    }

    static JsonObject Row(string id, string name, string kind, string schedule, string state, bool running, string detail) => new()
    {
        ["id"] = id, ["name"] = name, ["kind"] = kind, ["schedule"] = schedule, ["state"] = state, ["running_now"] = running,
        ["detail"] = detail, ["can_pause"] = false, ["can_rerun"] = false, ["can_fix"] = false, ["paused"] = state == "paused", ["paused_at"] = null,
    };

    // MARK: Windows 计划任务

    // 从系统读出来的一条计划任务（或测试文件里的一条）。Arguments 只用来判断是不是用户自己的任务，不往外送。
    sealed record ScheduledTask(string Path, bool Enabled, int State, int LastResult, List<(string Execute, string Arguments, string WorkingDirectory)> Actions, string Schedule);

    const int StateDisabled = 1, StateRunning = 4;

    static List<JsonObject> WindowsTasks()
    {
        var rows = new List<JsonObject>();
        foreach (var t in ReadScheduledTasks().OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (!t.Actions.Any(a => IsOwn(a.Execute, a.Arguments, a.WorkingDirectory))) continue;
            string state, detail;
            bool running = t.State == StateRunning;
            if (!t.Enabled || t.State == StateDisabled) { state = "paused"; detail = "已停用"; }
            else if (running) { state = "ok"; detail = "正在运行"; }
            else (state, detail) = Result(t.LastResult);
            var name = t.Path.TrimEnd('\\').Split('\\').Last();
            rows.Add(Row("win:" + t.Path, name, "本机定时任务", t.Schedule, state, running, detail));
        }
        return rows;
    }

    // 上一次运行的结果码。照苹果版：程序自己出错退出算异常。系统给的“提示”类结果不算出错。
    public static (string state, string detail) Result(int code) => unchecked((uint)code) switch
    {
        0 => ("ok", "上一次正常结束"),
        0x41300 or 0x41301 or 0x41304 or 0x41325 => ("ok", "上一次正常结束"),
        0x8004131F => ("ok", "上次到点时它还在运行"),
        0xC000013A => ("ok", "上次在关机或注销时被停止"),
        0x41303 => ("unknown", "还没运行过"),
        0x41305 or 0x41307 => ("unknown", "没有设置运行时间"),
        0x800710E0 => ("unknown", "上次到点时条件不满足，没有运行（比如在用电池）"),
        0x41306 => ("bad", "上一次被中止（可能是超过了运行时限）"),
        var c => ("bad", $"上一次出错退出（退出码 0x{c:X}）"),
    };

    // 照苹果版：命令（程序、参数、工作文件夹）指向用户自己的文件才算。
    // 苹果版排除 ~/Library 和 /Applications；Windows 上对应的是：
    //   - 程序本身装在 Program Files 里的（软件自带的，哪怕参数里写了用户文件夹），一律不算；
    //   - 指向用户文件夹下 AppData 的（软件自己装的程序和更新器）不算。
    // 程序是系统自带的（wscript、python 等）而参数指向用户自己的脚本，算。
    // 写在别的盘上的个人脚本扫不到，靠“管理任务列表”以后再补；8.3 短名写法也扫不到。
    public static bool IsOwn(string execute, string arguments, string workingDirectory)
    {
        var exe = Environment.ExpandEnvironmentVariables(execute ?? "").Trim().Trim('"').Replace('/', '\\');
        foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramW6432") })
            if (!string.IsNullOrEmpty(pf) && exe.StartsWith(pf.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var home = Home + "\\";
        foreach (var part in new[] { exe, arguments, workingDirectory })
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            var text = Environment.ExpandEnvironmentVariables(part).Replace('/', '\\');
            for (int at = text.IndexOf(home, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(home, at + 1, StringComparison.OrdinalIgnoreCase))
                if (!text.AsSpan(at + home.Length).StartsWith("AppData\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    static List<ScheduledTask> ReadScheduledTasks()
    {
        var fixture = Environment.GetEnvironmentVariable("TASKDECK_SCHEDULED_FIXTURE");
        if (!string.IsNullOrWhiteSpace(fixture)) return ReadFixture(fixture);
        var list = new List<ScheduledTask>();
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new COMException("没有任务计划服务");
        dynamic service = Activator.CreateInstance(type)!;
        try
        {
            service.Connect();   // 连不上（服务停了）就抛出去，这一类显示“扫描失败”
            // \Microsoft 下面全是系统自带的任务，跳过，扫得更快。
            Walk(service.GetFolder("\\"), list, true);
        }
        finally { Release(service); }
        return list;
    }

    static void Walk(dynamic folder, List<ScheduledTask> list, bool root)
    {
        try
        {
            try
            {
                dynamic tasks = folder.GetTasks(1);   // 1 = 连隐藏的任务也列出来
                foreach (dynamic task in tasks)
                {
                    try { list.Add(FromCom(task)); } catch { }
                    finally { Release(task); }
                }
                Release(tasks);
            }
            catch { }   // 这个文件夹没有权限看，子文件夹照样往下找
            try
            {
                dynamic subs = folder.GetFolders(0);
                foreach (dynamic sub in subs)
                {
                    string name = sub.Name;
                    if (!(root && name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))) Walk(sub, list, false);
                    Release(sub);
                }
                Release(subs);
            }
            catch { }
        }
        finally { Release(folder); }
    }

    static void Release(object? com)
    {
        try { if (com != null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com); } catch { }
    }

    static ScheduledTask FromCom(dynamic task)
    {
        dynamic def = task.Definition;
        try
        {
            var actions = new List<(string, string, string)>();
            foreach (dynamic a in def.Actions)
            {
                if ((int)a.Type == 0)   // 0 = 运行程序；其余（发邮件、COM 组件）不算
                    actions.Add(((string?)a.Path ?? "", (string?)a.Arguments ?? "", (string?)a.WorkingDirectory ?? ""));
                Release(a);
            }
            var triggers = new List<string>();
            foreach (dynamic tr in def.Triggers) { triggers.Add(Describe(tr)); Release(tr); }
            string schedule = triggers.Count == 0 ? "按需" : triggers.Count == 1 ? triggers[0] : $"{triggers[0]} 等 {triggers.Count} 个";
            return new ScheduledTask((string)task.Path, (bool)task.Enabled, (int)task.State, (int)task.LastTaskResult, actions, schedule);
        }
        finally { Release(def); }
    }

    static string Describe(dynamic trigger)
    {
        string every = "";
        try
        {
            string interval = trigger.Repetition.Interval ?? "";
            if (interval.Length > 0) every = "，之后" + Duration(interval);
        }
        catch { }
        string at = "";
        try { string start = trigger.StartBoundary ?? ""; if (DateTime.TryParse(start, out var d)) at = d.ToString("HH:mm"); } catch { }
        string text = (int)trigger.Type switch
        {
            1 => at.Length > 0 ? $"一次 {at}" : "一次",
            2 => at.Length > 0 ? $"每天 {at}" : "每天",
            3 => at.Length > 0 ? $"每周 {at}" : "每周",
            4 or 5 => "每月",
            6 => "电脑空闲时",
            7 => "建好时",
            8 => "开机时",
            9 => "登录时",
            11 => "解锁或连接时",
            _ => "按事件",
        };
        return text + every;
    }

    // PT15M、PT1H、P1D 这种写法换成中文。
    public static string Duration(string iso)
    {
        var m = Regex.Match(iso, @"^P(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$");
        if (!m.Success) return iso;
        int d = Num(m.Groups[1]), h = Num(m.Groups[2]), min = Num(m.Groups[3]);
        if (d > 0) return $"每 {d} 天";
        if (h > 0 && min == 0) return $"每 {h} 小时";
        return $"每 {h * 60 + min} 分钟";
        static int Num(Group g) => g.Success && int.TryParse(g.Value, out var n) ? n : 0;
    }

    // 测试用：一个 JSON 数组，每项 {path, enabled, state: ready|running|disabled, last_result, schedule, actions: [{execute, arguments, working_directory}]}。
    // 文件坏了就抛出去，本机计划任务这一类显示“扫描失败”。
    static List<ScheduledTask> ReadFixture(string file)
    {
        var list = new List<ScheduledTask>();
        if (JsonNode.Parse(File.ReadAllText(file)) is not JsonArray array) throw new InvalidDataException("测试文件不是数组");
        foreach (var item in array.OfType<JsonObject>())
        {
            var actions = (item["actions"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(a => ((string?)a["execute"] ?? "", (string?)a["arguments"] ?? "", (string?)a["working_directory"] ?? "")).ToList();
            int state = ((string?)item["state"]) switch { "disabled" => StateDisabled, "running" => StateRunning, _ => 3 };
            list.Add(new ScheduledTask((string?)item["path"] ?? "\\?", (bool?)item["enabled"] ?? true, state, (int?)item["last_result"] ?? 0, actions, (string?)item["schedule"] ?? "按需"));
        }
        return list;
    }

    // MARK: Claude 和 Codex 的任务：列上去就要能看出有没有出问题（照苹果版）
    // 只读，不改这两家的任何文件。读不到就老实写“读不到”，不猜成正常。

    // %APPDATA%。测试时（TASKDECK_HOME）跟着换到假用户文件夹下面，不读真实的 Claude 记录。
    static string RoamingAppData => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_HOME"))
        ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : Path.Combine(Home, "AppData", "Roaming");

    // 5 段式 cron 的一段（分 时 日 月 星期）能取哪些值。写错了返回 null。
    public static HashSet<int>? CronField(string text, int low, int high)
    {
        var values = new HashSet<int>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = part.Split('/', 2, StringSplitOptions.RemoveEmptyEntries);
            if (pieces.Length == 0) return null;
            int step = 1;
            if (pieces.Length == 2 && (!int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out step) || step <= 0)) return null;
            int from = low, to = high;
            if (pieces[0] != "*")
            {
                var range = pieces[0].Split('-', StringSplitOptions.RemoveEmptyEntries);
                if (range.Length is 0 or > 2) return null;
                if (!int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out from)) return null;
                if (range.Length == 2) { if (!int.TryParse(range[1], NumberStyles.None, CultureInfo.InvariantCulture, out to)) return null; }
                else to = pieces.Length == 2 ? high : from;
            }
            if (from < low || to > high || from > to) return null;
            for (int value = from; value <= to; value += step) values.Add(value);
        }
        return values;
    }

    // before 之前（含）最近一次该跑的时间。用这台电脑的时区，和 Claude 应用一致。最多往回找 8 天。
    public static DateTimeOffset? CronPrevious(string expression, DateTimeOffset before, TimeZoneInfo? zone = null, int lookback = 8 * 24 * 60)
    {
        zone ??= TimeZoneInfo.Local;
        var parts = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5) return null;
        HashSet<int>? minutes = CronField(parts[0], 0, 59), hours = CronField(parts[1], 0, 23), days = CronField(parts[2], 1, 31),
                      months = CronField(parts[3], 1, 12), weekdays = CronField(parts[4], 0, 7);
        if (minutes == null || hours == null || days == null || months == null || weekdays == null) return null;
        if (weekdays.Contains(7)) weekdays.Add(0);
        bool dayAny = parts[2] == "*", weekAny = parts[4] == "*";
        // 去掉秒，一分钟一分钟往回找（按绝对时间退，换算成本地钟点再比，和苹果版一样）。
        var moment = new DateTimeOffset(before.UtcTicks - before.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
        for (int i = 0; i < lookback; i++)
        {
            var c = TimeZoneInfo.ConvertTime(moment, zone);
            bool dayOk = days.Contains(c.Day), weekOk = weekdays.Contains((int)c.DayOfWeek);
            bool dateOk = dayAny && weekAny ? true : dayAny ? weekOk : weekAny ? dayOk : (dayOk || weekOk);
            if (minutes.Contains(c.Minute) && hours.Contains(c.Hour) && months.Contains(c.Month) && dateOk) return moment;
            moment = moment.AddMinutes(-1);
        }
        return null;
    }

    // 今天的只写钟点，别的日子带上月日。
    public static string ClockText(DateTimeOffset date)
    {
        var local = date.ToLocalTime();
        return local.ToString(local.Date == DateTimeOffset.Now.Date ? "HH:mm" : "M月d日 HH:mm", CultureInfo.InvariantCulture);
    }

    static DateTimeOffset? IsoDate(string? text) =>
        !string.IsNullOrEmpty(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    static double? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    static DateTimeOffset? FromMs(JsonNode? node) => Number(node) is double ms ? FromUnix(ms / 1000) : null;
    static DateTimeOffset? FromUnix(double seconds)
    {
        try { return DateTimeOffset.UnixEpoch.AddSeconds(seconds); } catch { return null; }
    }

    // 该跑却没跑：最近一次该跑的时间过了这么久还没有运行记录。
    public static readonly TimeSpan OverdueGrace = TimeSpan.FromMinutes(20);
    // 没写结果的运行：这么久之内还有动静就算“正在跑”，再久就算没跑完就停了。
    static readonly TimeSpan RunningWindow = TimeSpan.FromMinutes(90);

    // Claude 一次定时运行的结果。Category/Detail/NeedsAction 是 Claude 应用在每轮结束时写的 postTurnSummary。
    public sealed record ClaudeRun(DateTimeOffset StartedAt, DateTimeOffset? LastActivity, string? Category, string? Detail, string? NeedsAction);

    const string ClaudeMissed = "（Claude 应用没开、电脑睡着或连不上）";

    // 返回 null：一次性任务已经跑完，不再列。
    public static (string state, bool running, string detail)? ClassifyClaude(JsonObject task, ClaudeRun? lastRun, DateTimeOffset now)
    {
        bool enabled = !(task["enabled"] is JsonValue ev && ev.TryGetValue<bool>(out var e)) || e;
        string? cron = Str(task["cronExpression"]) is { Length: > 0 } c ? c : null;
        if (cron == null && !enabled) return null;
        if (!enabled) return ("paused", false, "在 Claude 应用里是暂停状态");
        var lastRunAt = IsoDate(Str(task["lastRunAt"]));
        if (cron != null && CronPrevious(cron, now - OverdueGrace) is DateTimeOffset due)
        {
            bool ranSince = (lastRunAt is DateTimeOffset a && a >= due.AddMinutes(-1)) || (lastRun != null && lastRun.StartedAt >= due.AddMinutes(-1));
            // 任务是在那次该跑的时间之后才建的，不算漏跑。
            bool existed = FromMs(task["createdAt"]) is not DateTimeOffset created || created < due;
            if (!ranSince && existed) return ("bad", false, $"该在 {ClockText(due)} 跑，没有跑{ClaudeMissed}");
        }
        var fireAt = FromMs(task["fireAt"]);
        if (cron == null && fireAt is DateTimeOffset fire && lastRun == null && lastRunAt == null)
        {
            if (fire > now - OverdueGrace) return ("ok", false, $"约好 {ClockText(fire)} 跑一次");
            return ("bad", false, $"该在 {ClockText(fire)} 跑，没有跑{ClaudeMissed}");
        }
        if (lastRun == null)
        {
            if (cron == null && fireAt == null && lastRunAt == null) return ("ok", false, "手动运行的任务，还没用过");
            return lastRunAt == null ? ("unknown", false, "还没有运行过") : ("unknown", false, $"上次 {ClockText(lastRunAt.Value)} 跑过，找不到这次的运行记录");
        }
        var when = ClockText(lastRun.StartedAt);
        switch (lastRun.Category)
        {
            case "completed": case "review_ready":
                return ("ok", false, $"{when} 跑完" + (lastRun.Detail != null ? "：" + lastRun.Detail : ""));
            case "blocked":
                // Huen 2026-12-06：稿子做好、只是等他审或点名批准的，不算出错，不闪红，照正常显示（写明在等他审）。
                // 真卡住的（要重新登录、授权、额度用完、报错）仍是异常。
                if (IsReviewRequest(lastRun.NeedsAction ?? lastRun.Detail))
                    return ("ok", false, $"{when} 跑完，等你：" + (lastRun.NeedsAction ?? lastRun.Detail));
                return ("bad", false, $"{when} 卡住，要人处理" + ((lastRun.NeedsAction ?? lastRun.Detail) is string why ? "：" + why : ""));
            case null:
                if (now - (lastRun.LastActivity ?? lastRun.StartedAt) < RunningWindow) return ("ok", true, $"{when} 开始，正在跑");
                return ("bad", false, $"{when} 开始，没有跑完就停了");
            default:
                return ("unknown", false, $"{when} 跑过，结果是“{lastRun.Category}”，看不懂这个结果");
        }
    }

    // “要人处理”是不是只是等人审稿、批准或拿主意（Huen 2026-12-07：“请你定”这类问题也不闪红）：
    // 只要没有登录、授权、额度、报错这类真卡住的字，就算在等人，不算出错。
    public static bool IsReviewRequest(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return !System.Text.RegularExpressions.Regex.IsMatch(text, "登录|授权|密码|额度|报错|出错|失败|错误|权限|过期|limit|error|denied|expired", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    static string? Short(JsonNode? node) => Str(node) is { Length: > 0 } s ? (s.Length > 90 ? s[..90] : s) : null;

    // Claude 应用把定时任务记在 %APPDATA%\Claude\claude-code-sessions\<账号>\<组织>\scheduled-tasks.json；
    // 每次运行是同一文件夹里的一个会话文件 local_<编号>.json，带 scheduledTaskId 的就是定时任务跑出来的。
    // 会话文件里只读 scheduledTaskId、createdAt、lastActivityAt 和 postTurnSummary 的三项，对话内容不碰。
    static List<JsonObject> ClaudeTasks()
    {
        var now = DateTimeOffset.Now;
        var rows = new List<JsonObject>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(RoamingAppData, "Claude", "claude-code-sessions");
        if (Directory.Exists(root))
            foreach (var folder in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                         .SelectMany(a => Directory.GetDirectories(a).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)))
            {
                JsonArray? tasks;
                try { tasks = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "scheduled-tasks.json")))?["scheduledTasks"] as JsonArray; }
                catch { continue; }
                if (tasks == null) continue;
                // 每个任务最近一次运行。只看 9 天内改过的会话文件。
                var latest = new Dictionary<string, ClaudeRun>();
                foreach (var file in Directory.EnumerateFiles(folder, "local_*.json"))
                {
                    try
                    {
                        if (now.UtcDateTime - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(9)) continue;
                        if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject session) continue;
                        if (Str(session["scheduledTaskId"]) is not { Length: > 0 } taskId || FromMs(session["createdAt"]) is not DateTimeOffset started) continue;
                        if (latest.TryGetValue(taskId, out var known) && known.StartedAt >= started) continue;
                        var summary = session["postTurnSummary"] as JsonObject;
                        latest[taskId] = new ClaudeRun(started, FromMs(session["lastActivityAt"]),
                            Str(summary?["status_category"]) is { Length: > 0 } cat ? cat : null, Short(summary?["status_detail"]), Short(summary?["needs_action"]));
                    }
                    catch { }   // 读不了的会话文件跳过，等于“找不到这次的运行记录”
                }
                foreach (var entry in tasks.OfType<JsonObject>())
                {
                    if (Str(entry["id"]) is not { Length: > 0 } id || seen.Contains(id)) continue;
                    seen.Add(id);   // 跑完的一次性任务也记下：下面按说明文件补列时不会把它当成“查不到”又列出来
                    var verdict = ClassifyClaude(entry, latest.GetValueOrDefault(id), now);
                    if (verdict == null) continue;
                    var (state, running, detail) = verdict.Value;
                    var cron = Str(entry["cronExpression"]);
                    var schedule = cron.Length > 0 ? Cron(cron) : entry["fireAt"] != null ? "一次性" : "手动";
                    rows.Add(Row("claude:" + id, Str(entry["displayName"]) is { Length: > 0 } dn ? dn : id, "Claude 定时任务", schedule, state, running, detail));
                }
            }
        rows = rows.OrderBy(r => (string?)r["name"] ?? "", StringComparer.Ordinal).ToList();
        // 任务说明在 ~\.claude\scheduled-tasks\<名字>\SKILL.md。说明在、Claude 应用的清单里却查不到的：照样列出来，标成看不出状态。
        var skills = Path.Combine(Home, ".claude", "scheduled-tasks");
        if (Directory.Exists(skills))
            foreach (var dir in Directory.GetDirectories(skills).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                var skill = Path.Combine(dir, "SKILL.md");
                if (seen.Contains(name) || !File.Exists(skill)) continue;
                string description = "";
                try { description = FrontmatterDescription(File.ReadLines(skill).Take(40)); } catch { }
                if (description.Length > 110) description = description[..110];
                rows.Add(Row("claude:" + name, name, "Claude 定时任务", "见 Claude 应用的定时任务", "unknown", false,
                    description.Length == 0 ? "运行记录在 Claude 应用里" : description));
            }
        return rows;
    }

    static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    // Claude 应用的时间规则（分 时 日 月 星期）换成中文；看不懂的照原样显示。
    public static string Cron(string cron)
    {
        var p = cron.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length != 5 || !int.TryParse(p[0], out var m) || !int.TryParse(p[1], out var h) || p[2] != "*" || p[3] != "*")
            return cron.Length == 0 ? "见 Claude 应用的定时任务" : cron;
        var time = $"{h:00}:{m:00}";
        if (p[4] == "*") return "每天 " + time;
        string[] wd = { "日", "一", "二", "三", "四", "五", "六", "日" };
        var days = p[4].Split(',').Select(d => int.TryParse(d, out var n) && n >= 0 && n <= 7 ? "周" + wd[n] : null).ToList();
        return days.Any(d => d == null) ? cron : string.Join("、", days) + " " + time;
    }

    // 只看开头 --- 和 --- 之间的信息块里的 description。没有信息块就什么都不取，正文一行也不显示。
    public static string FrontmatterDescription(IEnumerable<string> lines)
    {
        bool first = true;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (first) { first = false; if (line.TrimStart('﻿') != "---") return ""; continue; }
            if (line == "---") return "";
            if (line.StartsWith("description:")) return line["description:".Length..].Trim(' ', '"', '\'');
        }
        return "";
    }

    // MARK: Codex 自动任务
    // 任务说明在 ~\.codex\automations\<id>\automation.toml（名字、开关、时间规则）。
    // 运行记录照苹果版：~\.codex\sqlite\codex.db（Codex 应用自己的库，只读打开）里有下次该跑的时间、上次跑的时间和每次运行对应的对话；
    // 只读 thread/read 里属于这次调度的轮次，同一对话里的手动追问不能改变自动任务的结果。
    // 启用的任务默认绿色，详情区分未确认与已完成。

    public static (string state, bool running, string detail) ClassifyCodex(string status, DateTimeOffset? nextRunAt, DateTimeOffset? lastRunAt, (string status, DateTimeOffset? at)? turn, DateTimeOffset now)
    {
        if (status.Equals("PAUSED", StringComparison.OrdinalIgnoreCase)) return ("paused", false, "在 Codex 里是暂停状态");
        var fallback = CodexFallback(status);
        if (turn == null && nextRunAt is DateTimeOffset next && now - next > OverdueGrace)
            return (fallback, false, $"计划时间 {ClockText(next)} 已过，未确认运行结果");
        if (turn == null)
            return lastRunAt == null ? (fallback, false, "还没有运行过") : (fallback, false, $"上次触发时间 {ClockText(lastRunAt.Value)}，未确认运行结果");
        var stamp = turn.Value.at ?? lastRunAt;
        var when = stamp != null ? ClockText(stamp.Value) + " " : "";
        return turn.Value.status switch
        {
            "completed" => ("ok", false, $"{when}跑完"),
            "inProgress" => ("ok", true, "正在跑"),
            "failed" => ("bad", false, $"{when}运行失败"),
            "interrupted" => ("bad", false, $"{when}运行被中断"),
            var other => (fallback, false, $"{when}跑过，结果是“{other}”，看不懂这个结果"),
        };
    }

    static string CodexFallback(string status) =>
        status.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase) ? "ok" : "unknown";

    // 调度库和接口时间可能按秒或毫秒记录。只用开始时间核对归属，完成时间只用于展示。
    static DateTimeOffset? CodexStamp(object? value) =>
        value is double d && d > 0 ? FromUnix(d > 1e11 ? d / 1000 : d) : null;

    sealed record CodexRun(string Id, string Thread, DateTimeOffset Trigger, bool Heartbeat);

    const int CodexStartupSeconds = 30;
    static bool SameRun(DateTimeOffset trigger, DateTimeOffset start) =>
        (start - trigger).TotalSeconds is >= -1 and <= CodexStartupSeconds; // 秒级截断和启动延迟

    // 只认平台在轮次开头放的调用标记，不在用户消息、提示词或助手回复中搜索任务编号。
    static bool HasHeartbeatId(JsonObject turn, string id)
    {
        if (turn["items"] is not JsonArray { Count: > 0 } items || items[0] is not JsonObject first ||
            Str(first["type"]) != "functionCallOutput" || Str(first["namespace"]) != "agent" ||
            Str(first["name"]) != "automation_run") return false;
        var header = Str(first["output"]).AsSpan().TrimStart();
        const string tag = "<heartbeat>";
        if (!header.StartsWith(tag, StringComparison.Ordinal)) return false;
        return header[tag.Length..].TrimStart().StartsWith($"<automation_id>{id}</automation_id>", StringComparison.Ordinal);
    }

    static (string status, DateTimeOffset? at)? MatchCodexTurn(CodexRun run, JsonArray turns, bool? threadActive)
    {
        (string, DateTimeOffset?)? match = null;
        // 独立任务有专属运行对话，只检查首轮。共用对话还要核对调度器写入的任务编号。
        int count = run.Heartbeat ? turns.Count : Math.Min(1, turns.Count);
        for (int i = 0; i < count; i++)
        {
            if (turns[i] is not JsonObject turn || CodexStamp(Number(turn["startedAt"])) is not { } start ||
                !SameRun(run.Trigger, start) || (run.Heartbeat && !HasHeartbeatId(turn, run.Id))) continue;
            if (match != null || Str(turn["status"]) is not { Length: > 0 } status) return null;
            var ended = CodexStamp(Number(turn["completedAt"]));
            // 另开的只读接口会把尚未收尾的末轮也报成 interrupted。对话仍在执行或无法查证时先不报警。
            // 刚启动时活动表可能尚未写入，留到下次扫描再核实。
            if (status == "interrupted" && ended == null && i == turns.Count - 1 &&
                (threadActive != false || (DateTimeOffset.UtcNow - start).TotalSeconds < CodexStartupSeconds)) return null;
            match = (status, ended ?? start);
        }
        return match;
    }

    static List<JsonObject> CodexTasks()
    {
        var now = DateTimeOffset.Now;
        // 先按说明文件列任务。
        var tasks = new SortedDictionary<string, (string name, string status, string rrule)>(StringComparer.OrdinalIgnoreCase);
        var folder = Path.Combine(Home, ".codex", "automations");
        if (Directory.Exists(folder))
            foreach (var dir in Directory.GetDirectories(folder))
            {
                var id = Path.GetFileName(dir);
                if (id.StartsWith('.')) continue;
                var file = Path.Combine(dir, "automation.toml");
                if (!File.Exists(file)) continue;
                Dictionary<string, string> keys;
                try { keys = TopLevelKeys(File.ReadAllLines(file), "name", "status", "rrule"); }
                catch { keys = new(); }   // 读不了的文件：任务照样列出来，用文件夹名，状态灰色
                tasks[id] = (keys.GetValueOrDefault("name", ""), keys.GetValueOrDefault("status", ""), keys.GetValueOrDefault("rrule", ""));
            }
        // 再读 Codex 应用的库。库里有而说明文件夹里没有的任务也列上（苹果版就是按库列的）。
        var database = Path.Combine(Home, ".codex", "sqlite", "codex.db");
        var automations = Sqlite.Rows(database, "select id, name, status, kind, rrule, next_run_at, last_run_at, target_thread_id from automations order by name");
        // 独立任务只认可最新且唯一的运行对话。先统一时间单位，再取最新记录。
        var runs = automations == null ? null : Sqlite.Rows(database, """
            with runs as (
                select automation_id, thread_id,
                    case when created_at > 1e11 then created_at else created_at * 1000 end as ms
                from automation_runs
            )
            select automation_id, thread_id, ms from runs
            where (automation_id, ms) in (select automation_id, max(ms) from runs group by automation_id)
            group by automation_id having count(*) = 1
            """);
        var threadOf = new Dictionary<string, (string thread, DateTimeOffset created)>();
        foreach (var run in runs ?? new())
            if (run.GetValueOrDefault("automation_id") is string a && run.GetValueOrDefault("thread_id") is string t &&
                CodexStamp(run.GetValueOrDefault("ms")) is { } created) threadOf[a] = (t, created);
        var info = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
        var wanted = new List<CodexRun>();
        foreach (var row in automations ?? new())
        {
            if (row.GetValueOrDefault("id") is not string id) continue;
            info[id] = row;
            var known = tasks.GetValueOrDefault(id);
            string Pick(string key, string fallback) => row.GetValueOrDefault(key) is string s && s.Length > 0 ? s : fallback ?? "";
            tasks[id] = (Pick("name", known.name), Pick("status", known.status), Pick("rrule", known.rrule));
            if (tasks[id].status.Equals("PAUSED", StringComparison.OrdinalIgnoreCase) ||
                CodexStamp(row.GetValueOrDefault("last_run_at")) is not { } trigger) continue;
            var kind = row.GetValueOrDefault("kind") as string;
            if (kind == "heartbeat" && row.GetValueOrDefault("target_thread_id") is string { Length: > 0 } thread)
                wanted.Add(new(id, thread, trigger, true));
            else if (kind == "cron" && threadOf.TryGetValue(id, out var run) && run.thread.Length > 0 && SameRun(trigger, run.created))
                wanted.Add(new(id, run.thread, trigger, false));
        }
        var activeThreads = Sqlite.Rows(database, "select distinct thread_id from active_chat_turns")?
            .Select(r => r.GetValueOrDefault("thread_id")).OfType<string>().ToHashSet();
        var turns = CodexTurnStatus(wanted, activeThreads);
        var rows = new List<JsonObject>();
        foreach (var (id, task) in tasks)
        {
            string schedule;
            try { schedule = Rrule(task.rrule); } catch { schedule = "见 Codex 应用"; }
            (string state, bool running, string detail) result;
            if (info.TryGetValue(id, out var row))
                result = ClassifyCodex(task.status, CodexStamp(row.GetValueOrDefault("next_run_at")), CodexStamp(row.GetValueOrDefault("last_run_at")),
                    turns.TryGetValue(id, out var turn) ? turn : null, now);
            else if (task.status.Equals("PAUSED", StringComparison.OrdinalIgnoreCase))
                result = ("paused", false, "在 Codex 里是暂停状态");
            else
                result = (CodexFallback(task.status), false, automations == null ? "读不到 Codex 的运行记录，看不出这次跑了没有" : "Codex 的运行记录里没有这个任务，看不出这次跑了没有");
            rows.Add(Row("codex:" + id, task.name.Length > 0 ? task.name : id, "Codex 自动任务", schedule, result.state, result.running, result.detail));
        }
        return rows;
    }

    // 每条对话只读一次，按任务分别取本次运行的状态。无法确定归属时留空。
    // 只发 initialize 和 thread/read 两种请求，都是只读的；不让它跑任何任务。
    static Dictionary<string, (string status, DateTimeOffset? at)> CodexTurnStatus(List<CodexRun> wanted, HashSet<string>? activeThreads, int timeoutSeconds = 25)
    {
        var result = new Dictionary<string, (string, DateTimeOffset?)>(StringComparer.OrdinalIgnoreCase);
        var threads = wanted.GroupBy(r => r.Thread).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var engine = Ai.Engine("codex");
        if (threads.Count == 0 || engine == null || Ai.Locate(engine) is not string tool) return result;
        var ext = Path.GetExtension(tool).ToLowerInvariant();
        // 假工具（.ps1，测试用）交给 PowerShell 跑；npm 装的 .cmd 外壳交给 cmd 跑（参数只有一个固定的词，不怕 cmd 改坏）。
        var info = ext == ".ps1" ? new System.Diagnostics.ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", tool } }
            : ext is ".cmd" or ".bat" ? new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe") { ArgumentList = { "/d", "/c", tool } }
            : new System.Diagnostics.ProcessStartInfo(tool);
        info.ArgumentList.Add("app-server");
        info.UseShellExecute = false; info.CreateNoWindow = true;
        info.RedirectStandardInput = true; info.RedirectStandardOutput = true; info.RedirectStandardError = true;
        info.StandardInputEncoding = info.StandardOutputEncoding = info.StandardErrorEncoding = new System.Text.UTF8Encoding(false);
        info.Environment["PATH"] = Ai.SearchPath;
        System.Diagnostics.Process process;
        try { process = System.Diagnostics.Process.Start(info)!; } catch { return result; }
        using (process)
        {
            var replies = new System.Collections.Concurrent.ConcurrentDictionary<int, JsonObject>();
            using var signal = new SemaphoreSlim(0);
            // 一行一个回答。后台读，主线程按编号等；读线程在进程结束（管道关掉）时自己退出。
            var reader = new Thread(() =>
            {
                try
                {
                    while (process.StandardOutput.ReadLine() is string line)
                    {
                        try
                        {
                            if (JsonNode.Parse(line) is JsonObject o && o["id"] is JsonValue v && v.TryGetValue<int>(out var id)) { replies[id] = o; signal.Release(); }
                        }
                        catch { }   // 不是 JSON 的行（日志之类）不管
                    }
                }
                catch { }
                try { signal.Release(); } catch { }
            }) { IsBackground = true };
            reader.Start();
            _ = process.StandardError.ReadToEndAsync();   // 错误输出读掉不用，免得管道写满卡住
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            void Send(JsonObject o) { try { process.StandardInput.WriteLine(o.ToJsonString()); process.StandardInput.Flush(); } catch { } }
            JsonObject? Wait(int id)
            {
                while (DateTime.UtcNow < deadline)
                {
                    if (replies.TryRemove(id, out var reply)) return reply;
                    if (process.HasExited && !reader.IsAlive) return replies.GetValueOrDefault(id);
                    signal.Wait(500);
                }
                return null;
            }
            try
            {
                Send(new JsonObject { ["id"] = 1, ["method"] = "initialize", ["params"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "taskdeck", ["version"] = "0.1" } } });
                if (Wait(1) == null) return result;
                Send(new JsonObject { ["method"] = "initialized" });
                for (int i = 0; i < threads.Count; i++)
                {
                    Send(new JsonObject { ["id"] = 10 + i, ["method"] = "thread/read", ["params"] = new JsonObject { ["threadId"] = threads[i].Key, ["includeTurns"] = true } });
                    var reply = Wait(10 + i);
                    if (reply == null) break;
                    if (reply["result"]?["thread"]?["turns"] is JsonArray { Count: > 0 } turns)
                        foreach (var run in threads[i])
                            if (MatchCodexTurn(run, turns, activeThreads?.Contains(run.Thread)) is { } matched)
                                result[run.Id] = matched;
                }
            }
            finally
            {
                try { process.StandardInput.Close(); } catch { }
                try { if (!process.HasExited) process.Kill(true); } catch { }
            }
        }
        return result;
    }

    // 只读地读一个 SQLite 库。用 Windows 自带的 winsqlite3.dll（苹果版用系统自带的 sqlite3 命令），不用装任何东西。
    static class Sqlite
    {
        const string Dll = "winsqlite3";
        [DllImport(Dll)] static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Dll)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Dll)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Dll)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport(Dll)] static extern int sqlite3_step(IntPtr statement);
        [DllImport(Dll)] static extern int sqlite3_finalize(IntPtr statement);
        [DllImport(Dll)] static extern int sqlite3_column_count(IntPtr statement);
        [DllImport(Dll)] static extern IntPtr sqlite3_column_name(IntPtr statement, int column);
        [DllImport(Dll)] static extern int sqlite3_column_type(IntPtr statement, int column);
        [DllImport(Dll)] static extern double sqlite3_column_double(IntPtr statement, int column);
        [DllImport(Dll)] static extern IntPtr sqlite3_column_text(IntPtr statement, int column);

        const int OpenReadOnly = 1, RowReady = 100, Done = 101, TypeInteger = 1, TypeFloat = 2, TypeText = 3;

        // 每行一个字典：数字都给成 double，文字给成 string，别的（空值、二进制）给 null。
        // 库不存在、打不开、表不存在：返回 null（调用方当成“读不到”）。
        public static List<Dictionary<string, object?>>? Rows(string database, string query)
        {
            if (!File.Exists(database)) return null;
            IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
            try
            {
                if (sqlite3_open_v2(System.Text.Encoding.UTF8.GetBytes(database + "\0"), out db, OpenReadOnly, IntPtr.Zero) != 0) return null;
                sqlite3_busy_timeout(db, 2000);   // Codex 正在写库时等一等，不是马上放弃
                var sql = System.Text.Encoding.UTF8.GetBytes(query + "\0");
                if (sqlite3_prepare_v2(db, sql, -1, out statement, IntPtr.Zero) != 0) return null;
                var rows = new List<Dictionary<string, object?>>();
                int columns = sqlite3_column_count(statement), code;
                while ((code = sqlite3_step(statement)) == RowReady)
                {
                    var row = new Dictionary<string, object?>();
                    for (int i = 0; i < columns; i++)
                    {
                        var name = Marshal.PtrToStringUTF8(sqlite3_column_name(statement, i)) ?? "";
                        row[name] = sqlite3_column_type(statement, i) switch
                        {
                            TypeInteger or TypeFloat => sqlite3_column_double(statement, i),
                            TypeText => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i)),
                            _ => null,
                        };
                    }
                    rows.Add(row);
                }
                return code == Done ? rows : null;
            }
            catch { return null; }   // 这台电脑上没有 winsqlite3.dll 之类
            finally
            {
                if (statement != IntPtr.Zero) sqlite3_finalize(statement);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
        }
    }

    // 自检（照苹果版 Scanner.selfTest）：只测判断规则，不读任何真实文件。命令行：TaskDeck.exe --scanner-selftest
    public static bool SelfTest(Action<string> print)
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        var zone = TimeZoneInfo.Local;
        DateTimeOffset At(int day, int hour, int minute)
        {
            var local = new DateTime(2026, 11, day, hour, minute, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        var fixedNow = At(25, 10, 7);   // 周三
        Check(CronPrevious("0 9,13,17 * * *", fixedNow, zone) == At(25, 9, 0), "cron 列表");
        Check(CronPrevious("*/15 * * * *", fixedNow, zone) == At(25, 10, 0), "cron 步长");
        Check(CronPrevious("30 18 * * 1-5", fixedNow, zone) == At(24, 18, 30), "cron 工作日");
        Check(CronPrevious("0 9 * * 0", fixedNow, zone) == At(22, 9, 0), "cron 周日");
        Check(CronPrevious("0 9 * * 7", fixedNow, zone) == At(22, 9, 0), "cron 周日写成 7");
        Check(CronPrevious("bad", fixedNow, zone) == null, "cron 写错");
        Check(CronPrevious("0 9 31 2 *", fixedNow, zone) == null, "cron 8 天内没有该跑的时间");
        var now = DateTimeOffset.Now;
        string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        double Ms(DateTimeOffset t) => t.ToUnixTimeMilliseconds();
        JsonObject fresh() => new() { ["enabled"] = true, ["cronExpression"] = "* * * * *", ["lastRunAt"] = Iso(now), ["createdAt"] = 0.0 };
        Check(ClassifyClaude(fresh(), new ClaudeRun(now, now, "completed", "好", null), now)?.state == "ok", "Claude 跑完");
        Check(ClassifyClaude(fresh(), new ClaudeRun(now, now, "blocked", null, "要登录"), now)?.state == "bad", "Claude 卡住");
        Check(ClassifyClaude(fresh(), new ClaudeRun(now.AddHours(-3), now.AddHours(-3), null, null, null), now)?.state == "bad", "Claude 没跑完就停");
        Check(ClassifyClaude(fresh(), new ClaudeRun(now, now, null, null, null), now)?.running == true, "Claude 正在跑");
        Check(ClassifyClaude(fresh(), new ClaudeRun(now, now, "weird", null, null), now)?.state == "unknown", "Claude 看不懂的结果");
        var stale = new JsonObject { ["enabled"] = true, ["cronExpression"] = "0 * * * *", ["lastRunAt"] = Iso(now.AddHours(-5)), ["createdAt"] = 0.0 };
        Check(ClassifyClaude(stale, null, now)?.state == "bad", "Claude 该跑没跑");
        // 20 分钟宽限：每小时整点跑的任务，上一次是上上个整点跑的。离这个整点不到 20 分钟时还不算漏跑，过了才算。
        var hour = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerHour, TimeSpan.Zero);
        var hourly = new JsonObject { ["enabled"] = true, ["cronExpression"] = $"{hour.ToLocalTime().Minute} * * * *", ["lastRunAt"] = Iso(hour.AddHours(-1)), ["createdAt"] = 0.0 };
        var earlier = new ClaudeRun(hour.AddHours(-1), hour.AddHours(-1), "completed", null, null);
        Check(ClassifyClaude(hourly, earlier, hour.AddMinutes(19))?.state == "ok", "Claude 宽限期内不算漏跑");
        Check(ClassifyClaude(hourly, earlier, hour.AddMinutes(21))?.state == "bad", "Claude 过了宽限期算漏跑");
        var young = new JsonObject { ["enabled"] = true, ["cronExpression"] = "0 * * * *", ["createdAt"] = Ms(now) };
        Check(ClassifyClaude(young, null, now)?.state == "unknown", "刚建的任务不算漏跑");
        Check(ClassifyClaude(new JsonObject { ["enabled"] = false, ["fireAt"] = 1.0 }, null, now) == null, "一次性任务跑完不列");
        Check(ClassifyClaude(new JsonObject { ["enabled"] = false, ["cronExpression"] = "0 9 * * *" }, null, now)?.state == "paused", "Claude 暂停");
        Check(ClassifyClaude(new JsonObject { ["enabled"] = true, ["fireAt"] = Ms(now.AddHours(1)) }, null, now)?.state == "ok", "一次性任务还没到点");
        Check(ClassifyClaude(new JsonObject { ["enabled"] = true, ["fireAt"] = Ms(now.AddHours(-1)) }, null, now)?.state == "bad", "一次性任务过点没跑");
        Check(ClassifyClaude(new JsonObject { ["enabled"] = true }, null, now)?.state == "ok", "手动任务没用过");
        Check(ClassifyCodex("ACTIVE", now.AddMinutes(10), now, ("completed", now), now).state == "ok", "Codex 跑完");
        Check(ClassifyCodex("ACTIVE", now.AddMinutes(10), now, ("failed", now), now).state == "bad", "Codex 失败");
        Check(ClassifyCodex("ACTIVE", now.AddMinutes(10), now, ("interrupted", now), now).state == "bad", "Codex 被中断");
        Check(ClassifyCodex("ACTIVE", now.AddMinutes(10), now, ("inProgress", now), now).running, "Codex 正在跑");
        Check(ClassifyCodex("ACTIVE", now.AddHours(-1), now, ("completed", now), now).state == "ok", "Codex 仅计划时间过期不覆盖完成结果");
        Check(ClassifyCodex("ACTIVE", now.AddMinutes(-19), now, ("completed", now), now).state == "ok", "Codex 宽限期内不算漏跑");
        Check(ClassifyCodex("PAUSED", null, null, null, now).state == "paused", "Codex 暂停");
        Check(ClassifyCodex("ACTIVE", now.AddMinutes(10), now, null, now).state == "ok", "Codex 读不到结果默认绿色");
        Check(ClassifyCodex("ACTIVE", null, now, ("other", now), now).state == "ok", "Codex 未识别结果默认绿色");
        Check(ClassifyCodex("", null, null, null, now).state == "unknown", "无法确认启用时保留未知");
        var startup = new CodexRun("a", "t", now, false);
        var tail = new JsonObject { ["status"] = "interrupted", ["startedAt"] = Ms(now) };
        var timeline = new JsonArray(tail);
        Check(MatchCodexTurn(startup, timeline, false) == null, "启动时尚无活动标记不报中断");
        tail["completedAt"] = Ms(now);
        Check(MatchCodexTurn(startup, timeline, false)?.status == "interrupted", "有明确结束时间的中断照常提醒");
        tail.Remove("completedAt");
        tail["startedAt"] = Ms(now.AddMinutes(-2));
        Check(MatchCodexTurn(startup with { Trigger = now.AddMinutes(-2) }, timeline, null) == null, "无法读取活动表时不推断末轮中断");
        print(failures.Count == 0 ? "scanner selftest: passed" : "scanner selftest: FAILED " + string.Join("，", failures));
        return failures.Count == 0;
    }

    // 只取 TOML 最外层、单行的这几个键。多行字符串（prompt 一般是这种）整段跳过，里面的字不会被当成键。
    // 双引号多行字符串里 \""" 是转义，不算结束；单引号多行字符串没有转义。
    public static Dictionary<string, string> TopLevelKeys(IEnumerable<string> lines, params string[] wanted)
    {
        var result = new Dictionary<string, string>();
        string? closing = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (closing != null)
            {
                if (ClosesAt(raw, closing, 0) >= 0) closing = null;
                continue;
            }
            if (line.StartsWith('[')) break;   // 到了子表，后面不是最外层了
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            foreach (var quote in new[] { "\"\"\"", "'''" })
                if (value.StartsWith(quote) && ClosesAt(value, quote, 3) < 0) { closing = quote; break; }
            if (closing != null || !wanted.Contains(key)) continue;
            result[key] = Unquote(value);
        }
        return result;
    }

    // 在 text 里从 start 起找多行字符串的结束引号；双引号的要跳过前面有奇数个反斜杠的。找不到返回 -1。
    static int ClosesAt(string text, string quote, int start)
    {
        for (int at = text.IndexOf(quote, start, StringComparison.Ordinal); at >= 0; at = text.IndexOf(quote, at + 1, StringComparison.Ordinal))
        {
            if (quote == "'''") return at;
            int slashes = 0;
            for (int i = at - 1; i >= 0 && text[i] == '\\'; i--) slashes++;
            if (slashes % 2 == 0) return at;
        }
        return -1;
    }

    static string Unquote(string value)
    {
        if (value.StartsWith('"'))
        {
            int end = value.LastIndexOf('"');
            if (end > 0) { try { return JsonSerializer.Deserialize<string>(value[..(end + 1)]) ?? ""; } catch { return value[1..end]; } }
        }
        if (value.StartsWith('\'')) { int end = value.LastIndexOf('\''); if (end > 0) return value[1..end]; }
        return value;
    }

    // Codex 的时间规则（RRULE）换成中文；看不懂的照原样截短（苹果版一律照原样截 60 个字）。
    public static string Rrule(string text)
    {
        text = text.Replace("\\n", "\n").Trim();
        if (text.Length == 0) return "见 Codex 应用";
        // 可能是 DTSTART:...\nRRULE:... 两行，只看 RRULE/RDATE 那一行。
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("RDATE:", StringComparison.OrdinalIgnoreCase))
                   ?? text.Split('\n')[0].Trim();
        var upper = line.ToUpperInvariant();
        if (upper.StartsWith("RDATE:")) return $"按指定日期（{upper[6..].Split(',').Length} 次）";
        if (upper.StartsWith("RRULE:")) upper = upper[6..];
        var parts = new Dictionary<string, string>();
        foreach (var p in upper.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)) parts[p[0]] = p[1];   // 重复的键以后一个为准
        int interval = parts.TryGetValue("INTERVAL", out var iv) && int.TryParse(iv, out var i) && i > 0 ? i : 1;
        string clock = "";
        if (parts.TryGetValue("BYHOUR", out var hours))
        {
            var hs = hours.Split(',');
            var ms = parts.TryGetValue("BYMINUTE", out var mins) ? mins.Split(',') : new[] { "0" };
            clock = hs.Length == 1 && ms.Length == 1 && int.TryParse(hs[0], out var h) && int.TryParse(ms[0], out var m) ? $" {h:00}:{m:00}" : $"，一天 {hs.Length * ms.Length} 次";
        }
        string days = "";
        if (parts.TryGetValue("BYDAY", out var byDay))
        {
            var names = new Dictionary<string, string> { ["MO"] = "一", ["TU"] = "二", ["WE"] = "三", ["TH"] = "四", ["FR"] = "五", ["SA"] = "六", ["SU"] = "日" };
            days = byDay == "MO,TU,WE,TH,FR" ? "周一到周五" : "周" + string.Join("、", byDay.Split(',').Select(d => names.GetValueOrDefault(d, d)));
        }
        string monthDays = parts.TryGetValue("BYMONTHDAY", out var md) ? $" {md.Replace(",", "、")} 日" : "";
        string Every(string unit, string one) => interval == 1 ? one : $"每 {interval} {unit}";
        return parts.GetValueOrDefault("FREQ") switch
        {
            "MINUTELY" => $"每 {interval} 分钟",
            "HOURLY" => Every("小时", "每小时"),
            "DAILY" => Every("天", "每天") + clock,
            "WEEKLY" => (interval == 1 && days.Length > 0 ? days : Every("周", "每周") + (days.Length > 0 ? $"（{days}）" : "")) + clock,
            "MONTHLY" => Every("个月", "每月") + monthDays + clock,
            _ => line[..Math.Min(60, line.Length)],
        };
    }
}
