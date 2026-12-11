using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TaskDeck;

// 旧 Windows 版的总结流水线原来在这个文件里，现在整条线照苹果版 recap.swift 重写在 Recap.cs / Meetings.cs。
// 这里只剩两样：旧设置“每小时总结”的读法（引导页还在用），和旧数据的一次性搬家。
static class Summaries
{
    // 旧 Windows 版的开关：同意把转出的文字交给 claude 写总结。新流程按设置里选的 AI 走（见 Recap.EngineFor）。
    public static bool Enabled(Config config) => config.SummaryEnabled == true;
}

static partial class Recap
{
    // MARK: 旧数据搬家（一次性）
    //
    // 旧 Windows 版的结构                                   →  新结构（和苹果版一样）
    //   <旧位置>\recap\hours\<日期>\<小时>.json              →  <数据文件夹>\recap\<日期>\<小时>.json
    //   <旧位置>\recap\days\<日期>.json                      →  <数据文件夹>\recap\<日期>\day.json
    //   录音旁边的 <时分秒>.txt（文字稿）、.failed、.attempts  →  写进 <小时>.json 的 segments（text / attempts / error）
    // 旧位置：真实运行时是 %LOCALAPPDATA%\TaskDeck，测试时就是临时数据文件夹。
    // 原文件一个不删：hours、days 两个文件夹改名成“旧版留底-hours”“旧版留底-days”留在原处；录音旁边的 .txt 等原样不动。
    // 新位置已经有同名文件的不覆盖。搬完写一份 recap\legacy-migration.json 记下搬了什么。

    const string LegacyKeep = "旧版留底-";
    static int legacyChecked;   // 这次运行里已经看过、没有旧数据：不用每次推数据都去看磁盘

