// TaskDeck 工卡的网页层脚本（程序启动时注入到 workbench.html 里）。
//
// 分工：
//   deck-design.json  决定“长什么样”：外轮廓、挂孔、屏幕的位置和形状、底部四格的位置、外壳上的线条装饰。
//   这个文件           决定“不管外形怎么变都一样”的事：主卡的内容怎么排进屏幕、蜂巢怎么缩放、修理小条、密码本入口。
//   main.swift        用同一份 deck-design.json 裁窗口、垫毛玻璃、处理挂孔的点击。
//
// 坐标约定：设计文件里的数字都是“点”（工卡宽 280 点，原点在左上角）。网页里 1 点 = 2 个 CSS 像素（窗口把网页缩成一半显示）。
// 多边形写成 [[x, y, r], ...]：按顺时针列出顶点，r 是这个顶点的圆角半径，0 就是尖角。main.swift 里的 Geometry.path 用的是同一套算法。
(function () {
  var D = window.DECK_DESIGN || {};
  var W = D.width || 280, H = D.height || 486, K = 2;
  var errors = [];
  window.__deckErrors = errors;

  function fmt(value) { return String(Math.round(value * 100) / 100); }

  // 圆角多边形 → SVG 路径。scale 是放大倍数，(ox, oy) 是要减掉的原点（用来换算成某个盒子内部的坐标）。
  function polyPath(points, scale, ox, oy) {
    var n = points ? points.length : 0;
    if (n < 3) return '';
    function at(index) {
      var p = points[(index + n) % n];
      return { x: (p[0] - (ox || 0)) * scale, y: (p[1] - (oy || 0)) * scale, r: (p[2] || 0) * scale };
    }
    var corners = [];
    for (var i = 0; i < n; i += 1) {
      var p = at(i), a = at(i - 1), b = at(i + 1);
      var v1x = a.x - p.x, v1y = a.y - p.y, v2x = b.x - p.x, v2y = b.y - p.y;
      var l1 = Math.sqrt(v1x * v1x + v1y * v1y), l2 = Math.sqrt(v2x * v2x + v2y * v2y);
      var sharp = { ix: p.x, iy: p.y, ox: p.x, oy: p.y, r: 0, sweep: 0 };
      if (l1 < 1e-6 || l2 < 1e-6 || p.r <= 0.01) { corners.push(sharp); continue; }
      v1x /= l1; v1y /= l1; v2x /= l2; v2y /= l2;
      var angle = Math.acos(Math.max(-1, Math.min(1, v1x * v2x + v1y * v2y)));
      if (angle < 0.02 || angle > Math.PI - 0.02) { corners.push(sharp); continue; }
      var r = p.r, t = r / Math.tan(angle / 2), limit = Math.min(l1, l2) / 2;
      if (t > limit) { t = limit; r = t * Math.tan(angle / 2); }
      var cross = (-v1x) * v2y - (-v1y) * v2x;
      corners.push({ ix: p.x + v1x * t, iy: p.y + v1y * t, ox: p.x + v2x * t, oy: p.y + v2y * t, r: r, sweep: cross > 0 ? 1 : 0 });
    }
    var d = 'M' + fmt(corners[0].ix) + ',' + fmt(corners[0].iy);
    corners.forEach(function (c, index) {
      if (index > 0) d += ' L' + fmt(c.ix) + ',' + fmt(c.iy);
      if (c.r > 0) d += ' A' + fmt(c.r) + ',' + fmt(c.r) + ' 0 0 ' + c.sweep + ' ' + fmt(c.ox) + ',' + fmt(c.oy);
    });
    return d + ' Z';
  }

  function bounds(points) {
    var xs = points.map(function (p) { return p[0]; }), ys = points.map(function (p) { return p[1]; });
    var x = Math.min.apply(null, xs), y = Math.min.apply(null, ys);
    return { x: x, y: y, w: Math.max.apply(null, xs) - x, h: Math.max.apply(null, ys) - y };
  }

  var outline = D.outline && D.outline.length > 2 ? D.outline : [[0, 0, 24], [W, 0, 24], [W, H, 24], [0, H, 24]];
  var slot = D.slot && D.slot.length > 2 ? D.slot : [];
  var screen = D.screen && D.screen.points && D.screen.points.length > 2 ? D.screen.points : [[6, 6, 18], [W - 6, 6, 18], [W - 6, H - 64, 18], [6, H - 64, 18]];
  var pad = (D.screen && D.screen.pad) || [14, 22, 14, 22];
  var cells = D.cells || { x: 12, y: H - 58, w: W - 24, h: 50 };
  var footer = D.footer || null;
  var named = D.paths || {};
  var shellStyle = D.shell || {};
  var SB = bounds(screen);

  function px(value) { return fmt(value * K) + 'px'; }
  function box(rect) { return 'left: ' + px(rect.x) + ' !important; top: ' + px(rect.y) + ' !important; right: auto !important; bottom: auto !important; width: ' + px(rect.w) + ' !important; height: ' + px(rect.h) + ' !important;'; }

  var outlineCss = polyPath(outline, K, 0, 0);          // 整张卡的轮廓，CSS 像素
  var screenLocal = polyPath(screen, K, SB.x, SB.y);    // 屏幕的轮廓，相对屏幕自己左上角，CSS 像素

  var defaultTint = 'url("data:image/svg+xml,%3Csvg xmlns=%27http://www.w3.org/2000/svg%27 width=%27200%27 height=%27200%27%3E%3Cfilter id=%27n%27%3E%3CfeTurbulence type=%27fractalNoise%27 baseFrequency=%271.4%27 numOctaves=%272%27 seed=%273%27/%3E%3CfeColorMatrix values=%270 0 0 0 1  0 0 0 0 1  0 0 0 0 1  0 0 0 0.10 0%27/%3E%3C/filter%3E%3Crect width=%27200%27 height=%27200%27 filter=%27url(%23n)%27/%3E%3C/svg%3E"), '
    + 'radial-gradient(120% 60% at 0% 0%, rgba(255,255,255,0.20) 0%, rgba(255,255,255,0) 60%), linear-gradient(180deg, rgba(26,24,30,0.34) 0%, rgba(14,13,18,0.46) 100%)';

  var css = [
    // —— 把网页的其余部分收起来，只留主卡，并让主卡铺满整个窗口 ——
    ':root { color-scheme: light !important; }',
    'html, body { background: transparent !important; animation: none !important; overflow: hidden !important; height: 100% !important; min-height: 0 !important; margin: 0 !important; padding: 0 !important; }',
    'body::before, body::after { display: none !important; }',
    'header.masthead, #banner, #stale, .block, footer { display: none !important; }',
    '.page { padding: 0 !important; margin: 0 !important; max-width: none !important; height: 100% !important; display: block !important; }',
    '.hero { margin: 0 !important; padding: 0 !important; height: 100% !important; position: relative !important; display: block !important; border: 0 !important; background: none !important; }',
    '.hero::before, .hero::after { display: none !important; }',
    '.frame { height: 100% !important; padding: 0 !important; background: none !important; clip-path: none !important; border: 0 !important; position: static !important; }',
    '.hero-in { height: 100% !important; padding: 0 !important; background: none !important; clip-path: none !important; box-shadow: none !important; position: static !important; display: block !important; }',
    '.hero-in::before, .hero-in::after { display: none !important; }',
    '.bolt, .badge-code, #tc-en, #tc-line, #badge-since { display: none !important; }',
    // 网页上主卡出现时有一下“往上顶 14 像素”的入场动画；工卡不需要，而且窗口不在前台时动画会卡在第一帧，整张卡就歪着。
    '.hero.rise:not([data-tone="bad"]) { animation: none !important; }',

    // —— 外壳：半透明的烟色塑料（下面是系统毛玻璃），按整张卡的轮廓裁出来；线条装饰画在两层 SVG 里 ——
    '#deck-tint { position: absolute; inset: 0; z-index: 0; pointer-events: none; clip-path: path("' + outlineCss + '"); background: ' + (shellStyle.tint || defaultTint) + '; }',
    '#deck-shell, #deck-top { position: absolute; left: 0; top: 0; width: 100%; height: 100%; overflow: visible; pointer-events: none; }',
    '#deck-shell { z-index: 1; }',
    '#deck-top { z-index: 6; }',

    // —— 屏幕：不透明的黑色屏幕嵌在壳里，头像、名字、状态、蜂巢都在屏幕上 ——
    '.plate { display: block !important; position: absolute !important; ' + box(SB) + ' z-index: 2; overflow: hidden; clip-path: path("' + screenLocal + '"); background: linear-gradient(180deg, #0c0c0d 0%, #050505 100%); }',
    '.plate-lines path { stroke: rgba(255,255,255,0.30) !important; }',
    // 屏幕里的背景图案（刻线、齿轮一样的检修口、编号、小标记）调暗。
    '.plate-lines { opacity: 0.42; }',
    '.plate .hatch { opacity: 0.28; }',
    '.plate .decal, .plate .leader { opacity: 0.38; }',
    '.plate .screw, .plate .decal-serial, .plate .decal-blocks, .plate .decal-caution { display: none !important; }',
    '.scan-clip { ' + box(SB) + ' z-index: 2; clip-path: path("' + screenLocal + '"); }',
    '.hero-body { position: absolute !important; ' + box(SB) + ' box-sizing: border-box; padding: ' + pad.map(function (v) { return v + 'px'; }).join(' ') + ' !important; display: flex !important; flex-direction: column; gap: 14px !important; z-index: 3; }',
    '.hero-body > * { position: relative; z-index: 1; }',
    '.badge-name, .tc-big, .badge-line, .badge-role, .readout-label { text-shadow: 0 1px 6px rgba(0,0,0,0.75); }',

    // —— 屏幕最上面一条：同步率（标签、两条曲线、百分比、刷新倒计时）。曲线由 workbench.html 自己画 ——
    '.rail-top { display: flex !important; position: relative !important; flex: none; height: 40px !important; align-items: center !important; gap: 8px; padding: 0 !important; background: none !important; border-bottom: 2px solid var(--frame) !important; }',
    '.rail-top .rail-tag { padding: 0 16px 0 12px !important; align-self: stretch; font-size: 19px !important; letter-spacing: 0.08em !important; }',
    '.dr-canvas { flex: 1 1 0; min-width: 0; height: 100%; display: block; }',
    '.dr-rate { flex: none; font-family: var(--cond); font-weight: 700; font-size: 25px; line-height: 1; color: var(--green); font-variant-numeric: tabular-nums; letter-spacing: 0; }',
    '.dr-count { flex: none; font-family: var(--cond); font-weight: 700; font-size: 19px; letter-spacing: 0.04em; color: var(--frame); white-space: nowrap; }',
    '.dr-count i { font-style: normal; color: var(--fg); font-variant-numeric: tabular-nums; }',
    '.dr-en, .dr-long, .rail-top .rail-lamp { display: none !important; }',
    '.dr-short { display: inline !important; }',

    // —— 头像在左；右边一列：抬头、名字、在线状态、细线、橙色警示条“全部自动化任务”、正常/异常大字 ——
    '.badge { display: flex !important; flex-direction: column; align-items: center; row-gap: 12px; flex: none; padding: 0 0 14px !important; border-bottom-color: rgba(255,122,26,0.35) !important; }',
    '.badge-photo { width: 196px !important; height: 244px !important; flex: none; }',
    '.deck-id { display: flex; align-items: stretch; justify-content: flex-start; gap: 22px; width: 100%; }',
    '.deck-right { flex: 1 1 0; min-width: 0; display: flex; flex-direction: column; justify-content: space-between; align-items: flex-start; }',
    '.deck-right .badge-info { align-items: flex-start !important; text-align: left !important; width: 100%; gap: 4px !important; padding-bottom: 8px; border-bottom: 1px dashed rgba(255,122,26,0.4); }',
    '.deck-right .badge-line { justify-content: flex-start !important; }',
    '.badge-role { font-size: 18px !important; }',
    '.badge-name { font-size: 48px !important; }',
    '.badge-line { font-size: 19px !important; }',
    // —— 上班 / 离开——
    // 上班中：头像下面一整条“在线 上班中 当日共计工作 3:52”，右边是和录音同款的拨动开关“下班”。原来名字下面“在线”那一行并进这一条。
    // 离开中（下班和离开是同一个状态）：屏幕压暗但颜色还在，中间斜着亮一条“离开中 / OFF WORK”，点它就是上班。有任务异常时不压暗，照样变红。
    '.deck-right .badge-info > .badge-line { display: none !important; }',
    '.deck-duty { display: flex; align-items: stretch; width: 100%; height: 44px; margin-top: 12px; box-sizing: border-box; border-top: 2px solid var(--green); border-bottom: 2px solid var(--green); font-family: var(--cond); font-weight: 800; color: var(--green); white-space: nowrap; }',
    '.deck-duty .duty-say { flex: 1; min-width: 0; display: flex; align-items: center; gap: 8px; padding: 0 8px 0 4px; font-size: 20px; letter-spacing: 0.06em; overflow: hidden; }',
    '.deck-duty .duty-say i { flex: none; width: 11px; height: 11px; background: var(--green); box-shadow: 0 0 8px var(--green); animation: blink 1.6s steps(2, jump-none) infinite; }',
    '.deck-duty .duty-say span { color: var(--muted); font-weight: 600; font-size: 18px; }',
    '.deck-duty .duty-say em { font-style: normal; color: #f2efe6; font-size: 22px; letter-spacing: 0.02em; font-variant-numeric: tabular-nums; }',
    '.deck-duty .duty-say em span { color: inherit; font-size: inherit; font-weight: inherit; }',
    '.duty-roll { display: inline-block; height: 1.2em; line-height: 1.2em; overflow: hidden; vertical-align: bottom; }',
    '.duty-roll b { display: block; font-weight: inherit; animation: duty-roll 1s steps(10) infinite; will-change: transform; }',
    '@keyframes duty-roll { to { transform: translateY(-100%); } }',
    '.deck-duty .duty-say em { display: inline-flex; align-items: flex-end; line-height: 1.2em; }',
    '.deck-duty .duty-say { gap: 6px !important; padding: 0 4px 0 2px !important; letter-spacing: 0.03em !important; }',
    '.deck-duty .duty-btn { padding-left: 4px !important; gap: 6px !important; letter-spacing: 0.08em !important; }',
    // “下班”那一小块加底：橙色实底、左上切角、右边黑橙斜纹尾巴，和“全部自动化任务”那条同款。
    '.deck-duty .duty-say { gap: 5px !important; }',
    '.badge-photo { position: relative !important; }',
    '.duty-stamp { position: absolute; inset: 0; z-index: 6; display: flex; align-items: center; justify-content: center; pointer-events: none; }',
    '.duty-stamp[hidden] { display: none; }',
    '.duty-stamp b { white-space: nowrap; font-family: var(--serif, serif); font-weight: 900; font-size: 40px; letter-spacing: 0.06em; color: rgba(61,255,122,0.24); transform: rotate(-12deg); border: 4px solid rgba(61,255,122,0.26); padding: 2px 10px 0; }',
    // “下班”放在条的最前面。
    '.deck-duty .duty-say { padding-left: 2px !important; }',
    '.deck-duty .duty-btn { order: -1; color: #0b0b0b !important; padding: 0 24px 0 7px !important; margin: -2px 6px -2px 0; gap: 5px !important; background: linear-gradient(var(--frame), var(--frame)) left / calc(100% - 17px) 100% no-repeat, repeating-linear-gradient(-45deg, var(--frame) 0 7px, #0b0b0b 7px 14px); clip-path: polygon(10px 0, 100% 0, 100% 100%, 0 100%, 0 10px); }',
    '.deck-duty .duty-btn { flex: none; display: flex; align-items: center; gap: 8px; padding: 0 4px 0 10px; font-size: 22px; letter-spacing: 0.14em; color: var(--frame); cursor: pointer; }',
    '.deck-duty .duty-btn .deck-switch { order: 0; margin-right: 0; }',
    '.deck-duty[data-off] { border-color: var(--frame); color: var(--frame); }',
    '.deck-duty[data-off] .duty-say i { background: none; box-shadow: none; animation: none; border: 2px solid currentColor; box-sizing: border-box; }',
    '.deck-duty[data-off] .duty-btn { display: none; }',
    '.hero.duty-off:not([data-tone="bad"]) > *:not(.duty-band) { filter: brightness(0.38) saturate(0.85); }',
    '.duty-band { display: none; position: absolute; left: -40px; right: -40px; top: 404px; z-index: 9; transform: rotate(-8deg); text-align: center; color: #0b0b0b; background: var(--frame); box-shadow: 0 0 34px rgba(255,122,26,0.55); cursor: pointer; }',
    '.hero.duty-off .duty-band { display: block; }',
    '.duty-band::before, .duty-band::after { content: ""; display: block; height: 16px; background: repeating-linear-gradient(-45deg, #0b0b0b 0 14px, var(--frame) 14px 28px); }',
    '.duty-band b { display: block; padding-top: 10px; font-family: var(--serif, serif); font-size: 80px; font-weight: 900; letter-spacing: 0.14em; line-height: 1; }',
    '.duty-band em { display: block; padding: 0 0 9px; font-style: normal; font-family: var(--cond); font-size: 21px; font-weight: 800; letter-spacing: 0.2em; }',
    '.duty-band small { display: block; padding: 6px 0 4px; font-family: var(--cond); font-size: 25px; font-weight: 800; letter-spacing: 0.44em; }',
    '.hero-text { flex: none; align-self: flex-start !important; width: 100%; }',
    // 标题卡：第一行是警示条；第二行是大字，出事时右边跟一个红色的个数。
    '.title-card { display: grid !important; grid-template-columns: auto minmax(0, 1fr) !important; grid-template-rows: auto auto !important; row-gap: 6px; column-gap: 8px; align-items: end; width: 100%; }',
    // “全部自动化任务”做成警示条上的字：橙底黑字的标签，后面接一段橙黑斜纹。出事时整条跟着变红。
    '.tc-small { grid-column: 1 / -1 !important; grid-row: 1 !important; font-family: var(--cond) !important; font-weight: 700 !important; font-size: 21px !important; letter-spacing: 0.08em !important; line-height: 1 !important; transform: none !important; color: #000 !important; background: linear-gradient(90deg, var(--frame) 0, var(--frame) calc(100% - 70px), transparent calc(100% - 70px)), repeating-linear-gradient(-45deg, var(--frame) 0 6px, #000 6px 12px); padding: 6px 84px 5px 10px; white-space: nowrap; clip-path: polygon(0 0, 100% 0, calc(100% - 10px) 100%, 0 100%); text-shadow: none !important; animation: none !important; }',
    '.tc-big { grid-column: 1 !important; grid-row: 2 !important; margin-top: 0 !important; font-size: 88px !important; }',
    '.tc-count { grid-column: 2 !important; grid-row: 2 !important; font-size: 68px !important; margin-left: -6px !important; }',

    // —— 蜂巢：区域大小固定，格子按任务数自动缩放（见下面的 fitWall）；上方可能出现“正在修理”的小条 ——
    '.hero-grid { flex: 1 1 0; min-height: 0; display: flex !important; flex-direction: column; align-items: stretch !important; gap: 14px !important; }',
    '.wall { flex: 1 1 0; min-height: 0; align-items: flex-start !important; justify-content: center; box-sizing: border-box; --hx: 50px; --hg: 6px; }',
    '.hex { width: var(--hx) !important; height: calc(var(--hx) * 1.11) !important; font-size: max(18px, calc(var(--hx) * 0.33)) !important; line-height: calc(var(--hx) * 1.11) !important; letter-spacing: 0 !important; flex: none; }',
    '.wall[data-tiny] .hex { font-size: 0 !important; }',
    // 任务按类型分开数的那行小字（2026-11-19）。字号按工卡的规矩写 18 像素（缩一半显示）。
    '.kinds { flex: none; margin: 6px 0 0 !important; padding: 0 8px; text-align: center; font-size: 18px !important; letter-spacing: 0.06em !important; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }',
    '.wall-row { gap: var(--hg) !important; margin-top: calc(var(--hx) * -0.2775 + var(--hg) * 0.87) !important; }',
    '.wall-row:first-child { margin-top: 0 !important; }',
    '.wall-row:nth-child(even) { margin-left: calc((var(--hx) + var(--hg)) / 2) !important; }',
    '@keyframes deckglow { 0%, 100% { filter: brightness(0.88); } 50% { filter: brightness(1.35) drop-shadow(0 0 4px var(--green)); } }',
    '.hex[data-lit="1"][data-state="ok"] { animation-name: deckglow !important; }',
    '.deck-op { flex: none; height: 38px; display: flex; align-items: center; gap: 10px; padding: 0 12px 0 0; background: #000; border: 1px solid var(--orange); overflow: hidden; font-family: var(--cond); font-weight: 700; font-size: 19px; letter-spacing: 0.06em; color: var(--orange); white-space: nowrap; }',
    '.deck-op[hidden] { display: none !important; }',
    // 不正常的原因：网页上是一条条列出来的；工卡上地方小，在蜂巢上方放一条，写第一条原因，多的写“等 N 项”。点工卡进完整工作台看全部。
    '#hero-why { display: none !important; }',
    '.deck-why { flex: none; display: flex; align-items: center; gap: 10px; height: 38px; padding: 0 12px; background: #000; border: 1px solid var(--frame); border-left-width: 6px; overflow: hidden; white-space: nowrap; font-size: 18px; color: var(--fg); }',
    '.deck-why[hidden] { display: none !important; }',
    '.deck-why b { flex: 1 1 0; min-width: 0; overflow: hidden; text-overflow: ellipsis; font-weight: 600; }',
    '.deck-why em { flex: none; font-style: normal; font-family: var(--cond); font-weight: 700; color: var(--frame); }',
    '.deck-op i { flex: none; width: 46px; align-self: stretch; background: repeating-linear-gradient(-45deg, var(--orange) 0 6px, #000 6px 12px); background-size: 16.97px 100%; animation: march 0.6s linear infinite; }',
    '.deck-op b { flex: 1 1 0; min-width: 0; overflow: hidden; text-overflow: ellipsis; color: var(--fg); font-family: var(--text); font-weight: 600; letter-spacing: 0; font-size: 18px; }',
    '.deck-op em { flex: none; font-style: normal; font-variant-numeric: tabular-nums; }',

    // —— 底部四格：随手记、会议纪要、待办、每日总结 ——
    '.readouts { position: absolute !important; ' + box(cells) + ' box-sizing: border-box; margin: 0 !important; z-index: 3; grid-template-columns: repeat(4, minmax(0, 1fr)) !important; background: rgba(6,6,8,0.46) !important; border: 1px solid rgba(255,255,255,0.14) !important; border-radius: 22px; overflow: hidden; }',
    '.readout { border-left-color: rgba(255,255,255,0.10) !important; padding: 5px 4px 4px 12px !important; row-gap: 0 !important; align-content: center !important; }',
    '.readout-code, .readout-label { color: rgba(255,255,255,0.62) !important; }',
    '.readout-code { font-size: 18px !important; line-height: 1.1 !important; }',
    '.readout-number { color: rgba(255,255,255,0.80) !important; font-size: 40px !important; }',
    '.readout-label { font-size: 18px !important; line-height: 1.2 !important; }',
    '.deck-notebook .readout-number, .deck-notebook .readout-code { color: var(--orange) !important; }',
    // 底部四格的顺序：随手记、会议纪要（就在随手记后面）、待办、每日总结。网页画的顺序不动，这里用 order 调。
    '.readouts > .deck-notebook { order: 1; border-left: 0 !important; }',
    '.readouts > .deck-meeting { order: 2; border-left: 1px solid rgba(255,255,255,0.10) !important; }',
    '.readouts > .readout:nth-child(2) { order: 3; border-left: 1px solid rgba(255,255,255,0.10) !important; }',
    '.readouts > .readout:nth-child(1) { order: 4; border-left: 1px solid rgba(255,255,255,0.10) !important; }',
    // 录音灯左边的红色船形开关：黑色底座，红色半透明翘板，上半 O、下半 I。
    // 没录：I 那半翘起、O 那半按下，红色发暗；在录：O 翘起、I 按下，整块翘板亮红光。点开关（或灯、REC）开始/停止录音。
    '.deck-switch { order: -1; position: relative; flex: none; align-self: center; width: 22px; height: 28px; margin-right: 4px; box-sizing: border-box; border-radius: 3px; background: linear-gradient(180deg, #3a3a3f 0%, #1a1a1d 45%, #050506 100%); box-shadow: 0 3px 4px rgba(0,0,0,0.95), inset 0 1px 0 rgba(255,255,255,0.28), inset 0 -1px 0 rgba(0,0,0,0.9), inset 1px 0 0 rgba(255,255,255,0.08); cursor: pointer; perspective: 36px; z-index: 2; }',
    // 底座里的凹槽：比翘板大一圈的黑洞，四边有内阴影，翘板像嵌在里面。
    '.deck-switch::before { content: ""; position: absolute; left: 2px; right: 2px; top: 2px; bottom: 2px; border-radius: 2px; background: #000; box-shadow: inset 0 2px 3px rgba(0,0,0,1), 0 1px 0 rgba(255,255,255,0.12); }',
    '.deck-switch u { position: absolute; left: 4px; right: 4px; top: 3px; bottom: 3px; display: flex; flex-direction: column; border-radius: 2px; text-decoration: none; transform-origin: 50% 50%; transition: transform 0.12s; }',
    '.deck-switch .sw-o, .deck-switch .sw-i { position: relative; flex: 1 1 0; }',
    '.deck-switch .sw-o { border-radius: 2px 2px 0 0; }',
    '.deck-switch .sw-i { border-radius: 0 0 2px 2px; border-top: 1px solid rgba(0,0,0,0.85); }',
    '.deck-switch .sw-o::after { content: ""; position: absolute; left: 50%; top: 50%; width: 5px; height: 5px; margin: -4px 0 0 -4px; border: 2px solid rgba(255,225,220,0.75); border-radius: 50%; }',
    '.deck-switch .sw-i::after { content: ""; position: absolute; left: 50%; top: 50%; width: 2px; height: 6px; margin: -3px 0 0 -1px; background: rgba(255,225,220,0.75); }',
    // 没录：翘板往后倒（上半 O 按进去、下半 I 翘出来朝着人）。翘出来那半顶上一道亮边，按进去那半被它挡出阴影。
    '.deck-switch u { transform: rotateX(22deg); box-shadow: 0 4px 3px rgba(0,0,0,0.9); }',
    '.deck-switch .sw-o { background: linear-gradient(180deg, #2a0303 0%, #5a0909 100%); box-shadow: inset 0 -4px 5px rgba(0,0,0,0.75); }',
    '.deck-switch .sw-i { background: linear-gradient(180deg, #e2383a 0%, #a51417 35%, #6a0a0c 100%); box-shadow: inset 0 1px 0 rgba(255,190,190,0.8), inset 1px 0 0 rgba(255,120,120,0.35), inset -1px 0 0 rgba(0,0,0,0.5); }',
    // 在录：翘板往前倒（下半 I 按进去、上半 O 翘出来），整块亮红光，底座外面透出红晕。
    '.rail-bottom[data-rec] .mq-head .deck-switch { box-shadow: 0 0 12px 3px rgba(255,40,40,0.7), 0 3px 4px rgba(0,0,0,0.95), inset 0 1px 0 rgba(255,255,255,0.28); margin-right: 4px; }',
    '.rail-bottom[data-rec] .mq-head .deck-switch u { transform: rotateX(-22deg); box-shadow: 0 -4px 3px rgba(0,0,0,0.6), 0 0 10px rgba(255,50,50,0.9); }',
    '.rail-bottom[data-rec] .mq-head .deck-switch .sw-o { background: linear-gradient(180deg, #ffd0c8 0%, #ff5a4a 18%, #ff2626 55%, #e01010 100%); box-shadow: inset 0 1px 0 rgba(255,255,255,0.9), inset 1px 0 0 rgba(255,200,200,0.5), inset -1px 0 0 rgba(120,0,0,0.5); }',
    '.rail-bottom[data-rec] .mq-head .deck-switch .sw-i { background: linear-gradient(180deg, #a80c0c 0%, #ff2a24 100%); box-shadow: inset 0 4px 5px rgba(90,0,0,0.75); }',
    '.rail-bottom[data-rec] .mq-head .deck-switch .sw-o::after { border-color: #fff; }',
    '.rail-bottom[data-rec] .mq-head .deck-switch .sw-i::after { background: #ffe6e3; }',
    // “录音”两个字放大。
    '.deck-rec { font-size: 26px !important; }',
    '.memo-lock { display: inline-block; position: relative; width: 18px; height: 14px; margin-left: 10px; vertical-align: 2px; background: var(--orange); }',
    '.memo-lock::before { content: ""; position: absolute; left: 3px; top: -10px; width: 8px; height: 9px; border: 2px solid var(--orange); border-bottom: 0; border-radius: 7px 7px 0 0; }',
    '.memo-lock[hidden] { display: none; }',
    // 数字的颜色跟网页一样：有事等你回答是黄，有待办是蓝。
    '.readout[data-tone="warn"] .readout-number, .readout[data-tone="warn"] .readout-code { color: var(--amber) !important; }',
    '.readout[data-tone="accent"] .readout-number, .readout[data-tone="accent"] .readout-code { color: var(--cyan) !important; }',

    // —— 最下面一条（可选）：刻度、LINK OK、斜纹。设计文件给了 footer 才显示 ——
    footer
      ? '.rail-bottom { display: flex !important; position: absolute !important; ' + box(footer) + ' box-sizing: border-box; z-index: 3; padding: 0 !important; background: none !important; border-top: 0 !important; align-items: stretch; }'
      : '.rail-bottom { display: none !important; }',
    // 录音开关（在最下面那一条的最左边）：平时是一个空心圆加“录音”；录的时候圆点变红闪烁，写“录音中”和已经录了多久，刻度让位。
    '.deck-rec { flex: none; display: flex; align-items: center; gap: 7px; padding: 0 8px 0 2px; font-family: var(--cond); font-weight: 700; font-size: 18px; letter-spacing: 0.06em; color: var(--frame); white-space: nowrap; }',
    '.deck-rec i { flex: none; width: 13px; height: 13px; border-radius: 50%; box-sizing: border-box; border: 2px solid var(--frame); }',
    '.deck-rec em { font-style: normal; font-variant-numeric: tabular-nums; color: var(--fg); }',
    '.rail-bottom[data-rec] .deck-rec { color: var(--red); }',
    '.rail-bottom[data-rec] .deck-rec i { border-color: var(--red); background: var(--red); box-shadow: 0 0 8px var(--red); animation: blink 1s steps(2, jump-none) infinite; }',
    '.rail-bottom[data-rec] .rail-ticks { display: none !important; }',
    // 录音中：最前面固定一个闪的红灯和已录时长；后面是网页那种 “/// 文字 ///” 的跑马灯；
    // 最底下一道窄窄的橙黑警示条在走。平时那一条照旧。
    // 开和关用同一套排版。
    // 所以底栏一直用这一套：开关 + 灯 + 字 | 中间一行字 | 回顾块，最下面一道斜纹条；没在录时字不跑、条不走、灯不转。
    '.rail-bottom > :not(.deck-marq) { display: none !important; }',
    // 光束要铺满整条黑色导轨（设计文件里的 rail：比 footer 盒子左右都宽、左下是斜边），所以这里不按盒子裁，按导轨的形状裁。
    '.rail-bottom { overflow: visible; clip-path: polygon(-70px -10px, 470px -10px, 470px 42px, -18px 42px); }',
    '.rail-bottom .deck-marq { display: flex; position: absolute; top: 0; bottom: 0; left: 0; right: -30px; flex-direction: column; }',
    // 跑马灯的字和底下的警示条两头都要渐隐，不能像被刀切了一样。右边一直延伸到导轨尽头再淡出。
    '.mq-track { -webkit-mask: linear-gradient(90deg, transparent 0, #000 22px, #000 calc(100% - 120px), transparent calc(100% - 34px)); }',
    '.mq-stripe { -webkit-mask: linear-gradient(90deg, transparent 0, #000 40px, #000 calc(100% - 60px), transparent 100%); }',
    '.mq-row { flex: 1 1 0; min-height: 0; display: flex; align-items: center; }',
    '.mq-head { flex: none; display: flex; align-items: center; gap: 9px; padding: 0 12px 0 2px; font-family: var(--cond); font-weight: 800; font-size: 27px; line-height: 1; letter-spacing: 0.06em; color: var(--red); white-space: nowrap; background: #000; position: relative; z-index: 1; text-shadow: 0 0 8px rgba(255,31,31,0.7); }',
    // 旋转警灯：红色灯罩里有一对背靠背的反光板在转，两道光束各扫半圈，光束伸出灯罩外，像警车顶上的那种。
    '.mq-head i { position: relative; flex: none; width: 24px; height: 24px; border-radius: 50%; background: radial-gradient(circle at 50% 45%, #ffd0d0 0 3px, #ff3b3b 5px, #b00000 11px, #4a0000 12px); box-shadow: 0 0 10px 2px rgba(255,31,31,0.85), inset 0 -3px 4px rgba(0,0,0,0.5); }',
    '.mq-head i::before { content: \"\"; position: absolute; left: 50%; top: 50%; width: 620px; height: 620px; margin: -310px 0 0 -310px; border-radius: 50%; background: conic-gradient(from 76deg, rgba(255,70,70,0) 0deg, rgba(255,70,70,0.95) 6deg, rgba(255,120,120,1) 8deg, rgba(255,70,70,0.95) 10deg, rgba(255,70,70,0) 16deg, rgba(255,70,70,0) 180deg, rgba(255,70,70,0.95) 186deg, rgba(255,120,120,1) 188deg, rgba(255,70,70,0.95) 190deg, rgba(255,70,70,0) 196deg, rgba(255,70,70,0) 360deg); -webkit-mask: radial-gradient(circle, transparent 0 9px, #000 10px, rgba(0,0,0,0.7) 70px, rgba(0,0,0,0.25) 200px, transparent 310px); animation: beacon 0.9s linear infinite; mix-blend-mode: screen; pointer-events: none; }',
    '.mq-head i::after { content: ""; position: absolute; inset: 7px; border-radius: 50%; background: #fff; opacity: 0.9; filter: blur(2px); animation: beacon-core 0.45s ease-in-out infinite alternate; }',
    '@keyframes beacon { to { transform: rotate(360deg); } }',
    '@keyframes beacon-core { from { opacity: 0.35; } to { opacity: 0.95; } }',
    '.rail-bottom:not([data-rec]) .mq-head { color: var(--frame); text-shadow: none; }',
    '.rail-bottom:not([data-rec]) .mq-head i { width: 16px; height: 16px; background: none; border: 3px solid var(--frame); box-sizing: border-box; box-shadow: none; }',
    '.rail-bottom:not([data-rec]) .mq-head i::before, .rail-bottom:not([data-rec]) .mq-head i::after { display: none; }',
    '.rail-bottom:not([data-rec]) .mq-head em { display: none; }',
    '.rail-bottom:not([data-rec]) .mq-run { animation: none; transform: none; }',
    '.rail-bottom:not([data-rec]) .mq-stripe { animation: none; }',
    '.rail-bottom:not([data-rec]) .mq-track { -webkit-mask: none; display: flex; justify-content: center; }',
    '.rail-bottom:not([data-rec]) .mq-run { letter-spacing: 0.06em; }',
    '.mq-head em { font-style: normal; color: var(--fg); font-variant-numeric: tabular-nums; font-size: 24px; text-shadow: none; }',
    '.mq-track { flex: 1 1 0; min-width: 0; overflow: hidden; }',
    '.mq-run { display: inline-flex; white-space: nowrap; font-family: var(--cond); font-weight: 600; font-size: 18px; letter-spacing: 0.16em; color: var(--frame); animation: ticker 14s linear infinite; will-change: transform; }',
    '.mq-run span { padding-right: 1.4em; }',
    '.mq-stripe { flex: none; height: 6px; background: repeating-linear-gradient(-45deg, var(--frame) 0 6px, #000 6px 12px); background-size: 16.97px 100%; animation: march 0.9s linear infinite; }',
    // 回顾小块：最下面那条右边，原来斜纹的位置。写今天录音回顾了几个小时、有几条待办，
    // 让人知道有东西可看、点开网页看详情。今天还没有回顾时不出现，斜纹照旧。
    '.deck-recap { flex: none; display: flex; align-items: center; gap: 6px; margin: 2px 0 2px 6px; padding: 0 12px 0 10px; background: var(--frame); color: #000; font-family: var(--cond); font-weight: 700; font-size: 18px; letter-spacing: 0.04em; white-space: nowrap; clip-path: polygon(8px 0, 100% 0, 100% 100%, 0 100%); }',
    '.deck-recap[hidden] { display: none !important; }',
    '.deck-recap b { font-variant-numeric: tabular-nums; }',
    '.rail-bottom[data-recap] .rail-hazard, .rail-bottom[data-recap] .rail-ticks { display: none !important; }',
    '.rail-bottom[data-recap] .rail-code { flex: 1 1 0; min-width: 0; justify-content: center; overflow: hidden; }',
    // 又在录音又有回顾时放不下：LINK OK 那行让位（刷新倒计时最上面的同步率条里也有），中间留空。
    '.rail-bottom[data-recap][data-rec] .rail-code { visibility: hidden; }',
    // 录音时底栏只剩跑马灯，原来的回顾小块被藏了，回顾只在滚动字里偶尔闪过。
    // 所以录音时跑马灯那一行最右边也固定放一个同样的回顾小块。
    '.mq-recap { margin: 0 32px 0 4px; position: relative; z-index: 1; }',
    '.rail-bottom[data-rec] .rail-hazard { background: repeating-linear-gradient(-45deg, var(--red) 0 6px, #000 6px 12px) !important; background-size: 16.97px 100% !important; animation: march 0.6s linear infinite !important; }',

    // —— 刷新动画：和网页一样播，但只盖住屏幕那一块，播完原地淡出 ——
    '.boot { position: fixed !important; ' + box(SB) + ' clip-path: path("' + screenLocal + '"); overflow: hidden; justify-content: center; transition: opacity 0.45s ease !important; }',
    '.boot[data-done] { transform: none !important; opacity: 0; }',
    '.boot::before, .boot::after { height: 14px !important; }',
    '.boot-inner { padding: 0 20px !important; }',
    '.plug-main { height: 400px !important; }',
    '.boot-line { font-size: 19px !important; }',
    // 右边那条原来是 3D 插头动画，工卡上换成一根竖着的绿色分段条，从下往上灌满。
    '.plug-stage .plug-svg, .plug-stage .plug-3d { display: none !important; }',
    '.plug-stage { background: #050403 !important; }',
    '.deck-fill { position: absolute; inset: 5px; display: flex; flex-direction: column-reverse; gap: 4px; }',
    '.deck-fill i { flex: 1 1 0; min-height: 0; background: rgba(61,255,122,0.08); border: 1px solid rgba(61,255,122,0.22); }',
    '.deck-fill i[data-on] { background: var(--green); border-color: var(--green); box-shadow: 0 0 8px rgba(61,255,122,0.75); }',
    '.deck-fill[data-full] i { background: #eafff0; box-shadow: 0 0 12px var(--green), 0 0 3px #fff; animation: deck-full 0.24s steps(2, jump-none) 3; }',
    '@keyframes deck-full { 50% { background: var(--green); } }',

    // —— 字号下限 ——
    // 窗口把网页缩成一半显示。浏览器内核有个规矩：写着 9 到 18 像素之间的字，缩小后不会小于 9 个真实像素，
    // 也就是这些字在工卡上实际都按 18 像素来排。这里把它们直接写成 18，这样 2 倍出图和桌面上真的工卡排出来一模一样。
    '.plate .decal, .plate .decal-arrows { font-size: 18px !important; }',
    '.plate .decal-step { font-size: 8.5px !important; }',
    '.rail-bottom, .rail-bottom .rail-code { font-size: 18px !important; }',
    '.plug-code, .plug-sync-label, .plug-status span { font-size: 18px !important; }',
  ];
  if (D.css) css.push(String(D.css));

  var style = document.createElement('style');
  style.textContent = css.join('\n');
  document.documentElement.appendChild(style);

  var hero = document.getElementById('hero');
  var heroBody = document.querySelector('.hero-body');
  var SVG = 'http://www.w3.org/2000/svg';

  // 设计文件里的 svg / svgTop 可以用 {{outline}} {{slot}} {{screen}} 和 paths 里起的名字，这里换成真正的路径（单位是点）。
  function fill(markup) {
    var table = { outline: polyPath(outline, 1, 0, 0), slot: polyPath(slot, 1, 0, 0), screen: polyPath(screen, 1, 0, 0) };
    Object.keys(named).forEach(function (key) { table[key] = polyPath(named[key], 1, 0, 0); });
    return String(markup || '').replace(/\{\{([A-Za-z0-9_-]+)\}\}/g, function (whole, key) {
      if (table[key] === undefined) { errors.push('svg 里用了没有定义的路径名：' + key); return ''; }
      return table[key];
    });
  }

  function layer(id, markup) {
    var node = document.createElementNS(SVG, 'svg');
    node.setAttribute('id', id);
    node.setAttribute('viewBox', '0 0 ' + W + ' ' + H);
    node.setAttribute('preserveAspectRatio', 'none');
    try { node.innerHTML = fill(markup); } catch (error) { errors.push(id + ' 画不出来：' + error); }
    return node;
  }

  if (hero) {
    var tint = document.createElement('div');
    tint.id = 'deck-tint';
    hero.insertBefore(tint, hero.firstChild);
    hero.insertBefore(layer('deck-shell', D.svg), tint.nextSibling);
    hero.appendChild(layer('deck-top', D.svgTop));
  }

  // 同步率那一条挪进屏幕最上面；底部四格和最下面一条挪到屏幕外面（它们的位置由设计文件给）。
  var railTop = document.querySelector('.rail-top');
  if (railTop && heroBody) heroBody.insertBefore(railTop, heroBody.firstChild);
  var stats = document.getElementById('stats');
  if (stats && hero) hero.appendChild(stats);
  var railBottom = document.querySelector('.rail-bottom');
  if (railBottom && hero && footer) hero.appendChild(railBottom);

  // 录音开关。真正的录音在 main.swift 里；这里只管样子，状态由程序通过 __deckRec 告诉我们。
  var recSince = 0, recTimer = null;
  if (railBottom && footer) {
    var rec = document.createElement('span'); rec.className = 'deck-rec';
    rec.innerHTML = '<i></i><b>录音</b><em></em><span class="deck-switch"><u><span class="sw-o"></span><span class="sw-i"></span></u></span>';
    railBottom.insertBefore(rec, railBottom.firstChild);
    var recTick = function () {
      var seconds = Math.max(0, Math.floor((Date.now() - recSince) / 1000));
      var h = Math.floor(seconds / 3600), m = Math.floor(seconds % 3600 / 60), sec = seconds % 60;
      rec.children[2].textContent = (h ? String(h).padStart(2, '0') + ':' : '') + String(m).padStart(2, '0') + ':' + String(sec).padStart(2, '0');
      marq.querySelector('.mq-head em').textContent = rec.children[2].textContent;
    };
    // 回顾小块：数据在 snapshot.recap（只算今天的）。点工卡任何别处都会打开完整工作台，第 03 栏就是详情。
    var recapChip = document.createElement('span'); recapChip.className = 'deck-recap'; recapChip.hidden = true;
    railBottom.appendChild(recapChip);
    var recapKey = '';
    setInterval(function () {
      var recap = (window.__lastSnap || {}).recap;
      var today = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
      var hours = recap && recap.date === today && Array.isArray(recap.hours) ? recap.hours : [];
      var done = hours.filter(function (hour) { return hour && hour.status === 'ok'; }).length;
      var todos = hours.reduce(function (sum, hour) { return sum + ((hour && hour.todos) || []).filter(function (todo) { return todo && todo.what; }).length; }, 0);
      var key = done + '|' + todos;
      // 只写“回顾 N”：待办在底下“件事等你办”那一格。点它伸出回顾板。
      if (key === recapKey) return;
      recapKey = key;
      if (!done) { recapChip.hidden = true; railBottom.removeAttribute('data-recap'); return; }
      recapChip.innerHTML = '';
      recapChip.appendChild(document.createTextNode('回顾 ')); var a = document.createElement('b'); a.textContent = done; recapChip.appendChild(a);
      recapChip.hidden = false; railBottom.setAttribute('data-recap', '');
    }, 1000);
    function syncMqRecap() {
      var chip = marq.querySelector('.mq-recap');
      if (!chip) return;
      chip.hidden = recapChip.hidden;
      if (chip.innerHTML !== recapChip.innerHTML) chip.innerHTML = recapChip.innerHTML;
    }
    setInterval(syncMqRecap, 1000);
    // 录音中那一套：红灯 + 时长固定在最前面，后面跑字，底下一道警示条。
    var marq = document.createElement('div'); marq.className = 'deck-marq';
    marq.innerHTML = '<div class="mq-row"><span class="mq-head"><span class="deck-switch"><u><span class="sw-o"></span><span class="sw-i"></span></u></span><i></i><b class="mq-word">录音</b><em></em></span><div class="mq-track"><div class="mq-run"></div></div><span class="deck-recap mq-recap" hidden></span></div><i class="mq-stripe"></i>';
    railBottom.appendChild(marq);
    var marqKey = '';
    function marqText() {
      var parts = ['RECORDING', '录音中', '每小时自动存一段', recapKey && recapKey.split('|')[0] !== '0' ? '今天 回顾 ' + recapKey.split('|')[0] : '整点后出第一份回顾', '只存在这台电脑', 'LINK OK'];
      var key = parts.join('|');
      if (key === marqKey) return;
      marqKey = key;
      var run = marq.querySelector('.mq-run');
      run.replaceChildren.apply(run, parts.concat(parts).map(function (text) { var span = document.createElement('span'); span.textContent = text + '  ///'; return span; }));
    }
    // 没在录：中间一行就是原来那行“LINK OK · NEXT 倒计时”，不跑。
    function idleText() {
      var code = railBottom.querySelector('.rail-code');
      var text = code ? code.textContent.trim() : 'LINK OK';
      var run = marq.querySelector('.mq-run');
      if (run.textContent !== text) { run.textContent = text; marqKey = ''; }
    }
    setInterval(function () { if (railBottom.hasAttribute('data-rec')) marqText(); else idleText(); }, 1000);
    window.__deckRec = function (on, sinceMs) {
      clearInterval(recTimer);
      if (on) {
        recSince = sinceMs || Date.now();
        railBottom.setAttribute('data-rec', '');
        rec.children[1].textContent = '录音中';
        marq.querySelector('.mq-word').textContent = 'REC';
        marqText(); recTick(); recTimer = setInterval(recTick, 1000);
      } else {
        railBottom.removeAttribute('data-rec');
        rec.children[1].textContent = '录音';
        marq.querySelector('.mq-word').textContent = '录音';
        idleText();
        rec.children[2].textContent = '';
      }
    };
  }

  // 头像一排：左边头像，右边一列（抬头、名字、在线、警示条、大字）。
  var idBadge = document.getElementById('badge'), idPhoto = document.querySelector('.badge-photo'), idText = document.querySelector('.hero-text');
  if (idBadge && idPhoto && idText) {
    var idRow = document.createElement('div'); idRow.className = 'deck-id';
    var idRight = document.createElement('div'); idRight.className = 'deck-right';
    var idInfo = document.querySelector('.badge-info');
    idBadge.insertBefore(idRow, idBadge.firstChild); idRow.appendChild(idPhoto); idRow.appendChild(idRight);
    if (idInfo) idRight.appendChild(idInfo);
    // 上班 / 离开。真正的记录在 main.swift 里；这里只管样子，状态由程序通过 __deckDuty 告诉我们。
    var dutyBar = document.createElement('div'); dutyBar.className = 'deck-duty';
    dutyBar.innerHTML = '<span class="duty-say"></span><span class="duty-btn"><span class="deck-switch"><u><span class="sw-o"></span><span class="sw-i"></span></u></span>下班</span>';
    idRow.parentNode.insertBefore(dutyBar, idRow.nextSibling);
    var dutyStamp = null;
    if (idPhoto) { dutyStamp = document.createElement('div'); dutyStamp.className = 'duty-stamp'; dutyStamp.hidden = true; dutyStamp.innerHTML = '<b>上班中</b>'; idPhoto.appendChild(dutyStamp); }
    var dutyBand = document.createElement('div'); dutyBand.className = 'duty-band'; dutyBand.innerHTML = '<b>离开中</b><small>OFF WORK</small><em>▶ 点一下上班</em>';
    if (hero) hero.appendChild(dutyBand);
    var dutyState = { on: false, closed: 0, since: 0, missing: false };
    // 工作时长写成四段 时:分:秒:百分秒。上班中百分秒一直在跳；离开时停住。
    var dutyClock = function () {
      var ms = dutyState.closed * 1000 + (dutyState.on ? Math.max(0, Date.now() - dutyState.since) : 0);
      var two = function (value) { return String(Math.floor(value)).padStart(2, '0'); };
      return two(ms / 3600000) + ':' + two(ms % 3600000 / 60000);
    };
    var dutyMs = function () { return dutyState.closed * 1000 + (dutyState.on ? Math.max(0, Date.now() - dutyState.since) : 0); };
    // 只有“时:分”是真算的。后面四位是四列数字用样式自己滚，
    // 起点按当前时刻对齐，所以秒滚到 00 时分钟正好跳。程序只在分钟变了的时候改一次字。
    var dutyRoll = function (count, period) {
      var digits = []; for (var n = 0; n < count; n++) digits.push(n);
      return '<span class="duty-roll"><b style="animation-duration:' + period + 'ms;animation-timing-function:steps(' + count + ');animation-delay:-' + Math.floor(dutyMs() % period) + 'ms">' + digits.join('<br>') + '</b></span>';
    };
    setInterval(function () { if (!dutyState.on) return; var hms = dutyBar.querySelector('.duty-hms'), text = dutyClock(); if (hms && hms.textContent !== text) dutyPaint(); }, 1000);
    var two2 = function (value) { return String(Math.floor(value)).padStart(2, '0'); };
    var dutyPaint = function () {
      var seconds = dutyState.closed + (dutyState.on ? Math.max(0, Math.floor((Date.now() - dutyState.since) / 1000)) : 0);
      var span = dutyClock();
      var say = dutyBar.children[0], add = function (tag, text) { var n = document.createElement(tag); n.textContent = text; say.appendChild(n); };
      say.textContent = '';
      add('i', '');
      // 上班中时条上只写“在线”，“上班中”是头像上那个斜着的半透明绿印章。
      if (dutyState.on) { dutyBar.removeAttribute('data-off'); say.appendChild(document.createTextNode('在线')); }
      else { dutyBar.setAttribute('data-off', ''); say.appendChild(document.createTextNode('离线')); add('u', '离开中'); say.lastChild.style.textDecoration = 'none'; }
      if (dutyStamp) dutyStamp.hidden = !dutyState.on;
      if (!dutyState.on && !seconds && dutyState.missing) add('span', '有一段没按下班');
      else {
        add('span', '当日共计工作'); add('em', '');
        say.lastChild.innerHTML = '<span class="duty-hms"></span>:' + (dutyState.on ? dutyRoll(6, 60000) + dutyRoll(10, 10000) + ':' + dutyRoll(10, 1000) + dutyRoll(10, 100) : two2(dutyMs() % 60000 / 1000) + ':00');
        say.lastChild.firstChild.textContent = span;
      }
      if (hero) hero.classList.toggle('duty-off', !dutyState.on);
    };
    window.__deckDuty = function (on, closed, sinceMs, missing) { dutyState = { on: !!on, closed: closed || 0, since: sinceMs || Date.now(), missing: !!missing }; dutyPaint(); };
    dutyPaint();
    // 点在哪：屏幕上盖着一层看不见的开场动画层（.boot），要看它下面的东西。只认“下班”开关和“离开中”那条带子。
    window.__deckHit = function (x, y) {
      var stack = document.elementsFromPoint(x, y);
      for (var index = 0; index < stack.length; index++) {
        var node = stack[index];
        if (!node.closest || node.closest('.boot')) continue;
        return node.closest('.duty-band') || (node.closest('.duty-btn') && !dutyBar.hasAttribute('data-off')) ? 'duty' : '';
      }
      return '';
    };
    idRight.appendChild(idText);
  }

  // 蜂巢区域大小固定：按格子总数算出“每行几个、每格多大”能排得最大，再把格子重新分行。
  var busy = false, lastFit = null;
  function fitWall() {
    var wall = document.getElementById('wall');
    if (!wall || busy) return;
    var cellNodes = Array.prototype.slice.call(wall.querySelectorAll('.hex'));
    var width = wall.clientWidth, height = wall.clientHeight, total = cellNodes.length;
    if (!total || width < 40 || height < 20) return;
    var gap = 6, best = null;
    for (var per = 3; per <= 40; per += 1) {
      var rows = Math.ceil(total / per);
      var byWidth = (width - gap * (per - 0.5)) / (per + (rows > 1 ? 0.5 : 0));
      var byHeight = (height - (rows - 1) * gap * 0.87) / (1.11 * (1 + 0.75 * (rows - 1)));
      var size = Math.min(byWidth, byHeight, 58);
      // 一样大的排法里取每行更多的那个（更宽、更扁），不然会排成又窄又高的一柱。
      if (size > 0 && (!best || size >= best.size - 0.01)) best = { size: size, per: per, rows: rows };
    }
    if (!best) return;
    busy = true;
    var hexSize = Math.floor(best.size * 10) / 10;
    wall.style.setProperty('--hx', hexSize + 'px');
    wall.style.setProperty('--hg', gap + 'px');
    if (hexSize < 34) wall.setAttribute('data-tiny', ''); else wall.removeAttribute('data-tiny');
    var rowNodes = [];
    for (var index = 0; index < total; index += best.per) {
      var row = document.createElement('div'); row.className = 'wall-row';
      cellNodes.slice(index, index + best.per).forEach(function (cell) { row.appendChild(cell); });
      rowNodes.push(row);
    }
    wall.replaceChildren.apply(wall, rowNodes);
    var block = best.per * hexSize + (best.per - 1) * gap + (best.rows > 1 ? (hexSize + gap) / 2 : 0);
    wall.style.paddingLeft = Math.max(0, (width - block) / 2) + 'px';
    lastFit = { hex: hexSize, per: best.per, rows: best.rows, total: total, width: width, height: height };
    setTimeout(function () { busy = false; }, 0);
  }
  window.__fitWall = fitWall;

  // 网页自己只画两格（每日总结、待办），等它画好后补上“随手记”和“会议纪要”两格。
  // 第二格“件事等你办”在工卡上点一下是伸出待办板（程序里认 .deck-todo），不是打开网页。
  setInterval(function () {
    var second = document.querySelector('#stats > .readout:nth-child(2)');
    if (second && !second.classList.contains('deck-todo')) second.classList.add('deck-todo');
    // 第一格换成“每日总结”，点一下伸出每日总结板（程序里认 .deck-daily）。
    var first = document.querySelector('#stats > .readout:nth-child(1)');
    if (first && !first.classList.contains('deck-daily')) first.classList.add('deck-daily');
  }, 500);
  setInterval(function () {
    var node = document.getElementById('stats');
    if (!node || !node.firstChild || node.querySelector('.deck-notebook')) return;
    var cell = document.createElement('a'); cell.className = 'readout deck-notebook';
    // 原来的密码本改名随手记；加了密码时数字位置的图标旁边显示一把锁。
    cell.innerHTML = '<span class="readout-code">MEMO</span><span class="readout-number">▤<i class="memo-lock" hidden></i></span><span class="readout-label">随手记</span>';
    node.appendChild(cell);
    // 会议纪要：数字是现在留着几份，程序从本机文件数好推过来。
    var meet = document.createElement('a'); meet.className = 'readout deck-meeting';
    meet.innerHTML = '<span class="readout-code">MEETING</span><span class="readout-number num">00</span><span class="readout-label">份会议纪要</span>';
    node.appendChild(meet);
    window.__memoPaint(); window.__meetingPaint();
  }, 500);
  window.__meetingPaint = function () {
    var cell = document.querySelector('.deck-meeting'), count = Number(window.__meetingCount) || 0;
    if (!cell) return;
    cell.setAttribute('data-tone', count ? 'warn' : 'quiet');
    cell.children[1].textContent = String(count).padStart(2, '0');
  };
  window.__memoPaint = function () {
    var lock = document.querySelector('.deck-notebook .memo-lock');
    if (lock) lock.hidden = !window.__memoLocked;
  };

  // 正在修理的小条：有“叫 Claude 来修”等操作在办时出现在蜂巢上方，斜纹在走，写着在修哪个任务、已经过了多久。
  var opGrid = document.querySelector('.hero-grid'), opWall = document.getElementById('wall');
  if (opGrid && opWall) {
    var op = document.createElement('div'); op.className = 'deck-op'; op.hidden = true;
    op.innerHTML = '<i></i><span></span><b></b><em></em>';
    opGrid.insertBefore(op, opWall);
    var opShown = '';
    var updateOp = function () {
      var data = window.__lastSnap || {}, rows = (data.requests || []).filter(function (row) { return row && (row.status === 'running' || row.status === 'waiting'); });
      rows.sort(function (a, b) { return String(b.requested_at).localeCompare(String(a.requested_at)); });
      var row = rows[0];
      if (!row) { if (!op.hidden) { op.hidden = true; opShown = ''; fitWall(); } return; }
      var name = row.task_id;
      (data.projects || []).forEach(function (project) { (project.tasks || []).forEach(function (task) { if (task.id === row.task_id) name = task.name; }); });
      var seconds = Math.max(0, Math.floor((Date.now() - Date.parse(row.requested_at)) / 1000));
      // 点了几秒后就显示在修/在执行，不让人干等电脑下一次同步。
      var working = row.status === 'running' || seconds >= 7;
      op.children[1].textContent = row.action === 'fix' ? (working ? 'Claude 正在修' : '电脑接手中') : working ? (row.action_name || '执行中') : '电脑接手中';
      op.children[2].textContent = name + (rows.length > 1 ? ' 等 ' + rows.length + ' 项' : '');
      op.children[3].textContent = Number.isFinite(seconds) ? String(Math.floor(seconds / 60)).padStart(2, '0') + ':' + String(seconds % 60).padStart(2, '0') : '';
      if (op.hidden || opShown !== row.id) { op.hidden = false; opShown = row.id; fitWall(); }
    };
    setInterval(updateOp, 1000);
    var why = document.createElement('div'); why.className = 'deck-why'; why.hidden = true;
    why.innerHTML = '<b></b><em></em>';
    opGrid.insertBefore(why, op);
    var whyShown = '';
    setInterval(function () {
      var overall = (window.__lastSnap || {}).overall;
      var rows = overall && overall.state !== 'ok' && Array.isArray(overall.reasons) ? overall.reasons.filter(function (row) { return row && row.title; }) : [];
      var key = rows.map(function (row) { return row.title; }).join('|');
      if (key === whyShown) return;
      whyShown = key;
      why.hidden = rows.length === 0;
      if (rows.length) { why.children[0].textContent = rows[0].title; why.children[1].textContent = rows.length > 1 ? '等 ' + rows.length + ' 项' : ''; }
      fitWall();
    }, 1000);
    window.__deckUpdateOp = updateOp;
  }

  var wallNode = document.getElementById('wall');
  if (wallNode) new MutationObserver(function () { if (!busy) fitWall(); }).observe(wallNode, { childList: true });
  window.addEventListener('resize', fitWall);

  // —— 刷新动画里的绿色分段条 ——
  // 工卡上不放 3D 插头：拦住 3D 程序库，网页自己会退回平面版（也省电），平面版再被上面的样式藏掉。
  // 灌满的进度跟着网页原有的三步走：插入中 0 → 60%，锁定后跟着同步率 60% → 100%，同步完成整条闪三下。
  try { Object.defineProperty(window, 'THREE', { configurable: false, get: function () { return undefined; }, set: function () {} }); } catch (error) { errors.push('拦不住 3D 库：' + error.message); }
  (function () {
    var stage = document.getElementById('plug-stage'), rateNode = document.getElementById('plug-rate'), boot = document.getElementById('boot');
    if (!stage || !rateNode || !boot) return;
    var COUNT = 16, INSERT_MS = 1230, fill = document.createElement('div'), cells = [], stepAt = 0, timer = null;
    fill.className = 'deck-fill';
    for (var c = 0; c < COUNT; c++) { var cell = document.createElement('i'); cells.push(cell); fill.appendChild(cell); }
    stage.appendChild(fill);
    function paint() {
      var step = Number(stage.getAttribute('data-step')) || 0, part = 0;
      if (step === 1) part = 0.6 * Math.min(1, (Date.now() - stepAt) / INSERT_MS);
      else if (step === 2) part = 0.6 + 0.4 * Math.min(1, (parseFloat(rateNode.textContent) || 0) / 100);
      else if (step >= 3) part = 1;
      var lit = Math.round(part * COUNT);
      for (var i = 0; i < COUNT; i++) { if (i < lit) cells[i].setAttribute('data-on', ''); else cells[i].removeAttribute('data-on'); }
      if (step >= 3) fill.setAttribute('data-full', ''); else fill.removeAttribute('data-full');
      if (step === 1 && !boot.hidden) { if (!timer) timer = setInterval(paint, 40); }
      else if (timer) { clearInterval(timer); timer = null; }
    }
    new MutationObserver(function () { if (stage.getAttribute('data-step') === '1') stepAt = Date.now(); paint(); }).observe(stage, { attributes: true, attributeFilter: ['data-step'] });
    new MutationObserver(paint).observe(rateNode, { childList: true, characterData: true, subtree: true });
    paint();
  })();

  // 给出图自检用：报告内容有没有排不下、蜂巢排成了什么样。
  window.__deckReport = function () {
    function rect(node) { if (!node) return null; var r = node.getBoundingClientRect(); return { x: Math.round(r.left / K * 10) / 10, y: Math.round(r.top / K * 10) / 10, w: Math.round(r.width / K * 10) / 10, h: Math.round(r.height / K * 10) / 10 }; }
    function spill(node) { return node ? Math.max(0, node.scrollHeight - node.clientHeight) + Math.max(0, node.scrollWidth - node.clientWidth) : null; }
    var body = document.querySelector('.hero-body'), statsNode = document.getElementById('stats');
    return JSON.stringify({
      errors: errors,
      size: { w: W, h: H },
      screen: SB,
      hero_box: rect(document.getElementById('hero')),
      page_box: rect(document.querySelector('.page')),
      body_box: rect(document.body),
      content_overflow_px: spill(body),
      readouts_overflow_px: spill(statsNode),
      sync_strip: rect(document.querySelector('.rail-top')),
      id_row: rect(document.querySelector('.deck-id')),
      wall: rect(document.getElementById('wall')),
      honeycomb: lastFit,
      readouts: rect(statsNode),
      footer: footer ? rect(document.querySelector('.rail-bottom')) : null,
    });
  };
})();
