using System.Text.Json.Nodes;

namespace TaskDeck;

// 邮件（照苹果版 main.swift 的“邮件”一段）：每 10 分钟在后台查一次，查完把工卡刷新一遍。
// 网页上“等你处理”里的邮件有两个按钮：回复（在 Outlook 里打开回复窗口）、忽略（以后不再列）。
sealed partial class DeckForm
{
    readonly System.Windows.Forms.Timer mailTimer = new() { Interval = 600_000 };
    bool mailChecking;

    // 工卡建好以后调一次：开始定时查，5 秒后先查第一次（等工卡自己先画出来）。
    void StartMail()
    {
        mailTimer.Tick += (_, _) => CheckMail();
        mailTimer.Start();
        var first = new System.Windows.Forms.Timer { Interval = 5000 };
        first.Tick += (_, _) => { first.Stop(); first.Dispose(); CheckMail(); };
        first.Start();
        FormClosed += (_, _) => mailTimer.Stop();
    }

    // 查一次邮件。没接邮箱、接的是现成状态文件、上一次还没查完时不查。
    // “立刻重新读取”、设置框改完邮箱以后也调它。
    void CheckMail()
    {
        if (Snapshot.UsesStatusFile(config) || string.IsNullOrWhiteSpace(config.MailAccount) || mailChecking) return;
        mailChecking = true;
        string account = config.MailAccount!, mode = config.MailMode ?? "important";
        var engine = config.AiEngine;
        Task.Run(() => { try { Mail.Check(account, mode, engine); } catch { } })
            .ContinueWith(_ => OnUi(() => { mailChecking = false; Push(true); }));
        // 窗口这时已经关了的话 OnUi 不会执行，标记留着也没关系（程序正在退出）。
    }

    // 网页发来的请求里和邮件有关的两种。处理了返回 true，调用方就不用再往下看了。
    //   { type: 'reply', id }   在 Outlook 里打开这封信的回复窗口（只打开，不发）
    //   { type: 'ignore', id }  记下“忽略”，马上从“等你处理”里拿掉
    bool HandleMailRequest(JsonObject body)
    {
        var type = (string?)body["type"];
        if (type is not ("reply" or "ignore") || body["id"] is not JsonValue v || !v.TryGetValue<string>(out var id) || id.Length == 0) return false;
        if (type == "ignore")
        {
            Ignored.Add(id);
            Push(true);
            return true;
        }
        if (!id.StartsWith("mail-", StringComparison.Ordinal)) return false;   // 不是邮件的“回复”不归这里管
        Task.Run(() => { try { return Mail.OpenReply(id); } catch (Exception ex) { return "没打开回复窗口：" + ex.Message; } })
            .ContinueWith(t => OnUi(() => { if (t.Result is string problem) Notice.Show(problem, "回复邮件"); }));
        return true;
    }
}
