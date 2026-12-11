using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 接邮箱（照苹果版 mail.swift）：读用户选的那个邮箱，把还没读、还没回的邮件放进“等你处理”。
// 苹果版读的是 Mac 自带的“邮件”；Windows 版读经典 Outlook（Outlook.Application，后期绑定，不加任何组件包）。
// 只读不发：工卡自己不回信、不发信、不标已读、不移动、不删信。点“回复”只是在 Outlook 里打开这封信的回复窗口，写不写、发不发由人决定。
// 每 10 分钟查一次，只看最近 3 天收件箱里的信。读过或回过的信下一次查的时候就消失。
// 两种提醒方式（设置框里选）：
//   all        每封都提醒
//   important  先交给选好的 AI 读一遍，它判断重要的才提醒，并写一句摘要和两种回复思路
// 文件（都在数据文件夹里）：
//   mail.json         最近一次查的结果：要提醒的信、出的问题
//   mail-judged.json  每封信读过的结果（摘要、重不重要），同一封不重复交给 AI
static class Mail
{
    public const int MaxDays = 3;
    public static string StateFile => Path.Combine(Paths.SupportDir, "mail.json");
    public static string JudgedFile => Path.Combine(Paths.SupportDir, "mail-judged.json");

    // Id 是邮件自己的 Message-ID（没有就用 Outlook 的编号）。EntryId、StoreId 是 Outlook 里找回这封信用的。
    // Body 只有“还没读过结果的新信”才取（正文开头），别的是 null。
    public sealed record Message(string Id, string Sender, string Subject, string Received, bool Read, bool Replied, string EntryId, string StoreId, string? Body);

    sealed record Judged(bool Important, string Summary, List<string> Replies, string Preview, string At);

    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static string IsoNow() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // MARK: 邮件从哪来
    // 测试时用 TASKDECK_MAIL_FIXTURE=<json 文件> 代替 Outlook（这个开关在门禁名单里，必须同时带临时数据文件夹）：
    //   { "problem": "…（可不写）", "accounts": [{ "name", "address" }],
    //     "messages": [{ "account", "id", "sender", "subject", "received", "read", "replied", "body" }] }
    static string? Fixture => Environment.GetEnvironmentVariable("TASKDECK_MAIL_FIXTURE") is { Length: > 0 } f ? f : null;

    static JsonObject ReadFixture(string file) => JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new InvalidDataException("测试文件不是对象");