    static void MigrateLegacy(string dir, string recordings, DateTimeOffset now)
    {
        bool standard = string.Equals(dir, Folder, StringComparison.OrdinalIgnoreCase);
        if (standard && Volatile.Read(ref legacyChecked) == 1) return;
        // 自测、命令行给的别的输出文件夹：旧数据只可能就在那个文件夹里。
        var legacy = standard && !Paths.IsTestDir ? Path.Combine(Paths.RealLocalDir, "recap") : dir;
        string hoursDir = Path.Combine(legacy, "hours"), daysDir = Path.Combine(legacy, "days");
        if (!Directory.Exists(hoursDir) && !Directory.Exists(daysDir)) { if (standard) Volatile.Write(ref legacyChecked, 1); return; }
        // 工卡和命令行可能同时发现旧数据：用一把系统级的锁，只让一个搬。
        var tag = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(legacy.ToLowerInvariant())))[..16];
        using var mutex = new Mutex(false, $"Local\\TaskDeck.recap-migrate.{tag}");
        bool owned;
        try { owned = mutex.WaitOne(TimeSpan.FromSeconds(30)); } catch (AbandonedMutexException) { owned = true; }
        if (!owned) return;
        try
        {
            if (!Directory.Exists(hoursDir) && !Directory.Exists(daysDir)) return;   // 等锁的时候别人已经搬完了
            int hours = 0, days = 0, skipped = 0;
            var touched = new SortedSet<string>(StringComparer.Ordinal);
            if (Directory.Exists(hoursDir))
                foreach (var date in DayFolders(hoursDir))
                    foreach (var path in Directory.GetFiles(Path.Combine(hoursDir, date)).Where(f => IsHourFile(Path.GetFileName(f))).OrderBy(f => f, StringComparer.Ordinal))
                    {
                        var hour = Path.GetFileNameWithoutExtension(path);
                        var target = HourFile(dir, date, hour);
                        if (File.Exists(target) || ReadJson(path) is not JsonObject old) { skipped++; continue; }
                        WritePrivate(LegacyHour(old, date, hour, recordings, File.GetLastWriteTimeUtc(path), now), target);
                        hours++; touched.Add(date);
                    }
            if (Directory.Exists(daysDir))
                foreach (var path in Directory.GetFiles(daysDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
                {
                    var date = Path.GetFileNameWithoutExtension(path);
                    if (!IsDay(date)) continue;
                    var target = DayFile(dir, date);
                    if (File.Exists(target) || ReadJson(path) is not JsonObject old) { skipped++; continue; }
                    var status = Str(old["status"]) == "ok" && (Str(old["summary"]) ?? "").Length > 0 ? "ok" : "empty";
                    WritePrivate(new JsonObject
                    {
                        ["schema_version"] = 1, ["date"] = date, ["status"] = status,
                        ["summary"] = status == "ok" ? Str(old["summary"]) : DayEmpty, ["notes"] = Arr(StringsOf(old["notes"])),
                        ["hours_used"] = Arr(StringsOf(old["hours"])),
                        // 按搬过来的每小时回顾算好“指纹”：每小时回顾没再变，这份旧的每日总结就不会被重写。
                        ["hours_signature"] = HoursSignature(ReadHours(dir, date)),
                        ["generated_at"] = Str(old["generated_at"]) ?? Iso(now),
                    }, target);
                    days++; touched.Add(date);
                }
            // 原文件夹改名留底。改不了名（被别的程序开着）就下次再来：上面已经搬过的不会重复搬。
            var kept = new List<string>();
            foreach (var folder in new[] { hoursDir, daysDir })
            {
                if (!Directory.Exists(folder)) continue;
                var backup = Path.Combine(legacy, LegacyKeep + Path.GetFileName(folder));
                if (Directory.Exists(backup)) backup += "-" + now.ToString("yyyyMMdd-HHmmss");
                try { Directory.Move(folder, backup); kept.Add(backup); } catch { }
            }
            WritePrivate(new JsonObject
            {
                ["migrated_at"] = Iso(now), ["from"] = legacy, ["hours"] = hours, ["days"] = days, ["skipped"] = skipped,
                ["dates"] = Arr(touched), ["kept"] = Arr(kept),
            }, Path.Combine(dir, "legacy-migration.json"));
        }
        catch { }
        finally { mutex.ReleaseMutex(); }
    }

    // 旧的每小时回顾 → 新的。旧字段：hour、from、to、recorded_minutes、summarized_at、status（ok / silent / pending）、
    // summary、density（丰富 / 适中 / 稀少）、notes、todos、summarized、reason、summary_failed_at。
    static JsonObject LegacyHour(JsonObject old, string date, string hour, string recordings, DateTime fileTimeUtc, DateTimeOffset now)
    {
        // 这一小时还留着的录音：有 .txt 的带上文字稿（下次不用重转）；.failed 的记成“试过 3 次”；都没有的不写进去，下次照常去转。
        var segments = new List<JsonObject>();
        var folder = Path.Combine(recordings, date);
        try
        {
            if (Directory.Exists(folder))
                foreach (var wav in Directory.GetFiles(folder).Where(f => SegmentName.IsMatch(Path.GetFileName(f)) && Path.GetFileName(f).StartsWith(hour + "-")).OrderBy(f => f, StringComparer.Ordinal))
                {
                    long size = new FileInfo(wav).Length;
                    string txt = Path.ChangeExtension(wav, ".txt"), failed = Path.ChangeExtension(wav, ".failed");
                    if (File.Exists(txt))
                        segments.Add(new JsonObject { ["file"] = Path.GetFileName(wav), ["size"] = size, ["seconds"] = Math.Max(0, (size - 44) / 32000), ["text"] = File.ReadAllText(txt).Trim() });
                    else if (File.Exists(failed))
                        segments.Add(new JsonObject { ["file"] = Path.GetFileName(wav), ["size"] = size, ["attempts"] = MaxAttempts, ["error"] = "旧版试了 3 次没转出文字" });
                }
        }
        catch { }
        var oldStatus = Str(old["status"]) ?? "pending";
        var status = oldStatus == "ok" ? "ok" : oldStatus == "silent" ? "empty" : "pending";
        var stamp = Str(old["summarized_at"]) ?? Iso(new DateTimeOffset(fileTimeUtc, TimeSpan.Zero));
        long seconds = segments.Sum(s => Num(s["seconds"]) ?? 0);
        if (seconds == 0) seconds = (Num(old["recorded_minutes"]) ?? 0) * 60;
        var record = new JsonObject
        {
            ["schema_version"] = 1, ["date"] = date, ["hour"] = hour, ["recorded_seconds"] = seconds, ["segments"] = Arr(segments),
            ["transcribed_at"] = stamp, ["status"] = status,
            ["summary"] = status == "ok" ? Str(old["summary"]) ?? "" : status == "empty" ? EmptyText : "",
            ["notes"] = Arr(StringsOf(old["notes"])), ["todos"] = Arr(CleanTodos(old["todos"])),
            ["migrated_from"] = "windows-v1",
        };
        if (status != "pending")
        {
            var density = Str(old["density"]);
            record["density"] = density == "稀少" ? "较少" : density is "丰富" or "适中" or "较少" ? density : status == "ok" ? "适中" : "较少";
            record["meeting"] = false;   // 旧版不判断有没有开会
            record["summarized_at"] = stamp;
        }
        else if (Str(old["summary_failed_at"]) is string failedAt) record["tried_at"] = failedAt;   // 刚失败过的照样等 30 分钟
        return record;
    }
}
