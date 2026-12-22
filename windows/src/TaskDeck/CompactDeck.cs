namespace TaskDeck;

sealed partial class DeckForm
{
    const double CompactHeight = 42;
    bool compact, collapsePending, sourceUnavailable;

    // 伸出板的载入和保存都是异步的。动画途中点收起，等它忙完再按原流程关闭板子。
    void FinishBoardChange()
    {
        boardBusy = false;
        if (!collapsePending || IsDisposed) return;
        collapsePending = false;
        _ = CollapseAsync();
    }

    async Task CollapseAsync()
    {
        if (compact || IsDisposed) return;
        if (boardBusy) { collapsePending = true; return; }
        if (board is { IsDisposed: false, Kind: "todo" } todo)
        {
            // 未按回车的待办还在输入框里。收起时暂时藏好，展开后还给用户继续输入。
            todo.Hide();
        }
        else if (board is { IsDisposed: false } open)
        {
            await ToggleBoardAsync(open.Kind);
            if (IsDisposed || board != null || boardBusy) return; // 随手记保存失败就留在原处
        }
        SetCompact(true);
    }

    void SetCompact(bool value)
    {
        if (compact == value) return;
        if (bounceTimer.Enabled) { bounceTimer.Stop(); Location = bounceOrigin; }
        compact = value;
        if (compact) pin.Hide();
        // 窄条可以被拖到屏幕底部。展开时尽量把整张卡留在同一块屏幕的工作区内。
        var area = Screen.FromControl(this).WorkingArea;
        ApplyGeometry(false);
        var clamped = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
                                Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        if (clamped != Location) { Location = clamped; SavePosition(); }
        ApplyBackdrop(false);
        if (!compact && design.Slot.Count >= 3) pin.Show(this);
        if (!compact && board is { IsDisposed: false, Kind: "todo", Visible: false } todo)
        {
            PlaceBoard();
            todo.Show(this);
            AfterPush(true);  // 补上收起期间的变动。输入框里有草稿时仍保留原面板。
        }
    }

    Region CompactRegion(float s)
    {
        double w = design.Width, h = CompactHeight;
        using var path = DeckDesign.PathOf(design.Layer == "soft"
            ? [[0, 0, 21], [w, 0, 21], [w, h, 21], [0, h, 21]]
            : [[0, 8], [8, 0], [w, 0], [w, h - 8], [w - 8, h], [0, h]], s);
        return new Region(path);
    }