    // 设置框里“读取 Outlook 里的邮箱”：列出账号（名字、地址）。
    public static (List<(string Name, string Address)> List, string? Problem) Accounts()
    {
        List<(string, string)> list;
        if (Fixture is string file)
        {
            JsonObject fx;
            try { fx = ReadFixture(file); } catch (Exception ex) { return (new(), "测试文件读不了：" + ex.GetType().Name); }
            if (Str(fx["problem"]) is { Length: > 0 } p) return (new(), p);
            list = (fx["accounts"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(a => (Str(a["name"]).Trim(), Str(a["address"]).Trim())).Where(a => a.Item1.Length > 0).ToList();
        }
        else
        {
            var (value, problem) = Outlook.Run((ns, bag) =>
            {
                var rows = new List<(string, string)>();
                dynamic accounts = bag.Add((object)ns.Accounts);
                int count = accounts.Count;
                for (int i = 1; i <= count; i++)
                {
                    dynamic account = accounts.Item(i);
                    try
                    {
                        string name = ((string?)account.DisplayName ?? "").Trim();
                        string address = "";
                        try { address = ((string?)account.SmtpAddress ?? "").Trim(); } catch { }
                        if (name.Length > 0) rows.Add((name, address));
                    }
                    finally { Outlook.Release(account); }
                }
                return rows;
            }, 60);
            if (problem != null) return (new(), problem);
            list = value!;
        }
        return (list, list.Count == 0 ? "Outlook 里还没有邮箱。先在 Outlook 里登录你的邮箱，再点一次。" : null);
    }

    // 最近 3 天收件箱里的信（最多 200 封）。wantBody 说哪些信要顺便取正文开头（最多取 30 封，剩下的下次再取）。
    public static (List<Message> Messages, string? Problem) Fetch(string account, Func<Message, bool> wantBody, int bodyLimit = 2500)
    {
        var cutoff = DateTime.Now.AddDays(-MaxDays);
        if (Fixture is string file)
        {
            JsonObject fx;
            try { fx = ReadFixture(file); } catch (Exception ex) { return (new(), "测试文件读不了：" + ex.GetType().Name); }
            if (Str(fx["problem"]) is { Length: > 0 } p) return (new(), p);
            if (!(fx["accounts"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Any(a => Str(a["name"]).Equals(account, StringComparison.OrdinalIgnoreCase)))
                return (new(), NoSuchAccount);
            var rows = new List<Message>();
            int bodies = 0;
            foreach (var m in (fx["messages"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(m => Str(m["account"]).Equals(account, StringComparison.OrdinalIgnoreCase)))
            {
                if (!DateTime.TryParse(Str(m["received"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var received) || received <= cutoff) continue;
                if (rows.Count >= 200) break;
                bool Flag(string key) => m[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                var message = new Message(Str(m["id"]), Str(m["sender"]), Str(m["subject"]), Str(m["received"]), Flag("read"), Flag("replied"), "fixture:" + Str(m["id"]), "fixture", null);
                if (message.Id.Length == 0) continue;
                if (bodies < 30 && wantBody(message)) { bodies++; var body = Str(m["body"]); message = message with { Body = body.Length > bodyLimit ? body[..bodyLimit] : body }; }
                rows.Add(message);
            }
            return (rows, null);
        }
        var (value, problem) = Outlook.Run((ns, bag) =>
        {
            dynamic? inbox = Outlook.Inbox((object)ns, account, bag);
            if (inbox == null) return null;
            var rows = new List<Message>();
            string storeId = "";
            try { storeId = (string?)inbox.StoreID ?? ""; } catch { }
            dynamic items = bag.Add((object)inbox.Items);
            items.Sort("[ReceivedTime]", true);   // 新的在前：只是这次取出来的这份清单的顺序，Outlook 里的信不动
            int bodies = 0, looked = 0;
            dynamic? item = items.GetFirst();
            while (item != null)
            {
                bool stop = false;
                try
                {
                    // 只算邮件（43）；会议邀请、退信回执等不算。最多翻 1000 项，免得收件箱里全是别的东西时翻个没完。
                    if (++looked > 1000) stop = true;
                    else if ((int)item.Class == 43)
                    {
                        DateTime received = item.ReceivedTime;
                        if (received <= cutoff || rows.Count >= 200) stop = true;
                        else rows.Add(Outlook.Read((object)item, received, storeId, wantBody, ref bodies, bodyLimit));
                    }
                }
                catch (COMException) { }   // 这一封读不了（比如正在同步），跳过
                finally { Outlook.Release(item); }
                if (stop) break;
                item = items.GetNext();
            }
            return rows;
        }, 120);
        if (problem != null) return (new(), problem);
        return value == null ? (new(), NoSuchAccount) : (value, null);
    }

    const string NoSuchAccount = "在 Outlook 里找不到这个邮箱或它的收件箱。打开 Outlook 看看这个邮箱还在不在。";

    // MARK: 保存

    static Dictionary<string, Judged> LoadJudged()
    {
        var map = new Dictionary<string, Judged>();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(JudgedFile)) is not JsonObject root) return map;
            foreach (var (id, node) in root)
                if (node is JsonObject o)
                    map[id] = new Judged(o["important"] is JsonValue v && v.TryGetValue<bool>(out var b) && b, Str(o["summary"]),
                        (o["replies"] as JsonArray ?? new JsonArray()).Select(Str).Where(r => r.Length > 0).ToList(), Str(o["preview"]), Str(o["at"]));
        }
        catch { }
        return map;
    }

    static void SaveJudged(Dictionary<string, Judged> judged)
    {
        var root = new JsonObject();
        foreach (var (id, j) in judged)
            root[id] = new JsonObject { ["important"] = j.Important, ["summary"] = j.Summary, ["replies"] = new JsonArray(j.Replies.Select(r => (JsonNode)r).ToArray()), ["preview"] = j.Preview, ["at"] = j.At };
        try { AtomicFile.Write(JudgedFile, root.ToJsonString(Pretty)); } catch { }
    }

    public static JsonObject LoadState()
    {
        try { return JsonNode.Parse(File.ReadAllText(StateFile)) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    internal static void SaveJson(JsonNode node, string file)
    {
        try { AtomicFile.Write(file, node.ToJsonString(Pretty)); } catch { }
    }

    public static string ItemId(string messageId) =>
        "mail-" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(messageId))).ToLowerInvariant()[..10];

    // "张三 <a@b.com>" → 张三；只有地址时用地址。
    public static string SenderName(string sender)
    {
        int lt = sender.IndexOf('<');
        if (lt >= 0)
        {
            var name = sender[..lt].Trim(' ', '"');
            if (name.Length > 0) return name;
        }
        return sender.Trim(' ', '<', '>');
    }

    // 压成一行（换行、连续空白都变成一个空格），太长就截断加省略号。
    public static string OneLine(string text, int limit)
    {
        var flat = string.Join(" ", text.Replace('￼', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length > limit ? flat[..limit] + "…" : flat;
    }

    // MARK: 交给 AI 判断重要性

    public static string JudgePrompt(IReadOnlyList<Message> rows)
    {
        var text = new StringBuilder();
        text.Append($"下面是 {rows.Count} 封还没读、还没回的邮件。逐封判断：是不是需要收信人本人回复或处理的重要邮件。广告、促销、订阅通讯、系统通知、群发、自动发送的都不算重要。\n");
        text.Append("每封给出：important（true 或 false）；summary（一句中文摘要，40 字以内）；replies（只有重要的才给，两种回复思路，每种 20 字以内，不重要的给空数组）。\n");
        text.Append("只输出一个 JSON 数组，不要任何别的文字，格式：[{\"n\":1,\"important\":true,\"summary\":\"…\",\"replies\":[\"…\",\"…\"]}]\n");
        for (int i = 0; i < rows.Count; i++)
            text.Append($"\n[{i + 1}]\n发件人：{rows[i].Sender}\n主题：{rows[i].Subject}\n时间：{rows[i].Received}\n正文开头：{OneLine(rows[i].Body ?? "", 800)}\n");
        return text.ToString();
    }

    // AI 的回答里从第一个 [ 到最后一个 ] 当成 JSON 数组读。读不懂返回 null。
    public static Dictionary<int, (bool Important, string Summary, List<string> Replies)>? ParseJudgement(string text)
    {
        int start = text.IndexOf('['), end = text.LastIndexOf(']');
        if (start < 0 || end <= start) return null;
        JsonArray? rows;
        try { rows = JsonNode.Parse(text[start..(end + 1)]) as JsonArray; } catch { return null; }
        if (rows == null) return null;
        var result = new Dictionary<int, (bool, string, List<string>)>();
        foreach (var node in rows)
        {
            if (node is not JsonObject row) return null;
            if (row["n"] is not JsonValue nv || !nv.TryGetValue<double>(out var n)) continue;
            bool important = row["important"] is JsonValue iv && iv.TryGetValue<bool>(out var b) && b;
            // 回复思路里混进了不是文字的东西，就整组不要（和苹果版一样）。
            var replies = row["replies"] is JsonArray ra && ra.All(r => r is JsonValue rv && rv.TryGetValue<string>(out _)) ? ra.Select(Str).ToList() : new List<string>();
            result[(int)n] = (important, Str(row["summary"]), replies);
        }
        return result;
    }

    // MARK: 查一次（在后台线程跑）
    // 返回出的问题（没有就是 null）。结果写进 mail.json。
    public static string? Check(string account, string mode, string? engineId)
    {
        var judged = LoadJudged();
        var fetched = Fetch(account, m => !m.Read && !m.Replied && !judged.ContainsKey(m.Id));
        if (fetched.Problem != null)
        {
            // 这次没读成：留着上次的信，只把问题和时间记上。
            var state = LoadState();
            state["problem"] = fetched.Problem; state["checked_at"] = IsoNow(); state["account"] = account;
            SaveJson(state, StateFile);
            return fetched.Problem;
        }
        var pending = fetched.Messages.Where(m => !m.Read && !m.Replied).ToList();
        string? problem = null;
        // 没读过结果的新信（这次取到了正文开头的那些，最多 30 封）。
        var bodies = pending.Where(m => m.Body != null && !judged.ContainsKey(m.Id)).ToList();
        if (mode == "important" && bodies.Count > 0)
        {
            if (engineId != null)
            {
                var result = Ai.Run(engineId, AiMode.Summary, JudgePrompt(bodies));
                if (result.Ok && ParseJudgement(result.Text) is { } parsed)
                {
                    for (int i = 0; i < bodies.Count; i++)
                    {
                        if (!parsed.TryGetValue(i + 1, out var verdict)) continue;
                        judged[bodies[i].Id] = new Judged(verdict.Important, verdict.Summary, verdict.Replies.Take(2).ToList(), OneLine(bodies[i].Body ?? "", 300), IsoNow());
                    }
                }
                else
                    problem = $"{Ai.Engine(engineId)?.Name ?? "AI"} 这次没读成新邮件，10 分钟后再试。" + (result.Problem != null ? $"（{result.Problem}）" : "");
            }
            else problem = "没有选 AI，读不了新邮件。";
            bodies.Clear();
        }
        // 每封都提醒：不用 AI，摘要就是正文开头。
        foreach (var m in bodies) judged[m.Id] = new Judged(true, OneLine(m.Body ?? "", 120), new(), OneLine(m.Body ?? "", 300), IsoNow());
        // 只留最近 3 天还在收件箱里的信的记录。
        var seen = fetched.Messages.Select(m => m.Id).ToHashSet();
        foreach (var id in judged.Keys.Where(id => !seen.Contains(id)).ToList()) judged.Remove(id);
        SaveJudged(judged);
        var items = new List<JsonObject>();
        string[] marks = { "①", "②", "③" };
        foreach (var message in pending)
        {
            if (!judged.TryGetValue(message.Id, out var verdict)) continue;
            if (mode == "important" && !verdict.Important) continue;
            var detail = verdict.Summary;
            if (verdict.Replies.Count > 0) detail += "\n回复思路：" + string.Join("  ", verdict.Replies.Select((r, i) => marks[Math.Min(i, 2)] + r));
            detail += "\n发件人：" + message.Sender;
            items.Add(new JsonObject
            {
                ["id"] = ItemId(message.Id), ["kind"] = "mail", ["task"] = "mail", ["status"] = "open", ["options"] = new JsonArray(),
                ["title"] = $"{SenderName(message.Sender)}：{(message.Subject.Length == 0 ? "（没有主题）" : message.Subject)}",
                ["detail"] = detail, ["created_at"] = message.Received,
                ["message_id"] = message.Id, ["account"] = account, ["sender"] = message.Sender, ["subject"] = message.Subject, ["preview"] = verdict.Preview,
                // Windows 版多记的两项：点“回复”时凭它们在 Outlook 里找回这封信。
                ["entry_id"] = message.EntryId, ["store_id"] = message.StoreId,
            });
        }
        var sorted = new JsonArray(items.OrderByDescending(i => Str(i["created_at"]), StringComparer.Ordinal).Select(i => (JsonNode)i).ToArray());
        SaveJson(new JsonObject { ["account"] = account, ["mode"] = mode, ["checked_at"] = IsoNow(), ["problem"] = problem, ["items"] = sorted }, StateFile);
        return problem;
    }

    // MARK: 合进推给网页的数据
    // 把要提醒的信放进“等你处理”，“等你 N”跟着变。只放当前选的邮箱的信。
    public static void MergeInto(JsonObject root, string? account)
    {
        if (string.IsNullOrWhiteSpace(account)) return;
        var state = LoadState();
        if (Str(state["account"]) != account) return;
        var items = (state["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        if (root["waiting"] is not JsonArray waiting) root["waiting"] = waiting = new JsonArray();
        foreach (var item in items) waiting.Add(item.DeepClone());
        if (root["counts"] is JsonObject counts)
            counts["waiting"] = (counts["waiting"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0) + items.Count;
        root["mail"] = new JsonObject
        {
            ["account"] = account, ["mode"] = state["mode"]?.DeepClone(), ["checked_at"] = state["checked_at"]?.DeepClone(), ["problem"] = state["problem"]?.DeepClone(),
        };
    }

    // 给 Snapshot 用的一步到位：邮件合进去，再去掉点过“忽略”的。接现成状态文件时只做后一步（照苹果版）。
    public static string Apply(string text, Config config, bool statusFile)
    {
        bool hasMail = !statusFile && !string.IsNullOrWhiteSpace(config.MailAccount);
        if (!hasMail && Ignored.Load().Count == 0) return text;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root) return text;
            if (hasMail) MergeInto(root, config.MailAccount);
            Ignored.Filter(root);
            return root.ToJsonString();
        }
        catch { return text; }
    }

    // MARK: 回复
    // 网页上点了“回复”：在 Outlook 里打开这封信的回复窗口。只打开窗口，不发送。返回出的问题（没有就是 null）。
    public static string? OpenReply(string id)
    {
        var item = (LoadState()["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().FirstOrDefault(i => Str(i["id"]) == id);
        if (item == null) return "这封信已经不在“等你处理”里了。";
        string entryId = Str(item["entry_id"]), storeId = Str(item["store_id"]);
        if (Fixture != null)
        {
            // 测试：不碰 Outlook，只记下“要打开哪一封的回复窗口”。
            try { Directory.CreateDirectory(Paths.SupportDir); File.AppendAllText(Path.Combine(Paths.SupportDir, "mail-reply-opened.txt"), Str(item["message_id"]) + "\n"); } catch { }
            return null;
        }
        if (entryId.Length == 0) return "这封信少了 Outlook 里的编号，等下一次查邮件后再点。";
        var (_, problem) = Outlook.Run((ns, bag) =>
        {
            dynamic mail = bag.Add((object)(storeId.Length > 0 ? ns.GetItemFromID(entryId, storeId) : ns.GetItemFromID(entryId)));
            dynamic reply = bag.Add((object)mail.Reply());   // 只在内存里起一封回信草稿
            reply.Display(false);                    // 打开窗口给人写；这里绝不调用发送
            try { dynamic inspector = bag.Add((object)reply.GetInspector); inspector.Activate(); } catch { }   // 尽量把窗口带到前面，带不了也没关系
            return true;
        }, 60, notFound: "在 Outlook 里找不到这封信了（可能已经移走或删掉）。");
        return problem;
    }

    // MARK: 命令行（照苹果版，测试和排查用）
    //   TaskDeck.exe --mail-accounts                         列出 Outlook 里的邮箱
    //   TaskDeck.exe --mail-probe                            只说连上了没有、有几个邮箱（不打印名字，不读任何邮件）
    //   TaskDeck.exe --mail-check <邮箱> <all|important> [AI]  查一次邮件，打印 mail.json（必须带 TASKDECK_SUPPORT_DIR=<临时文件夹>）
    //   TaskDeck.exe --mail-reply <id> / --mail-ignore <id>   打开回复窗口 / 记一条“忽略”（同样必须带临时文件夹）
    public static int? TryCli(string[] args)
    {
        if (args.Contains("--mail-accounts"))
        {
            var (list, problem) = Accounts();
            var rows = new JsonArray(list.Select(a => (JsonNode)new JsonObject { ["name"] = a.Name, ["address"] = a.Address }).ToArray());
            Cli.Out(new JsonObject { ["list"] = rows, ["problem"] = problem ?? "" }.ToJsonString(Pretty));
            return problem == null ? 0 : 1;
        }
        if (args.Contains("--mail-probe"))
        {
            var (list, problem) = Accounts();
            Cli.Out(problem != null && list.Count == 0 && !problem.Contains("还没有邮箱") ? "outlook: 没连上。" + problem : $"outlook: 连上了，{list.Count} 个邮箱");
            return 0;
        }
        foreach (var flag in new[] { "--mail-check", "--mail-reply", "--mail-ignore" })
        {
            int at = Array.IndexOf(args, flag);
            if (at < 0) continue;
            if (!Paths.IsTestDir) { Cli.Err("要带 TASKDECK_SUPPORT_DIR=<临时文件夹>"); return 2; }
            int need = flag == "--mail-check" ? 2 : 1;
            if (at + need >= args.Length) { Cli.Err($"{flag} 后面的内容不够"); return 1; }
            if (flag == "--mail-ignore") { Ignored.Add(args[at + 1]); return 0; }
            if (flag == "--mail-reply")
            {
                var replyProblem = OpenReply(args[at + 1]);
                if (replyProblem != null) Cli.Err(replyProblem);
                return replyProblem == null ? 0 : 1;
            }
            var problem = Check(args[at + 1], args[at + 2], at + 3 < args.Length && !args[at + 3].StartsWith("--") ? args[at + 3] : null);
            try { Cli.Out(File.ReadAllText(StateFile)); } catch { }
            if (problem != null) Cli.Err(problem);
            return 0;
        }
        return null;
    }

    // MARK: 经典 Outlook
    // 所有调用都放在一条专门的后台线程上（单线程套间，Outlook 的对象要求这样），带时限；用完把拿到的对象一个个放掉。
    // 只连已经开着的 Outlook：没开就说“没开”，不替用户启动它。
    static class Outlook
    {
        // 用完要放掉的对象先登记在这里，最后倒着放。
        public sealed class Bag
        {
            readonly List<object> held = new();
            public dynamic Add(object? com) { if (com != null) held.Add(com); return com!; }
            public void ReleaseAll() { for (int i = held.Count - 1; i >= 0; i--) Release(held[i]); held.Clear(); }
        }

        public static void Release(object? com)
        {
            try { if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); } catch { }
        }

        // work 拿到的是 Outlook 的“会话”（Namespace）。返回 (结果, 问题)。notFound：找不到对象这类错误改用这句话。
        public static (T? Value, string? Problem) Run<T>(Func<dynamic, Bag, T> work, int timeoutSeconds, string? notFound = null)
        {
            T? value = default;
            string? problem = null;
            var thread = new Thread(() =>
            {
                var bag = new Bag();
                try
                {
                    var type = Type.GetTypeFromProgID("Outlook.Application");
                    if (type == null) { problem = NewOutlookPresent() ? NewOutlookOnly : NotInstalled; return; }
                    if (System.Diagnostics.Process.GetProcessesByName("OUTLOOK").Length == 0) { problem = NewOutlookRunning() ? NotOpenButNew : NotOpen; return; }
                    dynamic app = bag.Add(Activator.CreateInstance(type));   // Outlook 只有一个实例：这里拿到的就是开着的那个
                    dynamic ns = bag.Add((object)app.GetNamespace("MAPI"));
                    value = work(ns, bag);
                }
                catch (COMException ex) { problem = Explain(ex, notFound); }
                catch (Exception ex)   // 后台线程上漏掉任何错误都会让整个程序退出，所以全接住
                {
                    problem = ex is UnauthorizedAccessException ? Elevated : "读 Outlook 出错：" + Cut(ex.Message, 160);
                }
                finally { bag.ReleaseAll(); }   // 只放掉自己手上的引用；不调用 Quit，Outlook 照常开着
            }) { IsBackground = true, Name = "TaskDeck-Outlook" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            // 超时：不再等（那条线程等 Outlook 回应后自己收尾），这次算没读成。
            if (!thread.Join(TimeSpan.FromSeconds(timeoutSeconds))) return (default, "Outlook 太久没回应（邮件很多或它正忙时会这样），下次再查。");
            return (value, problem);
        }

        const string NotInstalled = "这台电脑上没有装经典 Outlook。工卡读的是经典 Outlook（Microsoft 365 / Office 里的那个）里的邮箱，装好并登录邮箱后再试。";
        const string NewOutlookOnly = "这台电脑上只有新版 Outlook，它不让别的程序读邮件。工卡要用经典 Outlook（Microsoft 365 / Office 里的那个）：装好并登录邮箱后再试。";
        const string NotOpen = "经典 Outlook 没有打开。先打开 Outlook，再试一次。";
        const string NotOpenButNew = "现在开着的是新版 Outlook，它不让别的程序读邮件。打开经典 Outlook（开始菜单里叫“Outlook (classic)”）再试一次。";
        const string Elevated = "连不上 Outlook：Outlook 和工卡有一个是“以管理员身份运行”的。两个都用普通方式打开再试。";

        // 新版 Outlook 的进程叫 olk.exe。
        static bool NewOutlookRunning() { try { return System.Diagnostics.Process.GetProcessesByName("olk").Length > 0; } catch { return false; } }
        static bool NewOutlookPresent()
        {
            if (NewOutlookRunning()) return true;
            try { return Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.OutlookForWindows_8wekyb3d8bbwe")); } catch { return false; }
        }

        static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

        // 把 Outlook 的报错翻成人话。
        static string Explain(COMException ex, string? notFound)
        {
            switch (unchecked((uint)ex.HResult))
            {
                case 0x80080005: case 0x80070005: return Elevated;                                              // 服务器启动失败 / 拒绝访问：多半是权限级别不一样
                case 0x800706BA: case 0x800706BE: case 0x80010108: case 0x80010007: return "Outlook 没有响应（可能刚被关掉）。打开 Outlook 再试。";
                case 0x80010001: case 0x8001010A: return "Outlook 正忙（可能开着一个对话框），下次再查。";      // 调用被拒绝 / 稍后重试
                case 0x8004010F: return notFound ?? NoSuchAccount;                                              // 找不到对象
                case 0x80004004: return "Outlook 拦下了这次读取（它弹出的安全提示被点了“拒绝”）。下次提示时点“允许”。";
            }
            return notFound != null && ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) ? notFound : "读 Outlook 出错：" + Cut(ex.Message, 160);
        }

        // 按名字找账号的收件箱（不分大小写）。找不到返回 null。
        public static object? Inbox(object session, string accountName, Bag bag)
        {
            dynamic ns = session;
            dynamic accounts = bag.Add((object)ns.Accounts);
            int count = accounts.Count;
            for (int i = 1; i <= count; i++)
            {
                dynamic account = accounts.Item(i);
                bool hit = false;
                try
                {
                    hit = string.Equals(((string?)account.DisplayName ?? "").Trim(), accountName.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (hit)
                    {
                        dynamic store = bag.Add((object)account.DeliveryStore);
                        if (store == null) return null;
                        return bag.Add((object)store.GetDefaultFolder(6));   // 6 = 收件箱
                    }
                }
                catch (COMException) { if (hit) return null; }
                finally { Release(account); }
            }
            return null;
        }

        const string PropMessageId = "http://schemas.microsoft.com/mapi/proptag/0x1035001F";   // 邮件自己的 Message-ID
        const string PropLastVerb = "http://schemas.microsoft.com/mapi/proptag/0x10810003";    // 最后对这封信做的动作：102 回复、103 全部回复

        // 读一封信要用的几项。只读属性，不改任何东西（不标已读、不存、不移动）。
        public static Message Read(object mail, DateTime received, string storeId, Func<Message, bool> wantBody, ref int bodies, int bodyLimit)
        {
            dynamic item = mail;
            string entryId = (string?)item.EntryID ?? "";
            string messageId = "";
            int verb = 0;
            dynamic? accessor = null;
            try
            {
                accessor = item.PropertyAccessor;
                try { messageId = ((string?)accessor.GetProperty(PropMessageId) ?? "").Trim(); } catch { }
                try { verb = Convert.ToInt32(accessor.GetProperty(PropLastVerb), CultureInfo.InvariantCulture); } catch { }
            }
            catch { }
            finally { Release(accessor); }
            bool read = !(bool)item.UnRead, replied = verb is 102 or 103;
            string subject = (string?)item.Subject ?? "";
            string name = "", address = "";
            try { name = ((string?)item.SenderName ?? "").Trim(); } catch { }
            // 发件人只有“还没读、还没回”的信才用得上；公司内部（Exchange）的地址要多问一次才拿得到，别的信就不问了。
            if (!read && !replied)
            {
                try { address = ((string?)item.SenderEmailAddress ?? "").Trim(); } catch { }
                if (address.StartsWith("/", StringComparison.Ordinal))
                {
                    address = "";
                    dynamic? sender = null, user = null;
                    try { sender = item.Sender; user = sender?.GetExchangeUser(); if (user != null) address = ((string?)user.PrimarySmtpAddress ?? "").Trim(); }
                    catch { }
                    finally { Release(user); Release(sender); }
                }
            }
            string from = name.Length > 0 && address.Length > 0 && !name.Equals(address, StringComparison.OrdinalIgnoreCase) ? $"{name} <{address}>" : name.Length > 0 ? name : address;
            var message = new Message(messageId.Length > 0 ? messageId : entryId, from, subject, received.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), read, replied, entryId, storeId, null);
            if (bodies < 30 && wantBody(message))
            {
                bodies++;
                string body = "";
                try { body = (string?)item.Body ?? ""; } catch { }
                message = message with { Body = body.Length > bodyLimit ? body[..bodyLimit] : body };
            }
            return message;
        }
    }
}

// “等你处理”里被点了“忽略”的事：记下它的 id，以后不再列出来、不再算进“等你 N”。
static class Ignored
{
    public static string FilePath => Path.Combine(Paths.SupportDir, "ignored.json");

    public static Dictionary<string, string> Load()
    {
        var map = new Dictionary<string, string>();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject root) return map;
            foreach (var (id, node) in root)
            {
                if (node is not JsonValue v || !v.TryGetValue<string>(out var at)) return new();   // 混进了别的东西就整份不认（和苹果版一样）
                map[id] = at;
            }
        }
        catch { }
        return map;
    }

    public static void Add(string id, string? action = null)
    {
        var all = Load();
        if (all.ContainsKey(id)) return;
        all[id] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + (action == null ? "" : " " + action);
        // 只留最近 2000 条，免得文件一直长。
        if (all.Count > 2000) all = all.OrderByDescending(p => p.Value, StringComparer.Ordinal).Take(2000).ToDictionary(p => p.Key, p => p.Value);
        var root = new JsonObject();
        foreach (var (key, value) in all.OrderBy(p => p.Key, StringComparer.Ordinal)) root[key] = value;
        Mail.SaveJson(root, FilePath);
    }

    // 从“等你处理”里去掉忽略过的，数量跟着减。
    public static void Filter(JsonObject root)
    {
        var ignored = Load();
        if (ignored.Count == 0 || root["waiting"] is not JsonArray waiting) return;
        int removed = 0;
        for (int i = waiting.Count - 1; i >= 0; i--)
            if (waiting[i] is JsonObject item && item["id"] is JsonValue v && v.TryGetValue<string>(out var id) && ignored.ContainsKey(id)) { waiting.RemoveAt(i); removed++; }
        if (removed == 0) return;
        var open = waiting.OfType<JsonObject>().Where(item => (string?)item["status"] == "open").ToList();
        if (root["counts"] is JsonObject counts) counts["waiting"] = open.Count;
        if (root["overall"] is JsonObject overall)
        {
            var reasons = (overall["reasons"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Where(reason => (string?)reason["kind"] != "waiting").Select(reason => (JsonNode)reason.DeepClone()).ToList();
            foreach (var item in open)
                reasons.Add(new JsonObject { ["kind"] = "waiting", ["item_id"] = item["id"]?.DeepClone(), ["task_id"] = item["task"]?.DeepClone(),
                    ["title"] = item["title"]?.DeepClone(), ["detail"] = item["detail"]?.DeepClone() });
            overall["reasons"] = new JsonArray(reasons.ToArray());
            if ((string?)overall["state"] == "waiting")
            {
                overall["state"] = open.Count == 0 ? "ok" : "waiting";
                overall["headline"] = open.Count == 0 ? "全部正常" : $"有 {open.Count} 件事等你处理。";
            }
            else overall.Remove("headline");
        }
    }
}
