using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaskDeck;

// 随手记板（照苹果版 layoutMemo 和 memo* 一组函数）。
// 苹果版标题条是网页、其余是原生控件；Windows 版整块都用网页画，标题条用同一个 boardPage 外壳，文字、按钮、状态和苹果版一样：
//   edit（打字）/ unlock（输密码）/ setpw（设密码，输两遍）。
// 内容只在网页里改；程序负责存（明文或加密）和管密码。密码只在内存里，收起板子就清掉。
sealed class MemoController
{
    readonly Func<string, Task<string>> run;   // 在板子网页里执行脚本
    readonly Action lockChanged;              // 加 / 去密码后，工卡上 MEMO 格的小锁要变
    string? password;
    Memo.Doc loaded = new();                   // 最近一次读进来的内容（保留苹果版的 RTF）
    string mode = "loading";                   // 网页还没拿到内容前是 loading：这时收起、退出一律不存（免得存成空的）
    bool readFailed;                           // 明文文件在但读不了：不许存，免得把它覆盖成空的
    bool closed;
    public string InitialJson { get; }

    public MemoController(Func<string, Task<string>> run, Action lockChanged)
    {
        this.run = run; this.lockChanged = lockChanged;
        InitialJson = InitialState();
    }

    // 打开板子时：上锁了就先输密码，否则直接读明文。
    string InitialState()
    {
        password = null;
        if (Memo.Locked) { mode = "unlock"; loaded = new Memo.Doc(); return State("", null); }
        var doc = Memo.LoadPlain();
        if (doc == null)
        {
            readFailed = true; mode = "edit"; loaded = new Memo.Doc();
            return State("随手记文件现在读不了（可能被别的程序占着），这次改的不会保存。关掉板子过一会儿再打开。", loaded);
        }
        mode = "edit"; loaded = doc;
        return State("", loaded);
    }

    // current：-1 草稿；-2 保持网页里当前打开的那一条。
    string State(string hint, Memo.Doc? doc, int current = -1)
    {
        var o = new JsonObject { ["mode"] = mode, ["hasPassword"] = password != null, ["hint"] = hint, ["current"] = current };
        if (doc != null)
        {
            o["draft"] = new JsonObject { ["text"] = doc.Draft.Text, ["html"] = doc.Draft.Html };
            var notes = new JsonArray();
            foreach (var n in doc.Notes) notes.Add(new JsonObject { ["name"] = n.Name, ["text"] = n.Text, ["html"] = n.Html });
            o["notes"] = notes;
        }
        return o.ToJsonString();
    }

    Task Send(string state) => run($"window.__memoInit && window.__memoInit({state}); true");
    Task Hint(string text) => run($"window.__memoHint && window.__memoHint({JsonSerializer.Serialize(text)}); true");

