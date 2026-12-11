using System.Globalization;
using System.Text;
using System.Text.Json;

namespace TaskDeck;

// 工卡上的日期、钟点都按多伦多时间（和苹果版一样）。
static class Toronto
{
    public static readonly TimeZoneInfo Zone = Find();
    public static bool IsFallback { get; private set; }   // 系统里找不到多伦多时区，改用了本机时区（工卡诊断里会写出来）

    static TimeZoneInfo Find()
    {
        foreach (var id in new[] { "America/Toronto", "Eastern Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
        IsFallback = true;
        return TimeZoneInfo.Local;
    }

    public static DateTime Local(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone).DateTime;
    public static string Day(DateTimeOffset moment) => Local(moment).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Clock(DateTimeOffset moment) => Local(moment).ToString("HH:mm", CultureInfo.InvariantCulture);

    // 多伦多某一天的某个钟点，换成绝对时刻。
    public static DateTimeOffset At(int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        // 夏令时开始那天不存在的钟点（02:00~02:59），往后挪一小时，和苹果版 Calendar 的做法一样。
        if (Zone.IsInvalidTime(local)) local = local.AddHours(1);
        // 夏令时结束那天重复的一小时（01:00~01:59）：取第一次出现（夏令时），和苹果版一样。
        var offset = Zone.IsAmbiguousTime(local) ? Zone.GetAmbiguousTimeOffsets(local).Max() : Zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }
}

// 上班 / 下班（REQ-13）。照苹果版 Attendance（main.swift 199~326）：一天可以打多段，记在 attendance.json（只存本机）。
// 忘了按下班不猜时间：下次按上班时先问“那天几点走的”，说不记得就标成“没打下班卡”。
static class Attendance
{
    public sealed class Segment
    {
        public string Date = "";
        public DateTimeOffset Start;
        public DateTimeOffset? End;
        public bool? Missing;
    }

    public sealed class Store { public List<Segment> Segments = new(); }

    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(16);   // 一段开着超过 16 小时，就当是忘了按下班

    public static string FilePath => Path.Combine(Paths.SupportDir, "attendance.json");

    // MARK: 读写。格式和苹果版 JSONEncoder（.iso8601、prettyPrinted、sortedKeys）一样，两边的文件可以互相拿来用。

    public static Store Load(string? path = null)
    {
        try { return Parse(File.ReadAllText(path ?? FilePath)) ?? new Store(); }
        catch { return new Store(); }
    }

    static Store? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var store = new Store();
            foreach (var item in doc.RootElement.GetProperty("segments").EnumerateArray())
            {
                var s = new Segment
                {
                    Date = item.GetProperty("date").GetString() ?? "",
                    Start = ParseTime(item.GetProperty("start").GetString()),
                };
                if (item.TryGetProperty("end", out var end) && end.ValueKind != JsonValueKind.Null) s.End = ParseTime(end.GetString());
                if (item.TryGetProperty("missing", out var missing) && missing.ValueKind is JsonValueKind.True or JsonValueKind.False) s.Missing = missing.GetBoolean();
                store.Segments.Add(s);
            }
            return store;
        }
        catch { return null; }
    }

