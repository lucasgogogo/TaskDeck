using System.Text.Json.Nodes;

namespace TaskDeck;

// 录音回顾的自测（照苹果版 recap.swift 的 selfTest / meetingSelfTest，一条一条对着搬的）。
// 只用给的临时文件夹、假的转文字和假的 AI：TaskDeck.exe --recap-selftest <临时文件夹>
static partial class Recap
{
    static void Touch(string path, string content, DateTimeOffset modified)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, modified.UtcDateTime);
    }

    static JsonObject Obj(params (string Key, JsonNode? Value)[] pairs) => new(pairs.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value)));

    public static bool SelfTest(string directory, Action<string> print)
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        var now = Toronto.At(2026, 1, 5, 23, 10);
        var options = new Options { Recordings = Path.Combine(directory, "recordings"), Out = Path.Combine(directory, "recap"), WhisperReady = false, Engine = null, Now = now };
        var dayDir = Path.Combine(options.Recordings, "2026-01-05");
        foreach (var name in new[] { "09-00-00.wav", "09-30-00.wav", "10-00-00.wav", "23-00-00.wav" }) Touch(Path.Combine(dayDir, name), name, now.AddHours(-1));
        var found = FinishedHours(options.Recordings, now);
        Check(found.Select(h => h.Name).SequenceEqual(new[] { "09", "10" }) && found[0].Segments.Count == 2, "只该找出过完的 09、10 点，正在录的 23 点不碰");
        Check(Board(options)["problem"] != null, "没装转文字工具时要说明");

        // 音量筛选：1 秒安静 + 1 秒声音 + 1 秒安静，只留有声音的那段和前后 0.5 秒。
        static byte[] Wav(short[] samples)
        {
            var wav = new byte[44 + samples.Length * 2];
            Recorder.Header(samples.Length * 2).CopyTo(wav, 0);
            Buffer.BlockCopy(samples, 0, wav, 44, samples.Length * 2);
            return wav;
        }
        var quiet = new short[48000];
        for (int i = 16000; i < 32000; i++) quiet[i] = (short)(8000 * Math.Sin(i * 0.3));
        var voiced = KeepSpeech(Wav(quiet));
        Check(Math.Abs(voiced.Seconds - 2.0) < 0.15 && voiced.Spans.Count == 1 && Math.Abs(voiced.Spans[0].Src - 0.5) < 0.11, $"音量筛选留下的长度或位置不对：{voiced.Seconds} {string.Join(",", voiced.Spans)}");
        var timed = ParseTimed("[00:00:01.000 --> 00:00:03.000]  你好\n乱行\n[00:00:04.000 --> 00:00:05.000]  再见", new() { (0, 10), (3.5, 60) });
        Check(timed.Text == "你好\n再见" && timed.Starts.SequenceEqual(new[] { 11, 61 }), $"识别结果的时刻换算不对：{timed.Text} {string.Join(",", timed.Starts)}");
        Check(MeaningfulLength("（音乐）嗯，好。") == 2, "字数算法不对");
        // 从头到尾都有人说话的录音不能被当成背景丢掉。
        var talk = new short[48000];
        for (int i = 0; i < 48000; i++) if (i / 1600 % 5 != 0) talk[i] = (short)(8000 * Math.Sin(i * 0.3));
        Check(KeepSpeech(Wav(talk)).Seconds > 2.9, $"一直有人说话的录音被丢掉了：{KeepSpeech(Wav(talk)).Seconds}");
        Check(Num(ExtractJson("好的：```json\n{\"a\": 1}\n```")?["a"]) == 1, "从回答里取 JSON 不对");

        // 整个流程：09 点有话，10 点安静；AI 第一次不回答，之后回答。
        int asked = 0;
        bool failFirst = true;
        options.Transcribe = (path, _) => new Transcript(1500, Path.GetFileName(path).StartsWith("10-") ? "嗯。" : "我们今天把报名页的文案定下来了，明天上午张三把价格改成九块九。", new[] { 3 });
        options.Ask = (prompt, _) =>
        {
            asked++;
            if (failFirst) { failFirst = false; return new Answer(null, "没连上"); }
            if (prompt.Contains("每日总结")) return new Answer(Obj(("summary", "你定了报名页文案。"), ("notes", new JsonArray("价格改成九块九"))), "");
            return new Answer(Obj(("has_content", true), ("density", "适中"), ("summary", "你定了报名页文案。"), ("notes", new JsonArray("文案定稿")),
                ("todos", new JsonArray(Obj(("who", "张三"), ("what", "把价格改成九块九"), ("when", ""))))), "");
        };
        var first = Run(options);
        Check(first.Processed == 2 && first.Errors.Count == 1, $"第一遍应处理 2 个小时、1 个总结没写成：{first.Processed} {string.Join("；", first.Errors)}");
        Check(Str(ReadJson(HourFile(options.Out, "2026-01-05", "09"))?["status"]) == "pending", "总结没写成时该是 pending，文字稿留着");
        Check(Str(ReadJson(HourFile(options.Out, "2026-01-05", "10"))?["status"]) == "empty" && asked == 1, "不到 20 个字的小时直接算安静，不问 AI");
        Check(Str(Health(options.Out)?["status"]) == "failed", "有没写成的，health.json 要记 failed");
        Check(!File.Exists(Path.Combine(options.Out, ".lock")), "跑完要把锁文件收掉");
        Check(Run(options).Processed == 0 && asked == 1, "30 分钟内不重试");
        options.Now = now.AddMinutes(31);
        var second = Run(options);
        var nine = ReadJson(HourFile(options.Out, "2026-01-05", "09"));
        Check(second.Processed == 1 && second.Errors.Count == 0 && Str(nine?["status"]) == "ok", $"过 30 分钟重试成功：{second.Processed} {string.Join("；", second.Errors)}");
        Check(Str(Objects(nine?["todos"]).FirstOrDefault()?["when"]) == "未说明", "没说时间的待办写未说明");
        Check(Str(Health(options.Out)?["status"]) == "healthy", "都写成了，health.json 要记 healthy");
        var shown = Board(options);
        var hours = Objects(shown["hours"]);
        var days = Objects(shown["days"]);
        Check(hours.Count == 2 && Num(hours[0]["recorded_minutes"]) == 50 && Str(days.FirstOrDefault()?["summary"]) == "你定了报名页文案。", $"给工卡的数据不对：{shown.ToJsonString(Compact)}");
        Check(!shown.ToJsonString(Compact).Contains("九块九。"), "给工卡的数据里不能有文字稿");
        int calls = asked;
        Check(Run(options).Processed == 0 && asked == calls, "没有新录音时不重复处理、不再问 AI");

        // 上次没收尾留下的锁（那个进程早就不在了）不挡路；别的程序碰巧用了同一个进程号也不挡路。
        File.WriteAllText(Path.Combine(options.Out, ".lock"), "{\"pid\": 999999999}");
        Touch(Path.Combine(dayDir, "11-00-00.wav"), "11", now.AddHours(-1));
        Check(Run(options).Processed == 1 && !File.Exists(Path.Combine(options.Out, ".lock")), "留下来的旧锁不该挡住下一次");

        if (!MeetingSelfTest(Path.Combine(directory, "meetings"), failures)) failures.Add("会议纪要和删除的自测没过");
        foreach (var failure in failures) print("✗ " + failure);
        return failures.Count == 0;
    }

    // 会议纪要和删除：10、11 点连着开会（一份纪要，带几点几分），12 点没开会，14 点又开了一场。
    static bool MeetingSelfTest(string root, List<string> failures)
    {
        int before = failures.Count;
        void Check(bool ok, string what) { if (!ok) failures.Add(what); }
        const string date = "2026-01-06";
        var now = Toronto.At(2026, 1, 6, 23, 10);
        var options = new Options { Recordings = Path.Combine(root, "recordings"), Out = Path.Combine(root, "recap"), WhisperReady = false, Engine = null, Now = now };
        var dayDir = Path.Combine(options.Recordings, date);
        foreach (var name in new[] { "10-00-00.wav", "11-00-00.wav", "11-30-00.wav", "12-00-00.wav", "14-00-00.wav" }) Touch(Path.Combine(dayDir, name), name, now.AddHours(-1));
        options.Transcribe = (path, _) =>
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("10-00")) return new Transcript(3000, "大家先随便聊两句等人到齐再说吧\n好人到齐了我们开始开会\n先讨论一下新课程的定价方案", new[] { 60, 1380, 1385 });
            if (name.StartsWith("11-00")) return new Transcript(1500, "定价这件事大家还有没有别的意见要补充", new[] { 5 });
            if (name.StartsWith("11-30")) return new Transcript(600, "那今天就先到这里散会\n我自己再记一下明天要买咖啡豆和牛奶", new[] { 300, 900 });
            if (name.StartsWith("12-00")) return new Transcript(1200, "我自己口述一下下午要回的三封邮件分别是什么内容", new[] { 10 });
            return new Transcript(1800, "下午这场我们对一下推广进度每个人说一下自己的情况", new[] { 120 });
        };
        int hourAsks = 0, meetingAsks = 0, dayAsks = 0;
        bool failAfternoon = true, sawTimes = false;
        options.Ask = (prompt, _) =>
        {
            if (prompt.Contains("写会议纪要"))
            {
                meetingAsks++;
                if (prompt.Contains("【14 点】"))
                {
                    if (failAfternoon) { failAfternoon = false; return new Answer(null, "没连上"); }
                    // 给的时刻说不通：要退回整点。
                    return new Answer(Obj(("meetings", new JsonArray(Obj(("title", "推广进度"), ("hours", new JsonArray("14点")), ("from", "9:00"), ("to", "25:00"), ("people", new JsonArray("你")),
                        ("summary", "你们对了推广进度。"), ("topics", new JsonArray()), ("decisions", new JsonArray()), ("open", new JsonArray()), ("todos", new JsonArray()))))), "");
                }
                sawTimes = prompt.Contains("[10:01] 大家先随便聊") && prompt.Contains("[10:23] 好人到齐了我们开始开会\n先讨论") && prompt.Contains("【11 点】") && prompt.Contains("[11:35] 那今天就先到这里散会") && !prompt.Contains("【12 点】");
                return new Answer(Obj(("meetings", new JsonArray(
                    Obj(("title", "新课程定价讨论"), ("hours", new JsonArray(10, "11:00")), ("from", "10:23"), ("to", "11:35"), ("people", new JsonArray("你", "张三")), ("summary", "你们把新课程的价格定了。"),
                        ("topics", new JsonArray(Obj(("title", "定价"), ("points", new JsonArray("张三建议九块九"))), Obj(("title", ""), ("points", new JsonArray())))),
                        ("decisions", new JsonArray("价格定九块九")), ("open", new JsonArray()), ("todos", new JsonArray(Obj(("who", "张三"), ("what", "改价格"), ("when", ""))))),
                    Obj(("title", ""), ("summary", "没有标题的不要"))))), "");
            }
            if (prompt.Contains("每日总结")) { dayAsks++; return new Answer(Obj(("summary", "你开了两场会。"), ("notes", new JsonArray("价格定九块九", "对了推广进度"))), ""); }
            hourAsks++;
            return new Answer(Obj(("has_content", true), ("density", "适中"), ("meeting", !prompt.Contains("12:00–13:00")), ("summary", "你谈了一件事。"), ("notes", new JsonArray()), ("todos", new JsonArray())), "");
        };
        List<JsonObject> Groups() => Objects(ReadJson(MeetingsFile(options.Out, date))?["groups"]);
        List<string> HourFiles() => Directory.Exists(Path.Combine(options.Out, date))
            ? Directory.GetFiles(Path.Combine(options.Out, date)).Select(Path.GetFileName).OfType<string>().Where(IsHourFile).OrderBy(f => f, StringComparer.Ordinal).ToList() : new();

        // 第一遍：上午那场写成，下午那场 AI 没回答。
        var first = Run(options);
        Check(first.Processed == 4 && hourAsks == 4 && meetingAsks == 2 && first.Errors.Count == 1, $"第一遍应处理 4 个小时、问 2 次会议纪要、1 份没写成：{first.Processed} {hourAsks} {meetingAsks} {string.Join("；", first.Errors)}");
        Check(sawTimes, "连着的 10、11 点要放在一起问，文字稿每分钟标一次时刻，12 点不在里面");
        var morning = Objects(Groups().FirstOrDefault()?["meetings"]);
        Check(Groups().Count == 1 && StringsOf(Groups().FirstOrDefault()?["hours"]).SequenceEqual(new[] { "10", "11" }) && morning.Count == 1, "10、11 点应并成一组、一份纪要");
        Check(Str(morning.FirstOrDefault()?["from"]) == "10:23" && Str(morning.FirstOrDefault()?["to"]) == "11:35" && StringsOf(morning.FirstOrDefault()?["hours"]).SequenceEqual(new[] { "10", "11" }), "纪要要带几点几分");
        Check(Objects(morning.FirstOrDefault()?["topics"]).Count == 1 && Str(Objects(morning.FirstOrDefault()?["todos"]).FirstOrDefault()?["when"]) == "未说明", "空议题要去掉，没说时间的待办写未说明");
        Check(Run(options).Processed == 0 && meetingAsks == 2, "没写成的会议纪要 30 分钟内不重试");
        options.Now = now.AddMinutes(31);
        Check(Run(options).Errors.Count == 0 && meetingAsks == 3 && Groups().Count == 2, $"过 30 分钟重试，下午那场写成：{meetingAsks} {Groups().Count}");
        var all = Meetings(options.Out);
        Check(all.Count == 2 && Str(all[0]["from"]) == "14:00" && Str(all[0]["to"]) == "15:00" && Str(all[0]["date"]) == date, "时刻说不通时退回整点；新的在前、带日期");
        var shown = Board(options);
        Check(Objects(shown["meetings"]).Count == 2 && BoardMeetings(options.Out, 10).Count == 0, "给工卡的数据要带会议纪要，超过大小上限的不带");
        Check(!shown.ToJsonString(Compact).Contains("到齐"), "给工卡的数据里不能有文字稿");
        Check(Run(options).Processed == 0 && meetingAsks == 3, "没有新录音时不重写会议纪要");

        // 删一份会议纪要：真删，之后不再用那几个小时重写。
        Check(!DeleteMeeting(options.Out, date, "10:00", "新课程定价讨论", options.Now), "时间对不上的不删");
        Check(DeleteMeeting(options.Out, date, "10:23", "新课程定价讨论", options.Now), "会议纪要没删掉");
        Check(Meetings(options.Out).Count == 1 && Has(Groups().FirstOrDefault(), "user_edited_at"), "删掉后只剩 1 份，并记下删改过");
        options.Now = now.AddMinutes(120);
        Check(Run(options).Errors.Count == 0 && meetingAsks == 3 && Meetings(options.Out).Count == 1 && Str(Meetings(options.Out).FirstOrDefault()?["title"]) == "推广进度", "删掉的会议纪要不能被重新写回来");

        // 每日总结：删一条重点，之后不再重写这一天。
        var dayRecord = ReadJson(DayFile(options.Out, date));
        Check(Str(dayRecord?["status"]) == "ok" && dayAsks == 1 && StringsOf(dayRecord?["notes"]).Count == 2, $"23:00 以后应写好每日总结：{dayRecord?.ToJsonString(Compact)}");
        Check(!DeleteDay(options.Out, date, 0, "对不上的话", options.Now), "内容对不上的重点不删");
        Check(DeleteDay(options.Out, date, 0, "价格定九块九", options.Now), "重点没删掉");
        dayRecord = ReadJson(DayFile(options.Out, date));
        Check(StringsOf(dayRecord?["notes"]).SequenceEqual(new[] { "对了推广进度" }) && Has(dayRecord, "user_edited_at"), "删一条后只剩另一条，并记下改过");
        // 这时多录了一个小时：小时照常处理，但每日总结不重写。
        Touch(Path.Combine(dayDir, "16-00-00.wav"), "16", now.AddHours(-1));
        var more = Run(options);
        Check(more.Processed == 1 && dayAsks == 1 && StringsOf(ReadJson(DayFile(options.Out, date))?["notes"]).SequenceEqual(new[] { "对了推广进度" }), $"删改过的每日总结不能被重写：{more.Processed}");
        Check(meetingAsks == 4 && Meetings(options.Out).Count == 2, $"新开的 16 点那场要有纪要：{meetingAsks}");

        // 整天删掉：每日总结清空，只留已删记号；这一天的每小时回顾一起删；之后不再生成。会议纪要在自己那格删，这里不动。
        Check(HourFiles().Count == 5, $"删之前应有 5 个小时的回顾：{string.Join(",", HourFiles())}");
        Check(DeleteDay(options.Out, date, null, null, options.Now), "整天没删掉");
        dayRecord = ReadJson(DayFile(options.Out, date));
        Check(Str(dayRecord?["status"]) == "deleted" && dayRecord?["summary"] == null && dayRecord?["notes"] == null, $"整天删掉后 day.json 只留已删记号：{dayRecord?.ToJsonString(Compact)}");
        Check(HourFiles().Count == 0, $"整天删掉后每小时回顾文件要一起删：{string.Join(",", HourFiles())}");
        var after = Board(options);
        Check(Objects(after["days"]).Count == 0 && Objects(after["hours"]).Count == 0, "整天删掉后工卡上不再有这一天");
        var asks = (hourAsks, meetingAsks, dayAsks);
        options.Now = now.AddMinutes(240);
        var last = Run(options);
        Check(last.Processed == 0 && HourFiles().Count == 0 && (hourAsks, meetingAsks, dayAsks) == asks && Str(ReadJson(DayFile(options.Out, date))?["status"]) == "deleted", $"删掉的一天不能被重新生成：{last.Processed} {string.Join(",", HourFiles())}");
        Check(Meetings(options.Out).Count == 2, $"整天删掉不动会议纪要：{Meetings(options.Out).Count}");
        return failures.Count == before;
    }
}
