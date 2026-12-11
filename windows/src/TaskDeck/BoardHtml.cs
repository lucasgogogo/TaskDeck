using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 从工卡下沿伸出来的几块板（待办、回顾、每日总结、会议纪要、随手记）的网页。照苹果版 main.swift 的
// boardPage / boardSkinStyle / todoBoardHTML / dailyBoardHTML / meetingBoardHTML / recapBoardHTML 原样拼，
// 只有一处不同：苹果版网页给程序发消息用 webkit.messageHandlers.todo.postMessage，Windows 版在板子里垫了一个同名的转发（见 BoardForm.Shim）。
static class BoardHtml
{
    // 现在用的皮肤（工卡启动时填）。板子的样子跟着它走：EVA 是黑橙切角，苹果风、Loopy 是浅色圆角。
    public static DeckDesign Design = new();
    public static bool Soft => Design.Layer == "soft";

    public static string Esc(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static string Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    // recap.date 是今天（多伦多）才用 recap.hours。
    public static List<JsonObject> TodayHours(JsonObject? recap)
    {
        if (recap == null || Str(recap["date"]) != Toronto.Day(DateTimeOffset.Now) || recap["hours"] is not JsonArray hours) return new();
        return hours.OfType<JsonObject>().ToList();
    }

    // 原地刷新时不再播一遍逐条淡入。
    public static string Page(string code, string title, int count, string body, bool still = false)
    {
        var stillStyle = still ? "<style>.item{animation:none!important;opacity:1!important;transform:none!important}</style>" : "";
        return """
        <!doctype html><meta charset="utf-8"><style>
        html,body{margin:0;height:100%;background:transparent;overflow:hidden}
        body{font-family:"PingFang SC",sans-serif;color:#f4efe6}
        .board{position:absolute;inset:0;overflow-y:auto;background:rgba(6,6,8,0.985);border:2px solid #ff7a1a;border-top:0;box-sizing:border-box;
          clip-path:polygon(0 0,100% 0,100% calc(100% - 18px),calc(100% - 18px) 100%,18px 100%,0 calc(100% - 18px))}
        .head{position:sticky;top:0;z-index:1;height:52px;display:flex;align-items:center;gap:12px;padding:0 14px 0 0;background:#000;border-bottom:2px solid #ff7a1a;
          font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift",sans-serif;font-stretch:condensed;font-weight:700;font-size:22px;letter-spacing:.12em;color:#ff7a1a}
        .head i{align-self:stretch;width:46px;background:repeating-linear-gradient(-45deg,#ff7a1a 0 6px,#000 6px 12px);background-size:16.97px 100%;animation:m .6s linear infinite}
        .head b{margin-left:auto;color:#000;background:#ff7a1a;padding:2px 10px;font-variant-numeric:tabular-nums}
        @keyframes m{to{background-position:16.97px 0}}
        .list{margin:0;padding:4px 14px 26px;list-style:none}
        .item{padding:9px 0;border-top:1px dashed rgba(255,122,26,.3);opacity:0;transform:translateY(-6px);animation:in .35s ease-out forwards}
        .item:first-child{border-top:0}
        .todo{display:grid;grid-template-columns:24px 1fr;column-gap:10px}
        .todo i{width:14px;height:14px;margin-top:6px;border:2px solid #ff7a1a}
        .todo span{font-size:20px;line-height:1.35}
        .todo em{grid-column:2;font-style:normal;font-size:18px;color:rgba(244,239,230,.55)}
        .todo{cursor:pointer}
        .addbtn{position:absolute;right:22px;bottom:22px;width:44px;height:44px;border:2px solid #ff7a1a;background:#000;color:#ff7a1a;font:700 34px/38px sans-serif;cursor:pointer;padding:0;z-index:3}
        .addbtn:hover{background:#ff7a1a;color:#000}
        .addrow{position:absolute;left:14px;right:80px;bottom:22px;z-index:3}
        .addrow[hidden]{display:none}
        .tnone{margin:0!important;padding:18px 14px 86px}
        .addrow input{width:100%;box-sizing:border-box;height:44px;padding:0 12px;background:#050505;border:2px solid #ff7a1a;color:#f4efe6;font:20px "PingFang SC",sans-serif;outline:none}
        .list{padding-bottom:76px!important}
        .todo i{position:relative;box-sizing:border-box;width:18px;height:18px;margin-top:4px}
        .todo.done i{background:#ff7a1a}
        .todo.done i::after{content:"";position:absolute;left:4px;top:0;width:5px;height:10px;border:solid #000;border-width:0 3px 3px 0;transform:rotate(45deg)}
        .todo.done span{text-decoration:line-through;color:rgba(244,239,230,.45)}
        .hour h3{margin:0 0 4px;font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift",sans-serif;font-stretch:condensed;font-size:22px;letter-spacing:.06em;color:#ff7a1a;font-weight:700}
        .hour h3 small{font-size:18px;color:rgba(244,239,230,.55);font-weight:400;margin-left:8px}
        .hour p{margin:0;font-size:19px;line-height:1.45}
        .hour ul{margin:6px 0 0;padding-left:22px;font-size:18px;line-height:1.4;color:rgba(244,239,230,.82)}
        .quiet{font-size:18px;color:rgba(244,239,230,.45)}
        @keyframes in{to{opacity:1;transform:none}}
        .none{margin:16px 14px 26px;font-size:18px;color:rgba(244,239,230,.6)}
        </style><div class="board"><div id="c"><div class="head"><i></i>
        """ + (Soft ? "" : code + " · ") + title + (count >= 0 ? "<b>" + count + "</b>" : "") + "</div>" + body + """
        </div></div>
        <script>document.querySelectorAll('.item').forEach(function(n,i){n.style.animationDelay=(0.25+i*0.08)+'s'})
        ;(function(){var b=document.querySelector('.addbtn'),r=document.querySelector('.addrow'),i=document.getElementById('addin');if(!b)return;
        b.addEventListener('click',function(){r.hidden=false;try{webkit.messageHandlers.todo.postMessage({focus:1})}catch(e){}setTimeout(function(){i.focus()},60)});
        i.addEventListener('keydown',function(e){if(e.key==='Enter'&&!e.isComposing&&i.value.trim()){try{webkit.messageHandlers.todo.postMessage({add:i.value})}catch(x){}i.value=''}else if(e.key==='Escape'){r.hidden=true}})})();
        document.querySelectorAll('.todo[data-id]').forEach(function(n){n.addEventListener('click',function(){n.classList.toggle('done');try{webkit.messageHandlers.todo.postMessage(JSON.parse(n.getAttribute('data-id'))[0])}catch(e){}})})</script>
        """ + "\n" + stillStyle + SkinStyle();
    }

    // 苹果风、Loopy 皮肤下，伸出的几块板换成同一套样子：浅色底、圆角、系统字，强调色换成蓝或粉。
    // 写成一段盖在最后的样式，板子的内容和按钮一处不动。EVA 皮肤返回空。照苹果版 boardSkinStyle。
    // 字体：苹果版写的是苹果的系统字和圆体，Windows 上没有，后面补上 Segoe UI 和微软雅黑。
    public static string SkinStyle()
    {
        if (!Soft) return "";
        bool loopy = Design.Skin == "loopy";
        var vars = loopy
            ? "--bg:#fff3f7;--card:#ffffff;--ink:#6b2140;--muted:#b0557a;--acc:#e0356f;--soft:#ffe3ec;--line:#ffc8d9;--edge:rgba(255,255,255,.95);--font:ui-rounded,\"SF Pro Rounded\",\"PingFang SC\",\"Segoe UI\",\"Microsoft YaHei UI\",sans-serif;--r:26px"
            : "--bg:#f5f5f7;--card:#ffffff;--ink:#1d1d1f;--muted:#86868b;--acc:#007aff;--soft:rgba(0,122,255,.12);--line:rgba(0,0,0,.1);--edge:rgba(0,0,0,.12);--font:-apple-system,\"SF Pro Text\",\"PingFang SC\",\"Segoe UI\",\"Microsoft YaHei UI\",sans-serif;--r:22px";
        int tuck = (int)(Design.BoardTuck * 2);
        var shadow = loopy ? "0 5px 0 #ffadc7" : "0 1px 3px rgba(0,0,0,.1)";
        return $$"""
        <style>
        :root{{{vars}}}
        body{font-family:var(--font)!important;color:var(--ink)!important;-webkit-font-smoothing:antialiased}
        .board{background:var(--bg)!important;border:{{(loopy ? "5px" : "1px")}} solid var(--edge)!important;border-top:0!important;clip-path:none!important;border-radius:0 0 var(--r) var(--r)!important}
        #c{padding-top:{{tuck}}px}
        .head{top:{{tuck}}px!important;background:var(--bg)!important;border-bottom:1px solid var(--line)!important;color:var(--ink)!important;font-family:var(--font)!important;font-weight:{{(loopy ? "800" : "700")}}!important;letter-spacing:0!important;font-size:24px!important;padding:0 16px 0 20px!important}
        .head i{display:none!important}
        .head b{background:var(--soft)!important;color:var(--acc)!important;border-radius:999px;padding:2px 14px!important}
        .item{border-top:1px solid var(--line)!important}
        .item:first-child{border-top:0!important}
        .todo i{border:2px solid var(--acc)!important;border-radius:50%!important}
        .todo.done i{background:var(--acc)!important}
        .todo.done i::after{border-color:#fff!important}
        .todo em,.todo.done span,.quiet,.none,.rc-min,.rc-meta,.hour h3 small,.mt-who,.mt-meta,.mt-body small{color:var(--muted)!important}
        .addbtn{border:0!important;background:var(--acc)!important;color:#fff!important;border-radius:50%!important}
        .addrow input{background:#fff!important;border:2px solid var(--acc)!important;color:var(--ink)!important;border-radius:14px!important;font-family:var(--font)!important}
        .hour h3,.rc-code,.rc-pts,.mt-meta span,.mt-body h4{color:var(--acc)!important;font-family:var(--font)!important;letter-spacing:0!important}
        .hour ul,.rc-sum,.rc ul,.mt-title,.mt-sum,.mt-body h5,.mt-body ul{color:var(--ink)!important}
        .list.rc-list::before{background:var(--line)!important}
        .tl{color:var(--acc)!important;font-family:var(--font)!important}
        .tl b{font-size:26px!important;letter-spacing:0!important}
        .tl small{color:var(--muted)!important;letter-spacing:0!important}
        .tl i{background:var(--acc)!important;box-shadow:none!important;border-radius:50%!important;transform:none!important}
        .tl::after{background:var(--acc)!important}
        .rq .tl{color:var(--muted)!important}
        .rq .tl i{background:var(--bg)!important;border-color:var(--muted)!important}
        .rq .tl::after{background:var(--line)!important}
        .rc{border:0!important;background:var(--card)!important;border-radius:18px!important;box-shadow:{{shadow}}}
        .rc::after{display:none!important}
        .rc-head{font-family:var(--font)!important;letter-spacing:0!important}
        .rc-tag{background:var(--acc)!important;color:#fff!important;clip-path:none!important;border-radius:999px;padding:2px 14px!important;font-size:21px!important}
        .rc-bars i{border-color:var(--acc)!important;transform:none!important;border-radius:3px}
        .rc-bars i.on{background:var(--acc)!important}
        .rc ul{border-top:1px solid var(--line)!important}
        .rq{border:1px dashed var(--line)!important;border-radius:14px;color:var(--muted)!important;font-family:var(--font)!important;letter-spacing:0!important}
        .rq-tag{border-color:var(--line)!important;color:var(--muted)!important;border-radius:999px}
        .rq > i{display:none!important}
        .del,.mdel{border:0!important;background:var(--soft)!important;color:var(--acc)!important;border-radius:50%!important}
        .del:hover,.mdel:hover{background:var(--acc)!important;color:#fff!important}
        .mt.item{border:0!important;background:var(--card)!important;border-radius:18px;overflow:hidden;box-shadow:{{shadow}}}
        .mt-bar{background:var(--soft)!important;color:var(--acc)!important;font-family:var(--font)!important;font-size:21px!important;padding:6px 8px 6px 16px!important}
        .mt-bar b{font-size:23px!important;letter-spacing:0!important;padding-top:0!important}
        .mt-bar i{background:none!important}
        .mt-body{border-top:1px solid var(--line)!important}
        {{Design.BoardCss}}
        </style>
        """;
    }

    // MARK: 待办板（S:1821~1853）

    static string IdAttr(string id) => Esc(JsonSerializer.Serialize(new[] { id }, Relaxed)).Replace("'", "&#39;");

    public static (string Html, int Open) Todo(JsonObject? recap, bool still)
    {
        var items = new List<string>(); var doneItems = new List<string>();
        var doneMap = TodoStore.ReadDone();
        var date = Str(recap?["date"]);
        foreach (var hour in TodayHours(recap))
        {
            var label = hour["from"] is JsonValue ? Str(hour["from"]) : (hour["hour"] is JsonValue ? Str(hour["hour"]) + ":00" : "");
            foreach (var todo in (hour["todos"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                var what = Str(todo["what"]);
                if (what.Length == 0) continue;
                var who = Str(todo["who"]) is var w && w == "未说明" ? "" : Str(todo["who"]);
                var when = Str(todo["when"]) is var wn && wn == "未说明" ? "" : Str(todo["when"]);
                var meta = string.Join(" · ", new[] { who, when, label + " 提到" }.Where(s => s.Length > 0));
                var id = date + "|" + Str(hour["hour"]) + "|" + what;
                bool isDone = doneMap.ContainsKey(id);
                var row = $"<li class=\"item todo{(isDone ? " done" : "")}\" data-id='{IdAttr(id)}'><i></i><span>{Esc(what)}</span><em>{Esc(meta)}</em></li>";
                (isDone ? doneItems : items).Add(row);
            }
        }
        var today = date.Length == 0 ? Toronto.Day(DateTimeOffset.Now) : date;
        foreach (var item in TodoStore.ReadManual().Where(i => i.Date == today))
        {
            if (item.What.Length == 0) continue;
            var id = today + "|manual|" + item.What;
            bool isDone = doneMap.ContainsKey(id);
            var row = $"<li class=\"item todo{(isDone ? " done" : "")}\" data-id='{IdAttr(id)}'><i></i><span>{Esc(item.What)}</span><em>自己加的</em></li>";
            (isDone ? doneItems : items).Add(row);
        }
        var all = items.Concat(doneItems).ToList();
        var list = all.Count == 0 ? "<p class=\"none tnone\">今天还没有待办。<br>点右下角 ＋ 自己加一条。</p>" : $"<ol class=\"list\">{string.Concat(all)}</ol>";
        const string add = "<div class=\"addrow\" hidden><input id=\"addin\" maxlength=\"200\" placeholder=\"写一条待办，回车保存\"></div><button class=\"addbtn\" aria-label=\"加一条待办\">＋</button>";
        return (Page("TODO", "今日待办", items.Count, list + add, still), items.Count);
    }

    // MARK: 回顾板、每日总结板（S:1855~1964）

    const string RecapStyle = """
        <style>
        .list.rc-list{position:relative;padding:12px 14px 28px 92px;display:flex;flex-direction:column;gap:12px}
        .list.rc-list::before{content:"";position:absolute;left:72px;top:0;bottom:0;width:2px;background:linear-gradient(180deg,#ff7a1a,rgba(255,122,26,.25))}
        .tl{position:absolute;left:-92px;top:8px;width:92px;height:30px;font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift",sans-serif;font-stretch:condensed;font-weight:700;color:#ff7a1a;font-variant-numeric:tabular-nums}
        .tl b{position:absolute;left:6px;top:0;font-size:32px;line-height:1;letter-spacing:.02em}
        .tl small{position:absolute;left:8px;top:30px;font-size:18px;color:rgba(255,122,26,.6);letter-spacing:.06em}
        .tl i{position:absolute;left:73px;top:10px;width:12px;height:12px;margin-left:-6px;background:#ff7a1a;transform:rotate(45deg);box-shadow:0 0 8px rgba(255,122,26,.8)}
        .tl::after{content:"";position:absolute;left:79px;top:15px;width:13px;height:2px;background:#ff7a1a}
        .rq .tl{top:2px;color:rgba(244,239,230,.4)}
        .rq .tl b{font-size:24px}
        .rq .tl small{display:none}
        .rq .tl i{top:7px;width:10px;height:10px;margin-left:-5px;background:#000;border:2px solid rgba(244,239,230,.4);box-shadow:none;box-sizing:border-box}
        .rq .tl::after{top:11px;background:rgba(244,239,230,.3)}
        .rc{position:relative;border:1px solid rgba(255,122,26,.35);border-left:4px solid #ff7a1a;background:rgba(255,122,26,.05);padding:10px 14px 12px 14px}
        .rc::after{content:"";position:absolute;right:-1px;top:-1px;width:14px;height:14px;border-top:2px solid #ff7a1a;border-right:2px solid #ff7a1a}
        .rc-head{display:flex;align-items:center;gap:10px;font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift",sans-serif;font-stretch:condensed;font-weight:700;letter-spacing:.12em}
        .rc-tag{background:#ff7a1a;color:#000;font-size:24px;padding:3px 14px 1px 10px;clip-path:polygon(0 0,100% 0,calc(100% - 9px) 100%,0 100%);font-variant-numeric:tabular-nums}
        .rc-code{font-size:18px;color:#ff7a1a}
        .rc-min{margin-left:auto;font-size:18px;color:rgba(244,239,230,.55)}
        .rc-sum{margin:10px 0 0;font-size:26px;line-height:1.45;color:#f4efe6}
        .rc-meta{display:flex;align-items:center;gap:12px;margin-top:10px;font-size:18px;color:rgba(244,239,230,.55)}
        .rc-bars{display:flex;gap:3px}
        .rc-bars i{width:16px;height:9px;border:1px solid #ff7a1a;transform:skewX(-20deg)}
        .rc-bars i.on{background:#ff7a1a}
        .rc-pts{margin-left:auto;color:#ff7a1a;font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift",sans-serif;font-stretch:condensed;font-weight:700;letter-spacing:.1em}
        .rc-pts b{display:inline-block;transition:transform .2s}
        .rc.open .rc-pts b{transform:rotate(90deg)}
        .rc ul{display:none;margin:10px 0 0;padding:10px 0 0 22px;border-top:1px dashed rgba(255,122,26,.35);font-size:21px;line-height:1.45;color:rgba(244,239,230,.85)}
        .rc.open ul{display:block}
        .rc.can{cursor:pointer}
        .rc,.rq{overflow:visible}
        .tl b{left:4px;font-size:26px;white-space:nowrap}
        .rq span{white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:0}
        .rc-head{flex-wrap:wrap;row-gap:2px}
        .rc-head span{white-space:nowrap}
        .rq{position:relative;display:flex;align-items:center;gap:10px;border:1px dashed rgba(244,239,230,.25);padding:6px 10px;font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift",sans-serif;font-stretch:condensed;font-size:18px;letter-spacing:.1em;color:rgba(244,239,230,.45)}
        .rq-tag{border:1px solid rgba(244,239,230,.35);padding:1px 8px;color:rgba(244,239,230,.6);font-size:20px;font-variant-numeric:tabular-nums}
        .rq i{margin-left:auto;width:60px;align-self:stretch;background:repeating-linear-gradient(-45deg,rgba(244,239,230,.18) 0 5px,transparent 5px 10px)}
        </style>
        <script>document.addEventListener('click',function(e){var n=e.target.closest('.rc.can');if(!n)return;n.classList.toggle('open');try{webkit.messageHandlers.todo.postMessage({resize:1})}catch(x){}})</script>
        """;

    static List<string> Strings(JsonNode? node) => (node as JsonArray ?? new JsonArray()).Select(Str).Where(s => s.Length > 0).ToList();

    static readonly string[] Weekday = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
    static string WeekdayOf(string date) => DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? Weekday[(int)d.DayOfWeek] : "";

    // 放进 data-xxx='…' 里的 JSON 数组（单引号包着，所以单引号要另外转）。
    static string JsonAttr(params string[] values) => Esc(JsonSerializer.Serialize(values, Relaxed)).Replace("'", "&#39;");

    // 每日总结的删除键：每天一块右上角一个、展开后每条重点后面一个；涉及隐私，是真删。
    // 点一下直接删，不弹确认（和工卡别的按钮一样）。点删除键不会顺带展开/收起那一天。
    const string DailyDeleteStyle = """
        <style>
        .del{flex:none;width:30px;height:30px;padding:0;border:1px solid rgba(255,122,26,.6);background:#000;color:#ff7a1a;font:700 18px/28px sans-serif;cursor:pointer;margin-left:10px}
        .del:hover{background:#ff7a1a;color:#000}
        .rq .del{margin-left:8px}
        .rc ul li{display:flex;align-items:flex-start;gap:8px}
        .rc ul li span{flex:1}
        .del.sm{width:24px;height:24px;font-size:14px;line-height:22px;margin-top:3px}
        .rc-head .rc-code,.rc-head .rc-min{white-space:nowrap}
        .rc-head .rc-code{overflow:hidden;text-overflow:ellipsis;min-width:0}
        .rc-head .rc-min{letter-spacing:.04em}
        </style>
        <script>document.addEventListener('click',function(e){var b=e.target.closest('.del');if(!b)return;e.stopPropagation();e.preventDefault();
        var m={date:b.dataset.date};if(b.dataset.index!=null){m.index=Number(b.dataset.index);try{m.text=JSON.parse(b.dataset.text)[0]}catch(x){return}}
        var li=b.closest('li');if(li)li.style.opacity='.3';try{webkit.messageHandlers.todo.postMessage({dailyDelete:m})}catch(x){}},true)
        document.addEventListener('click',function(e){var n=e.target.closest('.rc.can[data-date]');if(!n)return;try{webkit.messageHandlers.todo.postMessage({dailyOpen:n.dataset.date,open:n.classList.contains('open')})}catch(x){}})</script>
        """;

    // 每日总结板：样子和回顾板一样，只是按天：新的一天在上，左边时间线写日期和星期；点一天展开当天重点。
    // openDates：哪几天是展开的（删一条后板子重画，展开的那天保持展开，方便接着删）。
    public static string Daily(JsonObject? recap, bool still, ISet<string>? openDates = null)
    {
        var days = (recap?["days"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(d => Str(d["date"]).Length == 10 && Str(d["status"]) != "deleted")
            .OrderByDescending(d => Str(d["date"]), StringComparer.Ordinal).ToList();
        int done = 0;
        var today = Toronto.Day(DateTimeOffset.Now);
        var yesterday = DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        var items = days.Select(day =>
        {
            var date = Str(day["date"]);
            var md = string.Join("/", date.Split('-').Skip(1).Select(p => int.TryParse(p, out var n) ? n.ToString() : "0"));
            var tl = $"<div class=\"tl\"><b>{Esc(md)}</b><small>{WeekdayOf(date)}</small><i></i></div>";
            var delDay = $"<button class=\"del\" data-date=\"{Esc(date)}\" aria-label=\"删掉这一天的总结\">✕</button>";
            var summary = Str(day["summary"]);
            if (Str(day["status"]) != "ok" || summary.Length == 0) return $"<li class=\"item rq\">{tl}<span>NO DATA · 这天没有可总结的录音</span><i></i>{delDay}</li>";
            done++;
            var notes = Strings(day["notes"]);
            int hours = (day["hours"] as JsonArray ?? day["hours_used"] as JsonArray ?? new JsonArray()).Count;
            var list = notes.Count == 0 ? "" : "<ul>" + string.Concat(notes.Select((n, i) =>
                $"<li><span>{Esc(n)}</span><button class=\"del sm\" data-date=\"{Esc(date)}\" data-index=\"{i}\" data-text='{JsonAttr(n)}' aria-label=\"删掉这一条\">✕</button></li>")) + "</ul>";
            var code = date == today ? "TODAY · 今日总结" : date == yesterday ? "YESTERDAY · 昨日总结" : "DAILY · 每日总结";
            bool open = notes.Count > 0 && openDates != null && openDates.Contains(date);
            return $"<li class=\"item rc{(notes.Count == 0 ? "" : " can")}{(open ? " open" : "")}\" data-date=\"{Esc(date)}\">{tl}<div class=\"rc-head\"><span class=\"rc-code\">{code}</span><span class=\"rc-min\">{hours} 小时有录音</span>{delDay}</div>"
                + $"<p class=\"rc-sum\">{Esc(summary)}</p>"
                + (notes.Count == 0 ? "" : $"<div class=\"rc-meta\"><span class=\"rc-pts\">重点 {notes.Count:00} <b>▸</b></span></div>") + list + "</li>";
        }).ToList();
        var body = days.Count == 0 ? "<p class=\"none\">还没有每日总结。每天 23:00 用当天的每小时回顾写一份。</p>" : RecapStyle + DailyDeleteStyle + $"<ol class=\"list rc-list\">{string.Concat(items)}</ol>";
        return Page("DAILY", "每日总结", done, body, still);
    }

    // MARK: 会议纪要（底下单独一格；有了就加进来，写清楚时间，可以删）
    // 一场会一块：橙底黑字的头写日期、星期、几点几分到几点几分，右边是删除键；点开看定下来的事、会后要做、没定的事和谈了什么。
    const string MeetingStyle = """
        <style>
        .list.mt-list{padding:14px 14px 28px!important;display:flex;flex-direction:column;gap:14px}
        .mt.item{border:2px solid #ff7a1a;padding:0;background:rgba(255,122,26,.08);cursor:pointer}
        .mt-bar{display:flex;align-items:center;gap:12px;background:#ff7a1a;color:#000;padding:4px 6px 4px 12px;font-family:"DIN Condensed","Avenir Next Condensed","Bahnschrift Condensed","Bahnschrift","PingFang SC",sans-serif;font-stretch:condensed;font-weight:700;font-size:23px;line-height:30px;white-space:nowrap;font-variant-numeric:tabular-nums}
        .mt-bar b{font-size:28px;letter-spacing:.02em;padding-top:3px}
        .mt-bar i{flex:1;height:12px;background:repeating-linear-gradient(-45deg,#000 0 6px,transparent 6px 12px);opacity:.7}
        .mdel{flex:none;width:30px;height:30px;padding:0;border:0;background:#000;color:#ff7a1a;font:700 18px/30px sans-serif;cursor:pointer}
        .mdel:hover{background:#fff;color:#000}
        .mt-in{padding:10px 14px 12px}
        .mt-title{margin:0;font-size:29px;line-height:1.35;font-weight:700;color:#fff}
        .mt-who{margin:6px 0 0;font-size:19px;color:rgba(244,239,230,.6)}
        .mt-sum{margin:8px 0 0;font-size:24px;line-height:1.45}
        .mt-meta{display:flex;align-items:center;margin-top:10px;font-size:18px;color:rgba(244,239,230,.55)}
        .mt-meta span{margin-left:auto;color:#ff7a1a;font-weight:700}
        .mt-meta b{display:inline-block;transition:transform .2s}
        .mt.open .mt-meta b{transform:rotate(90deg)}
        .mt-body{display:none;border-top:1px dashed rgba(255,122,26,.5);margin-top:12px;cursor:auto;-webkit-user-select:text;user-select:text}
        .mt.open .mt-body{display:block}
        .mt-body h4{margin:16px 0 4px;font-size:19px;letter-spacing:.06em;color:#ff7a1a}
        .mt-body h5{margin:10px 0 2px;font-size:22px;line-height:1.4;color:#fff}
        .mt-body ul{margin:2px 0 0;padding:0 0 0 22px;font-size:21px;line-height:1.45;color:rgba(244,239,230,.85)}
        .mt-body li{margin:3px 0}
        .mt-body small{display:block;font-size:18px;color:rgba(244,239,230,.55)}
        </style>
        <script>document.addEventListener('click',function(e){var n=e.target.closest('.mt');if(!n||e.target.closest('.mt-body'))return;
        var key=JSON.parse(n.dataset.key),post=function(m){try{webkit.messageHandlers.todo.postMessage(m)}catch(x){}};
        if(e.target.closest('.mdel')){n.style.opacity='.3';post({meetingDelete:{date:key[0],from:key[1],title:key[2]}});return}
        n.classList.toggle('open');post({meetingOpen:n.dataset.key,open:n.classList.contains('open')});post({resize:1})})</script>
        """;

    // 一份会议纪要在板上的记号（日期、几点开始、标题），展开/收起、删除都用它认是哪一份。
    public static string MeetingKey(string date, string from, string title) => JsonSerializer.Serialize(new[] { date, from, title }, Relaxed);
    public static string MeetingKey(JsonObject meeting) => MeetingKey(Str(meeting["date"]), Str(meeting["from"]), Str(meeting["title"]));

    public static string Meeting(bool still, ISet<string>? openKeys = null)
    {
        static string List(IEnumerable<string> rows) => "<ul>" + string.Concat(rows.Select(r => $"<li>{Esc(r)}</li>")) + "</ul>";
        var items = Recap.Meetings().Select(meeting =>
        {
            string title = Str(meeting["title"]), date = Str(meeting["date"]), from = Str(meeting["from"]), to = Str(meeting["to"]);
            List<string> people = Strings(meeting["people"]), decisions = Strings(meeting["decisions"]), open = Strings(meeting["open"]);
            var topics = (meeting["topics"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            var todos = (meeting["todos"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(x => Str(x["what"]).Length > 0).ToList();
            var body = "";
            if (decisions.Count > 0) body += "<h4>定下来的事</h4>" + List(decisions);
            if (todos.Count > 0)
                body += "<h4>会后要做</h4><ul>" + string.Concat(todos.Select(todo =>
                {
                    var meta = string.Join(" · ", new[] { Str(todo["who"]), Str(todo["when"]) }.Where(x => x.Length > 0 && x != "未说明"));
                    return $"<li>{Esc(Str(todo["what"]))}{(meta.Length == 0 ? "" : $"<small>{Esc(meta)}</small>")}</li>";
                })) + "</ul>";
            if (open.Count > 0) body += "<h4>还没定的事</h4>" + List(open);
            if (topics.Count > 0) body += "<h4>谈了什么</h4>" + string.Concat(topics.Select(x => $"<h5>{Esc(Str(x["title"]))}</h5>" + List(Strings(x["points"]))));
            var counts = string.Join(" · ", new[] { topics.Count == 0 ? "" : $"议题 {topics.Count}", decisions.Count == 0 ? "" : $"定了 {decisions.Count}", todos.Count == 0 ? "" : $"要做 {todos.Count}" }.Where(x => x.Length > 0));
            var parts = date.Split('-').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
            var day = (parts.Length == 3 ? $"{parts[1]} 月 {parts[2]} 日 " : "") + WeekdayOf(date);
            var key = MeetingKey(meeting);
            return $"<li class=\"item mt{(openKeys != null && openKeys.Contains(key) ? " open" : "")}\" data-key='{Esc(key).Replace("'", "&#39;")}'>"
                + $"<div class=\"mt-bar\"><span>{day}</span><b>{Esc(from)}–{Esc(to)}</b><i></i><button class=\"mdel\" aria-label=\"删掉这份会议纪要\">✕</button></div>"
                + $"<div class=\"mt-in\"><p class=\"mt-title\">{Esc(title)}</p>"
                + (people.Count < 2 ? "" : $"<p class=\"mt-who\">参加：{Esc(string.Join("、", people))}</p>")
                + $"<p class=\"mt-sum\">{Esc(Str(meeting["summary"]))}</p>"
                + (body.Length == 0 ? "" : $"<div class=\"mt-meta\">{counts}<span>全文 <b>▸</b></span></div><div class=\"mt-body\">{body}</div>") + "</div></li>";
        }).ToList();
        var page = items.Count == 0 ? "<p class=\"none\">还没有会议纪要。录音里有会议时，会自动写好放在这里。</p>" : MeetingStyle + $"<ol class=\"list mt-list\">{string.Concat(items)}</ol>";
        return Page("MEETING", "会议纪要", items.Count, page, still);
    }

    public static string RecapBoard(JsonObject? recap, bool still)
    {
        var hours = TodayHours(recap); hours.Reverse();
        int done = 0;
        var items = hours.Select(hour =>
        {
            var from = Esc(Str(hour["from"]));
            var status = Str(hour["status"]);
            int minutes = hour["recorded_minutes"] is JsonValue mv && mv.TryGetValue<double>(out var m) ? (int)m : 0;
            var notes = Strings(hour["notes"]);
            var hh = from.Length >= 2 ? from[..2] : from;
            var tl = $"<div class=\"tl\"><b>{hh}</b><small>:00</small><i></i></div>";
            if (status == "pending") return $"<li class=\"item rq\">{tl}<span>SYNC · 整理中，下个整点后出总结</span></li>";
            if (status != "ok") return $"<li class=\"item rq\">{tl}<span>{(minutes > 0 ? "SILENT · 安静的一小时" : "NO REC · 没有录音")}</span><i></i></li>";
            done++;
            var density = hour["density"] is JsonValue ? Str(hour["density"]) : "适中";
            int level = density == "丰富" ? 3 : density == "适中" ? 2 : 1;
            var bars = string.Concat(Enumerable.Range(1, 3).Select(i => i <= level ? "<i class=\"on\"></i>" : "<i></i>"));
            var list = notes.Count == 0 ? "" : "<ul>" + string.Concat(notes.Select(n => $"<li>{Esc(n)}</li>")) + "</ul>";
            return $"<li class=\"item rc{(notes.Count == 0 ? "" : " can")}\">{tl}<div class=\"rc-head\"><span class=\"rc-code\">LOGGED · 已记录</span><span class=\"rc-min\">{minutes} MIN</span></div>"
                + $"<p class=\"rc-sum\">{Esc(Str(hour["summary"]))}</p>"
                + $"<div class=\"rc-meta\"><span class=\"rc-bars\">{bars}</span><span>信息{Esc(density)}</span>"
                + (notes.Count == 0 ? "" : $"<span class=\"rc-pts\">重点 {notes.Count:00} <b>▸</b></span>") + $"</div>{list}</li>";
        }).ToList();
        // 没有回顾时，录音回顾那边说了缺什么（recap.problem：没装转文字工具、没选 AI）就照它说。
        var none = Str(recap?["problem"]) is { Length: > 0 } problem ? problem : "今天还没有录音回顾。";
        var body = hours.Count == 0 ? $"<p class=\"none\">{Esc(none)}</p>" : RecapStyle + $"<ol class=\"list rc-list\">{string.Concat(items)}</ol>";
        return Page("RECAP", "今日回顾", done, body, still);
    }
}

// 待办的两个本机文件（照苹果版 S:1749~1819）：recap\todo-done.json 记打勾，recap\todo-manual.json 记自己加的。
static class TodoStore
{
    public sealed record Item(string Date, string What, string AddedAt);

    public static string DoneFile => Path.Combine(Paths.SupportDir, "recap", "todo-done.json");
    public static string ManualFile => Path.Combine(Paths.SupportDir, "recap", "todo-manual.json");

    public static string IsoNow() => DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static Dictionary<string, string> ReadDone()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(DoneFile))?["done"] is JsonObject done)
                return done.ToDictionary(p => p.Key, p => p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new FormatException());
        }
        catch { }
        return new();
    }

    public static List<Item> ReadManual()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(ManualFile))?["items"] is JsonArray items)
                return items.OfType<JsonObject>().Select(o => new Item((string?)o["date"] ?? "", (string?)o["what"] ?? "", (string?)o["added_at"] ?? "")).ToList();
        }
        catch { }
        return new();
    }

    // 苹果版 JSONSerialization 的 prettyPrinted + sortedKeys：两个空格缩进，“键 : 值”。
    public static string Pretty(JsonNode? node, int indent = 0)
    {
        var pad = new string(' ', indent);
        switch (node)
        {
            case JsonObject o:
                if (o.Count == 0) return "{\n\n" + pad + "}";
                return "{\n" + string.Join(",\n", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => pad + "  " + JsonSerializer.Serialize(p.Key, Relaxed2) + " : " + Pretty(p.Value, indent + 2))) + "\n" + pad + "}";
            case JsonArray a:
                if (a.Count == 0) return "[\n\n" + pad + "]";
                return "[\n" + string.Join(",\n", a.Select(x => pad + "  " + Pretty(x, indent + 2))) + "\n" + pad + "]";
            case null:
                return "null";
            default:
                return node.ToJsonString(Relaxed2);
        }
    }
    static readonly JsonSerializerOptions Relaxed2 = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // 打勾 / 取消勾。
    public static void Toggle(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        var done = ReadDone();
        if (!done.Remove(id)) done[id] = IsoNow();
        var obj = new JsonObject();
        foreach (var (k, v) in done) obj[k] = v;
        AtomicFile.Write(DoneFile, Pretty(new JsonObject { ["done"] = obj }));
    }