    static DateTimeOffset ParseTime(string? text) =>
        DateTimeOffset.Parse(text ?? throw new FormatException(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string Serialize(Store store)
    {
        // 苹果版的样子：两个空格缩进，“键 : 值”中间有空格，键按字母排，没有值的可选键不写。
        var sb = new StringBuilder();
        sb.Append("{\n  \"segments\" : [");
        for (int i = 0; i < store.Segments.Count; i++)
        {
            var s = store.Segments[i];
            var fields = new List<string> { $"\"date\" : {JsonSerializer.Serialize(s.Date)}" };
            if (s.End is DateTimeOffset end) fields.Add($"\"end\" : \"{Iso(end)}\"");
            if (s.Missing is bool missing) fields.Add($"\"missing\" : {(missing ? "true" : "false")}");
            fields.Add($"\"start\" : \"{Iso(s.Start)}\"");
            sb.Append(i == 0 ? "\n" : ",\n").Append("    {\n      ").Append(string.Join(",\n      ", fields)).Append("\n    }");
        }
        sb.Append(store.Segments.Count == 0 ? "\n\n  ]\n}" : "\n  ]\n}");
        return sb.ToString();
    }

    // 文件在但读不懂时不覆盖它（免得把记录冲掉），返回 false。
    public static bool Save(Store store, string? path = null)
    {
        path ??= FilePath;
        try
        {
            if (File.Exists(path))
            {
                var old = File.ReadAllText(path);
                if (old.Length > 0 && Parse(old) == null) return false;
            }
            AtomicFile.Write(path, Serialize(store));
            return true;
        }
        catch { return false; }
    }

    // MARK: 规则（逐条照苹果版）

    public static int? OpenIndex(Store store)
    {
        for (int i = store.Segments.Count - 1; i >= 0; i--)
            if (store.Segments[i].End == null && store.Segments[i].Missing != true) return i;
        return null;
    }

    // 开着的那一段是不是“忘了按下班”留下的。
    public static int? StaleIndex(Store store, DateTimeOffset now) =>
        OpenIndex(store) is int index && now - store.Segments[index].Start > StaleAfter ? index : null;

    // 按一下按钮：返回 "in"（刚上班）或 "out"（刚下班）。有忘打的段时调用方要先 CloseStale。
    public static string Toggle(Store store, DateTimeOffset now)
    {
        if (OpenIndex(store) is int index) { store.Segments[index].End = now; return "out"; }
        store.Segments.Add(new Segment { Date = Toronto.Day(now), Start = now });
        return "in";
    }

    // “HH:MM” 换成某一天的那个时刻；写错了给 null。
    public static DateTimeOffset? Moment(string text, string dayText)
    {
        var parts = text.Trim().Replace("：", ":").Split(':', StringSplitOptions.RemoveEmptyEntries);
        // 数字前后不许有空格（苹果版 Int(" 30") 也不认）。
        const NumberStyles digits = NumberStyles.None;
        if (parts.Length != 2 || !int.TryParse(parts[0], digits, CultureInfo.InvariantCulture, out var h) || !int.TryParse(parts[1], digits, CultureInfo.InvariantCulture, out var m) || h is < 0 or > 23 || m is < 0 or > 59) return null;
        var d = dayText.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(p => int.TryParse(p, out var n) ? n : -1).Where(n => n >= 0).ToArray();
        if (d.Length != 3) return null;
        try { return Toronto.At(d[0], d[1], d[2], h, m); } catch { return null; }
    }

    // 补上忘打的下班时间。text 为 null 是“不记得”：标成没打下班卡，不算时长。时间比上班还早，就当是过了半夜才走。
    public static bool CloseStale(Store store, int index, string? text, DateTimeOffset now)
    {
        if (text == null) { store.Segments[index].Missing = true; return true; }
        var segment = store.Segments[index];
        if (Moment(text, segment.Date) is not DateTimeOffset end) return false;
        if (end <= segment.Start) end = end.AddDays(1);
        if (end > now) return false;
        segment.End = end;
        return true;
    }

    // 今天已经结束的各段加起来多少秒，以及正在上班的那一段从几点开始。
    public static (int Closed, DateTimeOffset? Since, bool Missing) Today(Store store, DateTimeOffset now)
    {
        var key = Toronto.Day(now);
        int closed = 0;
        foreach (var s in store.Segments.Where(s => s.Date == key))
            if (s.End is DateTimeOffset end) closed += Math.Max(0, (int)(end - s.Start).TotalSeconds);
        var open = OpenIndex(store) is int i ? store.Segments[i] : null;
        if (open != null && open.Date != key) return (0, open.Start, false);   // 过了半夜还没下班：接着算这一段
        return (closed, open?.Start, store.Segments.Any(s => s.Date == key && s.Missing == true));
    }

    // 改今天的时间：每行一段 “09:02-12:10”，正在上班的最后一段写 “13:05-”。
    public static string EditText(Store store, string key) =>
        string.Join("\n", store.Segments.Where(s => s.Date == key && s.Missing != true)
            .Select(s => Toronto.Clock(s.Start) + "-" + (s.End is DateTimeOffset e ? Toronto.Clock(e) : "")));

    public static string? ApplyEdit(Store store, string key, string text, DateTimeOffset now)
    {
        var fresh = new List<Segment>();
        var lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        for (int number = 0; number < lines.Count; number++)
        {
            var line = lines[number];
            var parts = line.Replace("－", "-").Replace("~", "-").Split('-');
            if (parts.Length != 2 || Moment(parts[0], key) is not DateTimeOffset start) return $"第 {number + 1} 行看不懂：{line}。要写成 09:02-12:10";
            DateTimeOffset? end = null;
            if (parts[1].Trim().Length > 0)
            {
                if (Moment(parts[1], key) is not DateTimeOffset value || value <= start) return $"第 {number + 1} 行的下班时间要晚于上班时间：{line}";
                end = value;
            }
            else if (number != lines.Count - 1) return "只有最后一行可以不写下班时间（表示还在上班）";
            if (fresh.Count > 0 && fresh[^1].End is DateTimeOffset lastEnd && start < lastEnd) return $"第 {number + 1} 行和上一行的时间重叠了";
            if (start > now || (end ?? now) > now) return $"第 {number + 1} 行的时间还没到：{line}";
            fresh.Add(new Segment { Date = key, Start = start, End = end });
        }
        if (fresh.Count > 0 && fresh[^1].End == null && OpenIndex(store) is int open && store.Segments[open].Date != key) return "之前还有一段没下班，先把那一段处理掉";
        store.Segments.RemoveAll(s => s.Date == key && s.Missing != true);
        store.Segments.AddRange(fresh);
        var sorted = store.Segments.OrderBy(s => s.Start).ToList();   // 稳定排序
        store.Segments.Clear(); store.Segments.AddRange(sorted);
        return null;
    }

    // 给完整工作台的 recap.attendance：最近 7 天（新的在前），形状照 demo-status.json。
    // 苹果版这一块由外部程序生成（不在源码包里），Windows 版自己从 attendance.json 算。
    public static System.Text.Json.Nodes.JsonArray RecapRows(Store store, DateTimeOffset now, int days = 7)
    {
        var rows = new System.Text.Json.Nodes.JsonArray();
        var keys = store.Segments.Select(s => s.Date).Distinct().OrderByDescending(d => d, StringComparer.Ordinal).Take(days);
        foreach (var key in keys)
        {
            var segments = new System.Text.Json.Nodes.JsonArray();
            int seconds = 0; bool missing = false;
            foreach (var s in store.Segments.Where(s => s.Date == key))
            {
                bool m = s.Missing == true;
                missing |= m;
                // 只算已经结束的段（和 demo-status.json 一样，开着的那段写“上班中”，不计入）。这样数据不会每分钟都变，
                // 忘了按下班的旧段也不会越涨越大。
                if (s.End is DateTimeOffset e && !m) seconds += Math.Max(0, (int)(e - s.Start).TotalSeconds);
                segments.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["from"] = Toronto.Clock(s.Start),
                    ["to"] = s.End is DateTimeOffset end ? Toronto.Clock(end) : null,
                    ["missing"] = m,
                });
            }
            rows.Add(new System.Text.Json.Nodes.JsonObject { ["date"] = key, ["segments"] = segments, ["minutes"] = seconds / 60, ["missing"] = missing });
        }
        return rows;
    }

