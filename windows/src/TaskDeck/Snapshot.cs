using System.Text.Json.Nodes;

namespace TaskDeck;

// 推给网页的数据。真工卡和离屏出图共用这一份。
static class Snapshot
{
    static string lastStatusPath = "", lastValidStatus = "";
    public static bool StatusFileUnavailable { get; private set; }
    // 设置里填了 status_file（或带 TASKDECK_STATUS）时照苹果版直接用那个文件，不扫描。
    public static bool UsesStatusFile(Config config) =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TASKDECK_STATUS") ?? config.StatusFile);

    // 全部任务（没去掉隐藏的）。scan=false 时只拿上次的扫描结果，不扫（工卡界面线程用，不会卡）。
    public static string All(Config config, bool scan = true, bool force = false)
    {
        StatusFileUnavailable = false;
        var path = Environment.GetEnvironmentVariable("TASKDECK_STATUS") ?? config.StatusFile;
        if (string.IsNullOrWhiteSpace(path)) return scan ? Scanner.Cached(force) : Scanner.Peek();
        var full = Environment.ExpandEnvironmentVariables(path);
        if (!full.Equals(lastStatusPath, StringComparison.OrdinalIgnoreCase)) { lastStatusPath = full; lastValidStatus = ""; }
        try
        {
            var normalized = Json.Normalize(File.ReadAllText(full));
            if (normalized != null && JsonNode.Parse(normalized)?["projects"] is JsonArray) lastValidStatus = normalized;
            else StatusFileUnavailable = true;
        }
        catch { StatusFileUnavailable = true; }
        return lastValidStatus;
    }

    // 推给网页的：去掉“管理任务列表”里隐藏的任务，重新算数量和状态；
    // 本机扫描的再加上录音回顾（recap）、修理记录（requests、can_fix、ai_name）、邮件；最后拿掉点过“忽略”的事（顺序照苹果版 currentSnapshot）。
    // 接现成状态文件（status_file）时内容原样用，只做隐藏和“忽略”两样（和苹果版一样，那种电脑不在这里修任务、不查邮件）。
    public static string Current(Config config, IReadOnlyCollection<string>? hidden = null, bool scan = true, bool force = false)
    {
        var text = All(config, scan, force);
        if (text.Length == 0) return text;
        bool file = UsesStatusFile(config);
        if (!file) text = WithRecap(text);
        if (hidden != null && hidden.Count > 0) text = WithoutHidden(text, hidden);
        if (!file)
        {
            try
            {
                if (JsonNode.Parse(text) is JsonObject root) { Repairs.Merge(root, config.AiEngine ?? "claude"); text = root.ToJsonString(); }
            }
            catch { }
        }
        // 邮件合进“等你处理”，再去掉点过“忽略”的（Mail.cs）。状态文件、又没忽略过什么时一个字不改。
        return Mail.Apply(text, config, file);
    }