    // 只注入 Windows 桌面卡。窗口缩到一行（84 个网页像素）时用窄条遮住原卡，
    // 网页不重新加载，状态和录音都读原卡正在使用的标记，不另启计时器。
    const string CompactScript = """
    (function () {
      const hero = document.getElementById('hero'), rail = document.querySelector('.rail-bottom');
      const soft = document.querySelector('#soft .s-rec');
      const style = document.createElement('style');
      style.textContent = `
        #td-compact, #td-collapse {
          --ink:#183952; --accent:#0666ca; --wash:#dcebff; --paper:#f5f9ff;
          --rec:#dc3342; --good:#118246; --corner:60px;
          color:var(--ink); font:600 26px/1 "Microsoft YaHei UI",sans-serif;
          letter-spacing:0; box-sizing:border-box; user-select:none;
        }
        html[data-skin=loopy] :is(#td-compact,#td-collapse) {
          --ink:#722045; --accent:#b72057; --wash:#ffdce9; --paper:#fff1f6; --rec:#d7205d;
        }
        html:not([data-skin]) :is(#td-compact,#td-collapse) {
          --ink:#fff1e3; --accent:#ff913e; --wash:#452b19; --paper:#15161a;
          --rec:#ff6357; --good:#48ed91; --corner:5px;
        }
        #td-collapse, #td-compact button {
          all:unset; box-sizing:border-box; cursor:pointer; display:inline-flex; flex:none;
          align-items:center; justify-content:center; white-space:nowrap;
          font:700 23px/1 "Microsoft YaHei UI",sans-serif; letter-spacing:0;
          height:48px; padding:0 16px; gap:10px; border-radius:var(--corner);
          background:var(--wash); color:var(--accent);
        }
        #td-collapse::before, #td-expand::before {
          content:""; width:12px; height:12px; border:solid currentColor; border-width:4px 4px 0 0;
          transform:translateY(4px) rotate(-45deg);
        }
        #td-expand::before { transform:translateY(-4px) rotate(135deg); }
        #td-collapse:hover, #td-compact button:hover { filter:brightness(.94); }
        #td-collapse:active, #td-compact button:active { transform:scale(.96); }
        #soft .s-rec { gap:10px; padding-right:12px; }
        #soft .s-rec[data-rec] .s-link { display:none; }
        #soft .s-rec[data-rec] #td-collapse { margin-left:auto; }
        #soft .s-rec[data-rec] .deck-rec { gap:8px; }
        #soft .s-rec[data-rec] .deck-recap { padding-inline:10px; }
        body > #td-collapse {
          position:fixed; z-index:2147483646; top:16px; left:220px; height:54px;
          border:2px solid var(--accent); background:#1a1613;
        }
        #td-compact {
          display:none; position:fixed; inset:0; z-index:2147483647; align-items:center;
          gap:12px; padding:0 16px 0 30px; background:var(--paper);
          box-shadow:inset 0 0 0 3px #ffffffb0; border-radius:var(--corner);
        }
        html:not([data-skin]) #td-compact { border-radius:0; box-shadow:inset 0 0 0 3px #fb8025; }
        #td-compact button { height:58px; font-size:25px; padding:0 21px; }
        #td-compact #td-compact-rec { color:var(--ink); background:#8194aa23; min-width:165px; }
        #td-compact-rec::before { content:""; width:24px; height:24px; background:var(--rec); border-radius:50%; }
        #td-compact-rec[aria-pressed=true]::before { border-radius:4px; width:21px; height:21px; }
        #td-compact #td-compact-rec[aria-pressed=true] { background:var(--rec); color:var(--paper); }
        #td-compact-rec[aria-pressed=true]::before { background:currentColor; }
        #td-health { display:flex; align-items:center; gap:14px; flex:1; font-size:29px; font-weight:700; }
        #td-health::before { content:""; width:20px; height:20px; border-radius:50%; background:#9299a6; }
        #td-health[data-tone=ok]::before { background:var(--good); }
        #td-health[data-tone=warn]::before { background:#ec9608; }
        #td-health[data-tone=bad]::before { background:var(--rec); }
        #td-health[data-tone=bad] { color:var(--rec); }
        @media (max-height:120px) {
          body > :not(#td-compact) { visibility:hidden !important; }
          #td-compact { display:flex; }
        }
      `;
      document.head.appendChild(style);
      const fold = document.createElement('button');
      fold.id = 'td-collapse'; fold.textContent = '收起'; fold.title = '收起工卡';
      (soft || document.body).appendChild(fold);
      const bar = document.createElement('div');
      bar.id = 'td-compact';
      bar.innerHTML = '<span id="td-health"></span><button id="td-compact-rec"></button><button id="td-expand" title="展开工卡">展开</button>';
      document.body.appendChild(bar);
      const health = bar.firstChild, rec = bar.querySelector('#td-compact-rec');
      let missing = false, grace;
      window.__compactSource = function (available) {
        // 换文件时短暂的写入空档不报错，连续读不到才提示。
        if (available) { clearTimeout(grace); grace = null; missing = false; sync(); }
        else if (!grace) grace = setTimeout(() => { missing = true; sync(); }, 2000);
      };
      function sync() {
        const tone = missing ? 'bad' : hero.getAttribute('data-tone') || '';
        health.dataset.tone = tone;
        health.textContent = !tone ? '…' : tone === 'ok' ? '正常' : '有问题';
        health.title = missing ? '暂时读不到任务状态文件' : (document.getElementById('tc-small')?.textContent || '');
        const on = rail.hasAttribute('data-rec');
        rec.setAttribute('aria-pressed', String(on));
        rec.textContent = on ? '停止录音' : '录音';
        rec.title = on ? '正在录音，点击停止' : '开始录音';
      }
      const observer = new MutationObserver(sync);
      observer.observe(hero, {attributeFilter:['data-tone']});
      observer.observe(rail, {attributeFilter:['data-rec']});
      sync();
    })();
    """;
}