    // 自己加一条：去首尾空白、最多 200 个字；今天已经有一样的就不加。
    public static bool Add(string text)
    {
        var what = text.Trim();
        if (new StringInfo(what).LengthInTextElements > 200) what = new StringInfo(what).SubstringByTextElements(0, 200);   // 按看到的字截，不切断表情
        if (what.Length == 0) return false;
        var items = ReadManual();
        var date = Toronto.Day(DateTimeOffset.Now);
        if (items.Any(i => i.Date == date && i.What == what)) return false;
        items.Add(new Item(date, what, IsoNow()));
        var arr = new JsonArray();
        foreach (var i in items) arr.Add(new JsonObject { ["added_at"] = i.AddedAt, ["date"] = i.Date, ["what"] = i.What });
        AtomicFile.Write(ManualFile, Pretty(new JsonObject { ["items"] = arr }));
        return true;
    }

    // 推给工卡和完整工作台的：window.__todoDone（全部打勾记录）和 window.__todoManual（今天自己加的）。
    public static string Script()
    {
        var done = new JsonObject();
        foreach (var (k, v) in ReadDone()) done[k] = v;
        var today = Toronto.Day(DateTimeOffset.Now);
        var manual = new JsonArray();
        foreach (var i in ReadManual().Where(i => i.Date == today)) manual.Add(new JsonObject { ["date"] = today, ["what"] = i.What });
        return $"window.__todoDone = {done.ToJsonString()}; window.__todoManual = {manual.ToJsonString()};";
    }
}