    // 本机扫描的结果没有 recap，加上工卡自己从本机文件拼出来的（见 Recap.cs）。status_file 里带的 recap 原样用。
    static string WithRecap(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root) return text;
            root["recap"] = Recap.Build(DateTimeOffset.Now);
            return root.ToJsonString();
        }
        catch { return text; }
    }

    // 总状态（overall）：本机扫描的结果里没有，网页按 counts 判断，隐藏后自然跟着变。
    // status_file 里带的 overall 是导出那一方的结论（里面还有和任务无关的原因，比如等你处理的事），原样保留，不因为隐藏而改。
    public static string WithoutHidden(string text, IReadOnlyCollection<string> hidden)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(text) as JsonObject; } catch { return text; }
        if (root?["projects"] is not JsonArray projects) return text;
        bool changed = false;
        for (int p = projects.Count - 1; p >= 0; p--)
        {
            if (projects[p] is not JsonObject project || project["tasks"] is not JsonArray tasks) continue;
            for (int t = tasks.Count - 1; t >= 0; t--)
                if (tasks[t] is JsonObject task && (string?)task["id"] is string id && hidden.Contains(id)) { tasks.RemoveAt(t); changed = true; }
            if (tasks.Count == 0) projects.RemoveAt(p);
        }
        if (!changed) return text;
        Scanner.Recount(root);
        return root.ToJsonString();
    }

    // 全部任务的列表，给“管理任务列表”用：(编号, 类别, 名字, 状态说明)。
    public static List<(string Id, string Kind, string Name, string Detail)> Tasks(string text)
    {
        var list = new List<(string, string, string, string)>();
        try
        {
            if (JsonNode.Parse(text)?["projects"] is not JsonArray projects) return list;
            foreach (var project in projects.OfType<JsonObject>())
                foreach (var task in (project["tasks"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                    if ((string?)task["id"] is string id)
                        list.Add((id, (string?)task["kind"] ?? (string?)project["name"] ?? "", (string?)task["name"] ?? id, (string?)task["detail"] ?? ""));
        }
        catch { }
        return list;
    }

    // 工卡上的名字和头像：用设置里的，没设就用 Windows 用户名和名字的第一个字，不显示网页里自带的照片。
    public static string OperatorScript(Config config)
    {
        var name = Identity.CurrentName(config);
        // 完整页面上“叫 X 来修”按钮的名字跟着选的 AI 走（苹果版 operatorScript 的 window.__aiName）。
        var ai = $"window.__aiName={Json.Str(Ai.Engine(config.AiEngine)?.Name ?? "Claude")}; ";
        // 名字长了会折成好几行，把下面的状态挤下去：超过两行就把字号一点点调小（最小 20px），直到两行放得下。
        // 工卡样式（deck.js）用 !important 定了字号，这里也要带 important 才盖得过。
        var script = ai + $"var n=document.getElementById('badge-name'); if(n){{ n.textContent={Json.Str(name)}; n.style.removeProperty('font-size'); " +
                     "var s=parseFloat(getComputedStyle(n).fontSize)||34, lh=parseFloat(getComputedStyle(n).lineHeight)/s||1.05; " +
                     "while(s>20 && n.getBoundingClientRect().height>s*lh*2+2){ s-=2; n.style.setProperty('font-size',s+'px','important'); } }";
        // 头像：照片和“名字第一个字”两种显示来回切换，不删网页里的元素（删了以后运行中再换头像就找不到地方放了），
        // 也不删头像框里别的东西（照片框的装饰、印章）。
        var data = AvatarData(config);
        var first = name.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(name) : "?";
        script += "var i=document.getElementById('badge-img'); var b=i&&i.parentNode; if(b){ var t=document.getElementById('badge-letter');" +
                  " if(!t){ t=document.createElement('div'); t.id='badge-letter'; t.style.cssText='position:absolute;inset:0;z-index:2;display:flex;align-items:center;justify-content:center;font:900 44px serif;color:#ff7a1a;'; b.insertBefore(t,i.nextSibling); }";
        // “上班中”印章（deck.js 的 .duty-stamp）是盖在照片上的半透明水印；首字和它在同一个位置会叠成“上测中”，
        // 所以只在显示首字时把印章藏起来（用 visibility，不碰 deck.js 自己用来开关印章的 hidden）。
        script += " var st=b.querySelector('.duty-stamp');";
        script += data != null
            ? $" i.src='{data}'; i.style.display=''; t.style.display='none'; if(st) st.style.visibility=''; }}"
            : $" i.style.display='none'; t.textContent={Json.Str(first)}; t.style.display='flex'; if(st) st.style.visibility='hidden'; }}";
        return script;
    }

    // 头像图片转成网页能直接用的 data: 地址。读不到、太大（超过 5MB）就当没设头像，不让工卡崩。
    // 按文件开头几个字节认格式（不看扩展名）。
    // 读一次就记住（按路径、大小、修改时间），每次推送不再重读、重新转码。
    static string avatarKey = "";
    static string? avatarCache;

    static string? AvatarData(Config config)
    {
        if (string.IsNullOrWhiteSpace(config.AvatarPath)) return null;
        try
        {
            var file = new FileInfo(Environment.ExpandEnvironmentVariables(config.AvatarPath));
            if (!file.Exists || file.Length > 5 * 1024 * 1024) return null;
            var key = $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
            if (key == avatarKey) return avatarCache;
            avatarKey = key;
            return avatarCache = Read(file);
        }
        catch { return null; }
    }

    static string? Read(FileInfo file)
    {
        try
        {
            var bytes = File.ReadAllBytes(file.FullName);
            string type = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? "png"
                : bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "jpeg"
                : bytes.Length > 2 && bytes[0] == 0x47 && bytes[1] == 0x49 ? "gif"
                : bytes.Length > 1 && bytes[0] == 0x42 && bytes[1] == 0x4D ? "bmp" : "";
            return type.Length == 0 ? null : $"data:image/{type};base64,{Convert.ToBase64String(bytes)}";
        }
        catch { return null; }
    }
}