    // 网页送来的内容换成 Doc；名字一样的条目带上读进来时的 RTF（文字没改才会写回）。
    Memo.Doc FromPage(JsonNode? node)
    {
        var doc = new Memo.Doc();
        if (node is not JsonObject o) return doc;
        doc.Draft = new Memo.Note { Text = Str(o["draft"]?["text"]), Html = StrOrNull(o["draft"]?["html"]), Rtf = loaded.Draft.Rtf, RtfText = loaded.Draft.RtfText };
        foreach (var item in (o["notes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(Memo.Limit))
        {
            var name = Str(item["name"]);
            var old = loaded.Notes.FirstOrDefault(n => n.Name == name);
            doc.Notes.Add(new Memo.Note { Name = name, Text = Str(item["text"]), Html = StrOrNull(item["html"]), Rtf = old?.Rtf, RtfText = old?.RtfText });
        }
        return doc;
    }
    static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static string? StrOrNull(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    // 存：有密码就加密；没密码存明文，但加密文件还在（已上锁）时绝不写明文。
    bool Save(Memo.Doc doc, string? pw)
    {
        if (readFailed) return false;
        if (pw != null) return Memo.SaveEncrypted(doc, pw);
        if (Memo.Locked) return false;
        return Memo.SavePlain(doc);
    }

    // 网页发来的消息：{memo:"save"|"unlock"|"setpw"|"cancelpw"|"addpw"|"lock"|"removepw", ...}。每条都先核对现在的状态，不对就不理。
    public async Task HandleAsync(JsonObject msg)
    {
        if (closed) return;
        var pw0 = password;
        switch ((string?)msg["memo"])
        {
            case "save":
                if (mode != "edit") return;
                if (!Save(FromPage(msg["doc"]), pw0)) await Hint("没保存成功，先别收起，把内容复制出来");
                return;
            case "unlock":
            {
                if (mode != "unlock") return;
                var pw = Str(msg["pw"]);
                var doc = Memo.LoadEncrypted(pw);
                if (doc == null) { await Send(State("密码不对，再试一次", null)); return; }
                password = pw; loaded = doc; mode = "edit";
                await Send(State("", doc));
                return;
            }
            case "addpw":
            {
                // 先把明文存好，再去设密码；设密码时取消就回到原来的内容。
                if (mode != "edit" || pw0 != null || readFailed) return;
                var doc = FromPage(msg["doc"]);
                if (!Memo.SavePlain(doc)) { await Hint("没保存成功，先别收起，把内容复制出来"); return; }
                loaded = doc; mode = "setpw";
                await Send(State("", null));
                return;
            }
            case "cancelpw":
                if (mode != "setpw") return;
                mode = "edit";
                await Send(State("", loaded));
                return;
            case "setpw":
            {
                if (mode != "setpw") return;
                var pw = Str(msg["pw"]);
                if (new System.Globalization.StringInfo(pw).LengthInTextElements < 4) { await Hint("密码至少 4 位"); return; }
                var problem = Memo.AddPassword(loaded, pw);
                if (problem == "failed") { await Hint("没加上密码，原来的内容没动"); return; }
                password = pw; mode = "edit";
                await Send(State(problem ?? "", loaded, -2));
                lockChanged();
                return;
            }
            case "lock":
            {
                if (mode != "edit" || pw0 == null) return;
                mode = "locking";   // 连点两下：第二下进来时已经不是 edit，不理
                var doc = FromPage(msg["doc"]);
                if (!Save(doc, pw0)) { mode = "edit"; await Hint("没保存成功，先别收起，把内容复制出来"); return; }
                password = null; loaded = new Memo.Doc(); mode = "unlock";
                await Send(State("", null));
                return;
            }
            case "removepw":
            {
                if (mode != "edit" || pw0 == null) return;
                var doc = FromPage(msg["doc"]);
                var problem = Memo.RemovePassword(doc);
                if (problem == "failed") { await Hint("没去掉密码，原来的内容没动"); return; }
                password = null; loaded = doc; mode = "edit";
                await Send(State(problem ?? "", doc, -2));
                lockChanged();
                return;
            }
        }
    }

    // 收起板子、退出程序时：打字状态先存一次，再把内存里的内容和密码都清掉。只做一次。
    // 返回 false 是没存上（这时不要收起，内容还在板子里）。
    public async Task<bool> CloseAsync()
    {
        if (closed) return true;
        var pw = password; var m = mode;   // 先记下：等网页的时候别处可能改了它们
        bool ok = true;
        if (m == "edit" && !readFailed)
        {
            try
            {
                var collect = run("window.__memoCollect ? JSON.stringify(window.__memoCollect() || null) : 'null'");
                var done = await Task.WhenAny(collect, Task.Delay(3000));
                if (done == collect)
                {
                    var text = JsonSerializer.Deserialize<string>(collect.Result) ?? "null";
                    // null：网页还没拿到内容，或者打开以后什么都没改。都不用存。
                    if (text != "null" && JsonNode.Parse(text) is JsonObject node) ok = Save(FromPage(node), pw);
                }
            }
            catch { ok = false; }
        }
        if (!ok) return false;
        closed = true;
        password = null; loaded = new Memo.Doc(); mode = "closed";
        return true;
    }
    public string Mode => mode;

    // 板子的网页：boardPage 外壳 + 随手记的界面。scale 是工卡放大倍数（板子固定 370 点高）。
    public static string Html() => BoardHtml.Page("MEMO", "<span id=\"mt\">随手记</span><span id=\"mb\" class=\"mbtns\"></span>", -1, Body + SoftStyle());

    // 苹果风、Loopy 皮肤下随手记板跟着换颜色（照苹果版 memoOrange / memoInk / memoPaper / memoBack 那一组和 memoSoft 的几处圆角）：
    // 强调色换成蓝或粉、纸是白的、按钮和签带圆角、实心按钮上是白字。EVA 皮肤返回空，样子不变。
    static string SoftStyle()
    {
        if (!BoardHtml.Soft) return "";
        bool loopy = BoardHtml.Design.Skin == "loopy";
        string acc = loopy ? "#e0356f" : "#007aff", ink = loopy ? "#6b2140" : "#1d1d1f", back = loopy ? "#ffe3ed" : "#ededf2";
        string dim = loopy ? "rgba(224,53,111,.45)" : "rgba(0,122,255,.4)", faint = loopy ? "rgba(107,33,64,.4)" : "rgba(29,29,31,.35)";
        return $$"""
        <style>
        #c{box-sizing:border-box}
        .board,.head{background:{{back}}!important}
        .mbtns button,.row button,.pw button{font-family:var(--font)!important;letter-spacing:0!important;border:2px solid {{acc}}!important;background:{{back}}!important;color:{{acc}}!important;border-radius:12px!important}
        .mbtns button.solid,.row button.solid,.pw button.solid{background:{{acc}}!important;color:#fff!important}
        .tab{clip-path:none!important;border-radius:12px 0 0 12px!important;background:{{dim}}!important}
        .tab span{clip-path:none!important;border-radius:10px 0 0 10px!important;background:{{back}}!important;color:{{acc}}!important;opacity:.75;font-family:var(--font)!important}
        .tab.on{background:{{acc}}!important}
        .tab.on span{background:#fff!important;color:{{ink}}!important;opacity:1;box-shadow:inset 4px 0 0 {{acc}}!important}
        .paper{background:#fff!important;border:2px solid {{dim}}!important;border-radius:12px!important;color:{{ink}}!important;font-family:var(--font)!important}
        .paper:empty::before{color:{{faint}}!important}
        .row input,.pw input{background:#fff!important;border:2px solid {{acc}}!important;color:{{ink}}!important;border-radius:12px!important;font-family:var(--font)!important}
        .pw p{color:{{ink}}!important}
        .row .hint,.pw .hint{color:#d70015!important}
        </style>
        """;
    }

    const string Body = """
<style>
.board{overflow:hidden}
#c{height:100%;display:flex;flex-direction:column}
.head{flex:none}
.mbtns{margin-left:auto;display:flex;gap:8px}
.mbtns button{font:700 18px "DIN Condensed","Avenir Next Condensed","Microsoft YaHei",sans-serif;letter-spacing:.08em;padding:3px 10px;border:2px solid #ff7a1a;background:#000;color:#ff7a1a;cursor:pointer}
.mbtns button.solid{background:#ff7a1a;color:#000}
.m-edit{flex:1;display:flex;min-height:0;padding:12px 12px 26px 0}
/* 照苹果版 MemoTab：文件夹签，左边两个角切掉、右边贴着纸。选中的和纸同色、右边没有框线（和纸连成一片）、左边一道橙色亮条、字亮；
   没选中的更暗、往里缩一点、字是半透明橙色。外层是框线颜色，里层是签面，两层用同一个切角形状。 */
.tabs{flex:none;width:116px;display:flex;flex-direction:column;gap:6px;padding-top:12px;overflow-y:auto;overflow-x:hidden;margin-right:-2px;position:relative;z-index:1;scrollbar-width:none}
.tab{flex:none;height:44px;margin-left:8px;padding:2px;box-sizing:border-box;background:rgba(255,122,26,.45);cursor:pointer;clip-path:polygon(10px 0,100% 0,100% 100%,10px 100%,0 calc(100% - 10px),0 10px)}
.tab span{display:block;height:100%;box-sizing:border-box;padding:0 6px 0 10px;background:#080505;color:rgba(255,122,26,.6);font-weight:700;font-size:20px;line-height:40px;text-align:center;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;clip-path:polygon(9px 0,100% 0,100% 100%,9px 100%,0 calc(100% - 9px),0 9px)}
.tab.on{margin-left:0;padding-right:0;background:#ff7a1a}
.tab.on span{background:#121010;color:#f4efe6;box-shadow:inset 4px 0 0 #ff7a1a}
.paperbox{flex:1;display:flex;flex-direction:column;min-width:0}
.paper{flex:1;overflow-y:auto;background:#121010;border:2px solid rgba(255,122,26,.55);padding:10px 12px;font-size:24px;line-height:1.5;color:#f4efe6;outline:none;white-space:pre-wrap;word-break:break-word}
.paper:empty::before{content:"直接打字，停手 1.5 秒自动保存";color:rgba(244,239,230,.35)}
.row{flex:none;display:flex;align-items:center;gap:10px;margin-top:10px;min-height:40px}
.row .hint{flex:1;color:#ff4040;font-size:18px}
.row button,.pw button{font:700 18px "Microsoft YaHei",sans-serif;padding:6px 14px;border:2px solid #ff7a1a;background:#000;color:#ff7a1a;cursor:pointer}
.row button.solid,.pw button.solid{background:#ff7a1a;color:#000}
.row input,.pw input{flex:1;height:40px;box-sizing:border-box;padding:0 10px;background:#050505;border:2px solid #ff7a1a;color:#f4efe6;font:20px "Microsoft YaHei",sans-serif;outline:none;min-width:0}
.pw{flex:1;display:flex;flex-direction:column;gap:12px;padding:24px 22px}
.pw p{margin:0 0 6px;font-size:20px;line-height:1.5;color:rgba(244,239,230,.85)}
.pw .hint{color:#ff4040;font-size:18px;min-height:24px}
.pw .btns{display:flex;gap:10px}
[hidden]{display:none!important}
</style>
<div class="m-edit" id="ed" hidden>
  <div class="tabs" id="tabs"></div>
  <div class="paperbox">
    <div class="paper" id="paper" contenteditable="true" spellcheck="false"></div>
    <div class="row" id="row1"><span class="hint" id="hint"></span><button id="act"></button></div>
    <div class="row" id="row2" hidden><input id="nm" maxlength="40" autocomplete="off" placeholder="给这条随手记取个名字，按回车保存"><button class="solid" id="nmok">保存</button><button id="nmno">取消</button></div>
  </div>
</div>
<div class="pw" id="un" hidden>
  <p>随手记已上锁。输入密码，按回车打开。</p>
  <input type="password" id="unpw" placeholder="密码" autocomplete="off">
  <div class="btns"><button class="solid" id="unok">解锁</button></div>
  <div class="hint" id="unhint"></div>
</div>
<div class="pw" id="sp" hidden>
  <p>给随手记设一个密码，输两遍。以后打开要输它；忘了就再也打不开，没有找回办法。</p>
  <input type="password" id="sp1" placeholder="密码（至少 4 位）" autocomplete="new-password">
  <input type="password" id="sp2" placeholder="再输一遍" autocomplete="new-password">
  <div class="btns"><button class="solid" id="spok">设好了</button><button id="spno">取消</button></div>
  <div class="hint" id="sphint"></div>
</div>
<script>
(function(){
  var $=function(id){return document.getElementById(id)};
  var post=function(m){try{webkit.messageHandlers.todo.postMessage(m)}catch(e){}};
  // inited：拿到程序给的内容以前，收起时一律不存；dirty：打开以后改过才存。
  var S={mode:'loading',inited:false,dirty:false,hasPassword:false,draft:{text:'',html:null},notes:[],current:-1,naming:false};
  var timer=null;
  // 只留粗体和换行，别的标签拆掉（内容来自自己的文件，这里再保险一次）。
  function clean(html){
    var t=document.createElement('template');t.innerHTML=html||'';
    function walk(n){var out='';n.childNodes.forEach(function(c){
      if(c.nodeType===3){out+=c.textContent.replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');return}
      if(c.nodeType!==1)return;var tag=c.tagName;
      if(tag==='BR'){out+='<br>';return}
      var inner=walk(c);
      if(tag==='B'||tag==='STRONG')out+='<b>'+inner+'</b>';
      else if(tag==='DIV'||tag==='P')out+='<div>'+inner+'</div>';
      else out+=inner;});return out}
    return walk(t.content);
  }
  function textOf(html){var d=document.createElement('div');d.style.cssText='position:absolute;left:-9999px;white-space:pre-wrap';d.innerHTML=html;document.body.appendChild(d);var t=d.innerText;d.remove();return norm(t)}
  function norm(t){return (t||'').replace(/\r\n?/g,'\n').replace(/\n$/,'')}
  function cur(){return S.current<0?S.draft:S.notes[S.current]}
  function load(){
    var n=cur()||S.draft,p=$('paper');
    var h=n.html?clean(n.html):null;
    if(h!==null&&textOf(h)===norm(n.text))p.innerHTML=h; else p.innerText=n.text||'';
  }
  function collect(){
    if(S.mode!=='edit')return;var n=cur();if(!n)return;var p=$('paper');
    n.text=norm(p.innerText);n.html=/<b>|<strong>/i.test(p.innerHTML)?clean(p.innerHTML):null;
  }
  function doc(){collect();return {draft:S.draft,notes:S.notes}}
  function save(){clearTimeout(timer);timer=null;post({memo:'save',doc:doc()})}
  function hint(t){$('hint').textContent=t||'';$('unhint').textContent=t||'';$('sphint').textContent=t||''}
  window.__memoHint=hint;
  window.__memoCollect=function(){clearTimeout(timer);timer=null;return (S.inited&&S.mode==='edit'&&S.dirty)?doc():null};
  function headButtons(){
    var b=$('mb');b.innerHTML='';
    function add(label,solid,fn){var x=document.createElement('button');x.textContent=label;if(solid)x.className='solid';x.onclick=fn;b.appendChild(x)}
    if(S.mode!=='edit')return;
    if(S.hasPassword){add('上锁',true,function(){clearTimeout(timer);post({memo:'lock',doc:doc()})});add('去掉密码',false,function(){clearTimeout(timer);post({memo:'removepw',doc:doc()})})}
    else add('加密码',false,function(){clearTimeout(timer);post({memo:'addpw',doc:doc()})});
  }
  function render(){
    $('ed').hidden=S.mode!=='edit';$('un').hidden=S.mode!=='unlock';$('sp').hidden=S.mode!=='setpw';
    $('mt').textContent=S.mode==='unlock'?'随手记 · 已上锁':S.mode==='setpw'?'随手记 · 设密码':(S.current>=0&&S.notes[S.current]?S.notes[S.current].name:'随手记');
    headButtons();
    if(S.mode==='unlock'){$('unpw').value='';setTimeout(function(){$('unpw').focus()},60);return}
    if(S.mode==='setpw'){$('sp1').value='';$('sp2').value='';setTimeout(function(){$('sp1').focus()},60);return}
    var tabs=$('tabs');tabs.innerHTML='';
    var names=['草稿'].concat(S.notes.map(function(n){return n.name}));
    names.forEach(function(name,i){var t=document.createElement('div');t.className='tab'+(i-1===S.current?' on':'');var sp=document.createElement('span');sp.textContent=name;t.appendChild(sp);t.title=name;
      t.onclick=function(){if(i-1===S.current)return;save();S.current=i-1;S.naming=false;render()};tabs.appendChild(t)});
    $('row1').hidden=S.naming;$('row2').hidden=!S.naming;
    $('act').textContent=S.current<0?'保存':'删除这条';
    load();
    setTimeout(function(){(S.naming?$('nm'):$('paper')).focus()},60);
  }
  window.__memoInit=function(st){
    S.inited=true;S.mode=st.mode;S.hasPassword=!!st.hasPassword;S.naming=false;
    // 解锁、设好密码以后马上清掉输入框里的密码。
    ['unpw','sp1','sp2'].forEach(function(id){$(id).value=''});
    var keep=st.current===-2?S.current:null;
    if(st.draft){S.draft={text:st.draft.text||'',html:st.draft.html||null};S.notes=(st.notes||[]).map(function(n){return {name:n.name||'',text:n.text||'',html:n.html||null}});S.current=keep!==null?Math.min(keep,S.notes.length-1):(st.current==null?-1:st.current)}
    else if(S.mode!=='edit'){S.draft={text:'',html:null};S.notes=[];S.current=-1}
    render();hint(st.hint||'');
  };
  $('paper').addEventListener('input',function(){S.dirty=true;hint('');clearTimeout(timer);timer=setTimeout(save,1500)});
  // 拖进来的东西也只要纯文字（不插图片、不去拉网上的图）。
  $('paper').addEventListener('drop',function(e){e.preventDefault();var t=e.dataTransfer&&e.dataTransfer.getData('text/plain');if(t)document.execCommand('insertText',false,t)});
  // 粘贴一律按纯文字。
  $('paper').addEventListener('paste',function(e){e.preventDefault();var t=(e.clipboardData||window.clipboardData).getData('text/plain');document.execCommand('insertText',false,t)});
  $('act').onclick=function(){
    if(S.current<0){
      collect();
      if(!S.draft.text.trim()){hint('草稿是空的，先写点东西再保存');return}
      if(S.notes.length>=9){hint('最多 9 条，先打开一条点“删除这条”');return}
      S.dirty=true;save();S.naming=true;$('nm').value='';render();
    }else{S.dirty=true;S.notes.splice(S.current,1);S.current=-1;render();save()}
  };
  function confirmName(){
    collect();var name=$('nm').value.trim();if(!name)return;S.dirty=true;
    name=Array.from(name).slice(0,20).join('');
    S.notes.push({name:name,text:S.draft.text,html:S.draft.html});
    S.draft={text:'',html:null};S.current=S.notes.length-1;S.naming=false;render();save();
  }
  $('nmok').onclick=confirmName;
  $('nm').addEventListener('keydown',function(e){if(e.key==='Enter'&&!e.isComposing){e.preventDefault();confirmName()}else if(e.key==='Escape'){collect();S.naming=false;render()}});
  $('nmno').onclick=function(){collect();S.naming=false;render()};
  function unlock(){post({memo:'unlock',pw:$('unpw').value})}
  $('unok').onclick=unlock;
  $('unpw').addEventListener('keydown',function(e){if(e.key==='Enter'&&!e.isComposing)unlock()});
  function setpw(){var a=$('sp1').value,b=$('sp2').value;
    if(Array.from(a).length<4){hint('密码至少 4 位');return}
    if(a!==b){$('sp2').value='';hint('两次输入的不一样');$('sp2').focus();return}
    post({memo:'setpw',pw:a})}
  $('spok').onclick=setpw;
  $('sp1').addEventListener('keydown',function(e){if(e.key==='Enter'&&!e.isComposing){e.preventDefault();$('sp2').focus()}});
  $('sp2').addEventListener('keydown',function(e){if(e.key==='Enter'&&!e.isComposing)setpw()});
  $('spno').onclick=function(){post({memo:'cancelpw'})};
})();
</script>
""";
}