    // 自测：只在给的临时目录里写文件。检查项和苹果版 selfTest 一样。
    public static bool SelfTest(string directory, Action<string> print)
    {
        var path = Path.Combine(directory, "attendance.json");
        bool ok = true;
        void Check(string name, bool pass) { if (!pass) { ok = false; print("FAIL " + name); } }
        var t0 = Moment("09:00", "2026-11-20")!.Value;
        var store = new Store();
        Check("in", Toggle(store, t0) == "in");
        Check("since", Today(store, t0.AddMinutes(10)).Since == t0);
        Check("out", Toggle(store, t0.AddHours(3)) == "out");
        Check("second in", Toggle(store, t0.AddHours(4)) == "in");
        Check("second out", Toggle(store, t0.AddHours(9)) == "out");
        Check("total 8h", Today(store, t0.AddHours(10)).Closed == 8 * 3600);
        Check("save", Save(store, path)); Check("reload", Load(path).Segments.Count == 2);
        Check("edit text", EditText(store, "2026-11-20") == "09:00-12:00\n13:00-18:00");
        Check("edit ok", ApplyEdit(store, "2026-11-20", "09:30-12:00\n13:00-", t0.AddHours(10)) == null && Today(store, t0.AddHours(10)).Closed == 9000);
        Check("edit bad", ApplyEdit(store, "2026-11-20", "12:00-09:00", t0.AddHours(10)) != null && store.Segments.Count == 2);
        // 忘了按下班：第二天早上那一段已经开了 20 小时
        var next = t0.AddHours(24);
        Check("stale", StaleIndex(store, next) == 1 && StaleIndex(store, t0.AddHours(12)) == null);
        var a = Clone(store);
        Check("fill", CloseStale(a, 1, "18:30", next) && Today(a, next).Since == null && a.Segments[1].End == Moment("18:30", "2026-11-20"));
        Check("fill bad", !CloseStale(a, 1, "abc", next));
        var b = Clone(store);
        Check("after midnight", CloseStale(b, 1, "01:00", next) && b.Segments[1].End == Moment("01:00", "2026-11-21"));
        var c = Clone(store);
        Check("forgot", CloseStale(c, 1, null, next) && OpenIndex(c) == null && Toggle(c, next) == "in" && c.Segments.Count == 3);
        File.WriteAllText(path, "{broken");
        Check("no overwrite", !Save(store, path) && File.ReadAllText(path) == "{broken");
        // Windows 版加的：苹果版写出的文件能读，再写出来一字不差。
        const string mac = "{\n  \"segments\" : [\n    {\n      \"date\" : \"2026-11-20\",\n      \"end\" : \"2026-11-20T17:00:00Z\",\n      \"start\" : \"2026-11-20T14:00:00Z\"\n    },\n    {\n      \"date\" : \"2026-11-20\",\n      \"missing\" : true,\n      \"start\" : \"2026-11-20T18:00:00Z\"\n    }\n  ]\n}";
        Check("mac format roundtrip", Parse(mac) is Store parsed && Serialize(parsed) == mac);
        Check("toronto day", Toronto.Day(DateTimeOffset.Parse("2026-11-21T03:00:00Z")) == "2026-11-20");
        // Windows 版补的检查：
        Check("empty format", Serialize(new Store()) == "{\n  \"segments\" : [\n\n  ]\n}");
        Check("fill later than now", !CloseStale(Clone(store), 1, "23:00", Moment("20:00", "2026-11-20")!.Value.AddMinutes(1)));
        Check("spaces in time", Moment("09 : 30", "2026-11-20") == null && Moment("09：30", "2026-11-20") != null);
        // 夏令时：秋天重复的 01:30 取第一次（夏令时 -4），春天不存在的 02:30 往后挪一小时（和苹果版一样）。
        Check("dst fall", Moment("01:30", "2026-11-01") == DateTimeOffset.Parse("2026-11-01T05:30:00Z"));
        Check("dst spring", Moment("02:30", "2026-03-08") == DateTimeOffset.Parse("2026-03-08T07:30:00Z"));
        var e = new Store();
        var noon = Moment("23:00", "2026-11-20")!.Value;
        Check("edit gap", ApplyEdit(e, "2026-11-20", "09:00-\n13:00-14:00", noon) == "只有最后一行可以不写下班时间（表示还在上班）");
        Check("edit overlap", ApplyEdit(e, "2026-11-20", "09:00-12:00\n11:00-14:00", noon) == "第 2 行和上一行的时间重叠了");
        Check("edit future", ApplyEdit(e, "2026-11-20", "09:00-23:30", noon) == "第 1 行的时间还没到：09:00-23:30");
        Check("edit unreadable", ApplyEdit(e, "2026-11-20", "abc", noon) == "第 1 行看不懂：abc。要写成 09:02-12:10");
        var open = new Store(); Toggle(open, Moment("09:00", "2026-11-19")!.Value);
        Check("edit older open", ApplyEdit(open, "2026-11-20", "13:00-", noon) == "之前还有一段没下班，先把那一段处理掉");
        var rows = RecapRows(store, noon);
        // 这时 store 里是“09:30-12:00”和开着的“13:00-”：只算结束的那段，150 分钟；开着的那段 to 是 null。
        Check("recap rows", rows.Count == 1 && (int?)rows[0]!["minutes"] == 150 && (string?)rows[0]!["segments"]![0]!["from"] == "09:30" && rows[0]!["segments"]![1]!["to"] == null);
        return ok;
    }

    static Store Clone(Store s) => new() { Segments = s.Segments.Select(x => new Segment { Date = x.Date, Start = x.Start, End = x.End, Missing = x.Missing }).ToList() };
}
