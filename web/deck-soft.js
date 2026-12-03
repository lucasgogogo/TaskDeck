// TaskDeck 工卡的第二套网页层：给“苹果风”“Loopy”这类不走 EVA 画法的皮肤用。
//
// 分工：
//   deck.js        还是照常运行，负责 EVA 那一套，也负责录音、上下班、四格这些“状态”。换成这类皮肤时它画的东西全部藏起来。
//   这个文件        在主卡上另画一张卡（#soft）。上面的字和数全部照着藏起来的那一套抄，所以信息和 EVA 皮肤一样多，不会漏。
//   skins/<皮肤>.json  决定窗口多大、卡在窗口里的位置、挂孔在哪、用哪几张图。
//
// 画法不照搬 EVA：同步率在苹果风里是圆环、在 Loopy 里是糖果条；任务在苹果风里是一排排小图标、在 Loopy 里是一颗颗小圆珠。
// 单位：设计文件里是“点”，网页里 1 点 = 2 个 CSS 像素；缩一半显示后小于 18 像素的字会被浏览器顶回 9 个真实像素，所以这里最小的字写 18。
(function () {
  var D = window.DECK_DESIGN || {};
  if (D.layer !== 'soft') return;
  var skin = D.skin === 'loopy' ? 'loopy' : 'apple';
  var K = 2, W = D.width || 280, H = D.height || 474;
  var card = D.card || { x: 0, y: 0, w: W, h: H, r: 24 };
  var images = D.images || {};
  var hero = document.getElementById('hero');
  if (!hero) return;
  var errors = window.__deckErrors || [];

  function $(id) { return document.getElementById(id); }
  function q(selector) { return document.querySelector(selector); }
  function text(node) { return node ? String(node.textContent || '').trim() : ''; }
  function make(tag, className, html) { var node = document.createElement(tag); if (className) node.className = className; if (html) node.innerHTML = html; return node; }
  function two(value) { return String(Math.floor(value)).padStart(2, '0'); }

  var base = [
    // EVA 那一套全部收起来（它们还在照常更新，只是不显示）；开场的插头动画也不放。
    '#hero > *:not(#soft):not(#soft-star) { display: none !important; }',
    '#boot { opacity: 0 !important; pointer-events: none !important; }',
    // EVA 皮肤离开时会把整张卡压暗；这类皮肤自己处理离开时的样子。
    '#hero.duty-off > #soft, #hero.duty-off > #soft-star { filter: none !important; }',
    '#soft { position: absolute; left: ' + card.x * K + 'px; top: ' + card.y * K + 'px; width: ' + card.w * K + 'px; height: ' + card.h * K + 'px; box-sizing: border-box; display: flex; flex-direction: column; overflow: hidden; border-radius: ' + (card.r || 24) * K + 'px; -webkit-font-smoothing: antialiased; cursor: default; -webkit-user-select: none; }',
    '#soft * { box-sizing: border-box; }',
    '#soft p { margin: 0; }',
    '#soft .num { font-variant-numeric: tabular-nums; }',
    '#soft [hidden] { display: none !important; }',
    '.s-head { flex: none; display: flex; align-items: center; }',
    '.s-ava { flex: none; border-radius: 50%; overflow: hidden; display: flex; align-items: center; justify-content: center; background-position: center; background-size: cover; }',
    '.s-who { flex: 1 1 0; min-width: 0; }',
    '.s-who small, .s-who b { display: block; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }',
    '.s-status { flex: none; display: flex; align-items: center; }',
    '.s-status .s-n { flex: none; display: flex; align-items: center; justify-content: center; line-height: 1; }',
    '.s-status .s-txt { flex: 1 1 0; min-width: 0; }',
    '.s-status .s-txt b, .s-status .s-txt span { display: block; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }',
    '.s-duty { flex: none; display: flex; align-items: center; white-space: nowrap; }',
    '.s-duty .s-dot { flex: none; border-radius: 50%; }',
    '.s-duty .duty-btn { margin-left: auto; flex: none; cursor: pointer; }',
    '.s-tasks { flex: 1 1 0; min-height: 0; display: flex; flex-direction: column; }',
    '.s-op { flex: none; display: flex; align-items: center; gap: 10px; white-space: nowrap; overflow: hidden; }',
    '.s-op b { flex: 1 1 0; min-width: 0; overflow: hidden; text-overflow: ellipsis; }',
    '.s-op em { flex: none; font-style: normal; }',
    '.s-wall { flex: 1 1 0; min-height: 0; display: flex; align-items: center; justify-content: center; }',
    '.s-grid { display: grid; --sz: 56px; grid-template-columns: repeat(var(--per, 7), var(--sz)); grid-auto-rows: var(--sz); }',
    '.s-cell { position: relative; display: flex; align-items: center; justify-content: center; font-size: max(16px, calc(var(--sz) * 0.36)); line-height: 1; letter-spacing: -0.02em; }',
    '.s-grid[data-tiny] .s-cell { font-size: 0; }',
    '.s-kinds { flex: none; text-align: center; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }',
    '.s-cells { flex: none; display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); }',
    '.s-cells > a { display: block; text-align: center; cursor: pointer; text-decoration: none; color: inherit; }',
    '.s-cells b { display: flex; align-items: center; justify-content: center; line-height: 1.1; }',
    '.s-cells span { display: block; white-space: nowrap; }',
    '.s-note { position: relative; display: inline-block; width: 30px; height: 36px; border: 3.5px solid currentColor; border-radius: 6px; }',
    '.s-note::before { content: ""; position: absolute; left: 4px; right: 4px; top: 6px; height: 3px; background: currentColor; box-shadow: 0 8px 0 currentColor, 0 16px 0 currentColor; border-radius: 2px; }',
    '.s-lock { position: relative; display: inline-block; width: 16px; height: 13px; margin-left: 6px; border-radius: 3px; background: currentColor; }',
    '.s-lock::before { content: ""; position: absolute; left: 3px; top: -9px; width: 6px; height: 8px; border: 2.5px solid currentColor; border-bottom: 0; border-radius: 6px 6px 0 0; }',
    '.s-rec { flex: none; display: flex; align-items: center; white-space: nowrap; }',
    '#soft .s-rec .deck-rec { display: flex; align-items: center; cursor: pointer; padding: 0; font: inherit !important; letter-spacing: 0; color: inherit; }',
    '#soft .s-rec .deck-rec i { border: 0; box-shadow: none; animation: none; }',
    '#soft .s-rec .deck-rec b { font-weight: inherit; }',
    '#soft .s-rec .deck-rec em { font-style: normal; }',
    '#soft .s-rec .deck-recap { flex: none; cursor: pointer; margin: 0; clip-path: none; font-family: inherit; letter-spacing: 0; }',
    '.s-rec .s-link { margin-left: auto; min-width: 0; overflow: hidden; text-overflow: ellipsis; }',
    '@keyframes s-pulse { 0%, 100% { opacity: 1; } 50% { opacity: 0.45; } }',
    '@keyframes s-bob { 0%, 100% { transform: translateY(0) rotate(0deg); } 50% { transform: translateY(-6px) rotate(-1.5deg); } }',
  ];

  // —— 苹果风：浅色毛玻璃卡、白色小块、系统字体、系统的绿红蓝 ——
  var apple = [
    '#soft { padding: 26px; gap: 16px; color: #1d1d1f; font-family: -apple-system, "SF Pro Text", "PingFang SC", sans-serif; background: linear-gradient(180deg, rgba(255,255,255,0.58), rgba(246,246,250,0.42)); box-shadow: inset 0 0 0 1px rgba(255,255,255,0.85); }',
    '.s-tile { background: rgba(255,255,255,0.66); border-radius: 30px; box-shadow: 0 1px 0 rgba(0,0,0,0.05), inset 0 0 0 1px rgba(255,255,255,0.8); }',
    '.s-head { gap: 20px; padding: 2px 4px 2px; }',
    '.s-ava { width: 88px; height: 88px; background-color: #8e8e93; background-image: linear-gradient(180deg, #b4b4bb, #7c7c84); color: #fff; font-size: 40px; font-weight: 600; box-shadow: 0 3px 10px rgba(0,0,0,0.18); }',
    '.s-who small { font-size: 19px; color: #86868b; font-weight: 500; }',
    '.s-who b { font-size: 37px; font-weight: 700; letter-spacing: -0.02em; line-height: 1.2; }',
    '.s-ring { position: relative; flex: none; width: 88px; height: 88px; }',
    '.s-ring svg { width: 88px; height: 88px; transform: rotate(-90deg); }',
    '.s-ring .s-ring-in { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; font-size: 22px; font-weight: 700; line-height: 1; }',
    '.s-ring .s-ring-in i { font-style: normal; font-size: 18px; font-weight: 500; color: #86868b; margin-top: 3px; transform: scale(0.8); }',
    '.s-status { gap: 22px; padding: 22px 26px; }',
    '.s-status .s-n { width: 78px; height: 78px; border-radius: 50%; color: #fff; font-size: 38px; font-weight: 700; background: linear-gradient(180deg, #5fe07f, #34c759); box-shadow: 0 6px 16px rgba(52,199,89,0.35); }',
    '.s-status small { display: block; font-size: 19px; font-weight: 600; color: #248a3d; }',
    '.s-status b { font-size: 40px; font-weight: 700; letter-spacing: -0.02em; line-height: 1.2; }',
    '.s-status .s-txt span { font-size: 19px; color: #86868b; }',
    '#soft[data-tone="bad"] .s-status .s-n { background: linear-gradient(180deg, #ff5a52, #ff3b30); box-shadow: 0 6px 16px rgba(255,59,48,0.35); }',
    '#soft[data-tone="bad"] .s-status small { color: #ff3b30; }',
    '#soft[data-tone="warn"] .s-status .s-n { background: linear-gradient(180deg, #ffb340, #ff9500); box-shadow: 0 6px 16px rgba(255,149,0,0.35); }',
    '#soft[data-tone="warn"] .s-status small { color: #c93400; }',
    '.s-duty { gap: 12px; padding: 14px 14px 14px 26px; font-size: 21px; }',
    '.s-duty .s-dot { width: 14px; height: 14px; background: #34c759; }',
    '.s-duty[data-off] .s-dot { background: none; border: 3px solid #aeaeb2; }',
    '.s-duty em { font-style: normal; color: #86868b; }',
    '.s-duty b { font-weight: 600; }',
    '.s-duty .duty-btn { background: rgba(0,122,255,0.12); color: #007aff; font-weight: 600; font-size: 21px; padding: 9px 26px; border-radius: 999px; }',
    '.s-duty[data-off] .duty-btn { background: #007aff; color: #fff; }',
    '.s-tasks { padding: 20px 20px 12px; gap: 10px; }',
    '.s-op { height: 44px; padding: 0 16px; border-radius: 14px; background: rgba(255,149,0,0.14); color: #c93400; font-size: 19px; font-weight: 600; }',
    '.s-op::before { content: ""; flex: none; width: 12px; height: 12px; border-radius: 50%; background: #ff9500; animation: s-pulse 1.2s ease-in-out infinite; }',
    '.s-op b { color: #1d1d1f; font-weight: 600; }',
    '.s-grid { gap: 12px; }',
    '.s-cell { border-radius: 24%; color: #fff; font-weight: 700; background: linear-gradient(180deg, #5fe07f, #34c759); box-shadow: 0 2px 5px rgba(52,199,89,0.35), inset 0 1px 0 rgba(255,255,255,0.5); }',
    '.s-cell[data-state="bad"] { background: linear-gradient(180deg, #ff6259, #ff3b30); box-shadow: 0 2px 5px rgba(255,59,48,0.4), inset 0 1px 0 rgba(255,255,255,0.5); }',
    '.s-cell[data-state="bad"]::after { content: "!"; position: absolute; right: -8px; top: -8px; width: 24px; height: 24px; border-radius: 50%; background: #fff; color: #ff3b30; font-size: 18px; font-weight: 800; display: flex; align-items: center; justify-content: center; box-shadow: 0 1px 4px rgba(0,0,0,0.25); }',
    '.s-cell[data-state="fixing"] { background: linear-gradient(180deg, #ffb340, #ff9500); box-shadow: 0 2px 5px rgba(255,149,0,0.4), inset 0 1px 0 rgba(255,255,255,0.5); animation: s-pulse 1.6s ease-in-out infinite; }',
    '.s-cell[data-state="partial"] { background: linear-gradient(180deg, #ffd84d, #ffcc00); color: #5c4a00; box-shadow: 0 2px 5px rgba(255,204,0,0.4), inset 0 1px 0 rgba(255,255,255,0.5); }',
    '.s-cell[data-state="paused"], .s-cell[data-state="unknown"] { background: linear-gradient(180deg, #c7c7cc, #aeaeb2); box-shadow: 0 2px 5px rgba(0,0,0,0.12), inset 0 1px 0 rgba(255,255,255,0.5); }',
    '.s-cell[data-state="paused"]::after { content: ""; position: absolute; right: -8px; top: -8px; width: 24px; height: 24px; border-radius: 50%; background: #fff linear-gradient(90deg, transparent 7px, #8e8e93 7px, #8e8e93 10px, transparent 10px, transparent 14px, #8e8e93 14px, #8e8e93 17px, transparent 17px) center / 24px 10px no-repeat; box-shadow: 0 1px 4px rgba(0,0,0,0.25); }',
    '.s-kinds { font-size: 19px; color: #86868b; }',
    '.s-kinds b { color: #1d1d1f; font-weight: 600; margin-left: 4px; }',
    '.s-cells { gap: 12px; }',
    '.s-cells > a { padding: 14px 2px 12px; border-radius: 26px; }',
    '.s-cells b { height: 42px; font-size: 36px; font-weight: 700; letter-spacing: -0.02em; color: #1d1d1f; }',
    '.s-cells a[data-tone="quiet"] b { color: #aeaeb2; }',
    '.s-cells a[data-tone="warn"] b { color: #ff9500; }',
    '.s-cells a[data-tone="accent"] b { color: #007aff; }',
    '.s-cells .deck-notebook b { color: #ff9500; }',
    '.s-cells span { font-size: 18px; color: #86868b; margin-top: 2px; }',
    '.s-rec { gap: 14px; padding: 12px 24px 12px 14px; border-radius: 999px; font-size: 23px; font-weight: 600; }',
    '#soft .s-rec .deck-rec { gap: 14px; }',
    '#soft .s-rec .deck-rec i { flex: none; width: 46px; height: 46px; border-radius: 50%; border: 3px solid #c7c7cc; display: flex; align-items: center; justify-content: center; }',
    '#soft .s-rec .deck-rec i::after { content: ""; width: 30px; height: 30px; border-radius: 50%; background: #ff3b30; transition: all 0.15s; }',
    '#soft .s-rec[data-rec] .deck-rec i::after { width: 20px; height: 20px; border-radius: 5px; animation: s-pulse 1.2s ease-in-out infinite; }',
    '#soft .s-rec[data-rec] .deck-rec b { color: #ff3b30; }',
    '#soft .s-rec .deck-rec em { font-size: 21px; color: #1d1d1f; }',
    '#soft .s-rec .deck-recap { font-size: 19px; font-weight: 600; color: #007aff; background: rgba(0,122,255,0.12); padding: 6px 16px; border-radius: 999px; }',
    '.s-rec .s-link { font-size: 19px; color: #86868b; font-weight: 400; }',
    '#soft[data-off]:not([data-tone="bad"]) .s-tile:not(.s-duty), #soft[data-off]:not([data-tone="bad"]) .s-head { opacity: 0.55; }',
  ];

  // —— Loopy：粉色毛玻璃卡、白色圆块、圆体字，Loopy 站在卡的右上角，状态是她说的话 ——
  var loopy = [
    '#soft { padding: 24px 26px 26px; gap: 15px; color: #6b2140; font-family: ui-rounded, "SF Pro Rounded", "PingFang SC", sans-serif; background: linear-gradient(180deg, rgba(255,214,227,0.86), rgba(255,188,210,0.78)); border: 5px solid rgba(255,255,255,0.95); }',
    // 这张图不能加 filter（阴影滤镜）：加了以后本地图片在这个网页内核里整张画不出来。
    '#soft-star { position: absolute; z-index: 5; pointer-events: none; object-fit: contain; animation: s-bob 3.6s ease-in-out infinite; transform-origin: 50% 100%; }',
    '.s-head { gap: 18px; height: 96px; padding: 0 240px 0 0; }',
    '.s-ava { width: 88px; height: 88px; background-color: #ff7fa8; border: 5px solid #fff; color: #fff; font-size: 38px; font-weight: 800; }',
    '.s-who small { font-size: 19px; color: #c06a8c; font-weight: 700; }',
    '.s-who b { font-size: 37px; font-weight: 800; line-height: 1.2; }',
    '.s-status { position: relative; gap: 18px; padding: 20px 26px; background: #fff; border-radius: 40px; box-shadow: 0 7px 0 #ffadc7; }',
    '.s-status::before { content: ""; position: absolute; top: -14px; right: 104px; width: 34px; height: 34px; background: #fff; transform: rotate(45deg); border-radius: 7px; }',
    '.s-status .s-n { font-size: 76px; font-weight: 900; color: #1faa6b; min-width: 84px; }',
    '.s-status small { display: inline-block; font-size: 18px; font-weight: 800; color: #fff; background: #1faa6b; border-radius: 999px; padding: 2px 15px; }',
    '.s-status b { font-size: 32px; font-weight: 800; color: #1faa6b; line-height: 1.3; margin-top: 2px; }',
    '.s-status .s-txt span { font-size: 19px; color: #b0557a; font-weight: 600; }',
    '#soft[data-tone="bad"] .s-status .s-n, #soft[data-tone="bad"] .s-status b { color: #e0356f; }',
    '#soft[data-tone="bad"] .s-status small { background: #e0356f; }',
    '#soft[data-tone="warn"] .s-status .s-n, #soft[data-tone="warn"] .s-status b { color: #e8791d; }',
    '#soft[data-tone="warn"] .s-status small { background: #e8791d; }',
    '.s-sync { flex: none; display: flex; align-items: center; gap: 12px; font-size: 19px; font-weight: 700; color: #b0557a; padding: 2px 6px 0; white-space: nowrap; }',
    '.s-sync .s-bar { flex: 1 1 0; height: 24px; border-radius: 12px; background: #fff; padding: 4px; }',
    '.s-sync .s-bar i { display: block; height: 100%; width: 0; border-radius: 8px; background: repeating-linear-gradient(-45deg, #ff7fa8 0 12px, #ff9dbd 12px 24px); transition: width 0.6s; }',
    '.s-sync b { color: #e0356f; font-size: 22px; }',
    '.s-duty { gap: 11px; padding: 9px 9px 9px 24px; background: rgba(255,255,255,0.72); border-radius: 999px; font-size: 21px; font-weight: 700; color: #b0557a; }',
    '.s-duty .s-dot { width: 14px; height: 14px; background: #3ecf8e; }',
    '.s-duty[data-off] .s-dot { background: none; border: 3px solid #d98aa9; }',
    '.s-duty em { font-style: normal; }',
    '.s-duty b { color: #6b2140; font-weight: 800; }',
    '.s-duty .duty-btn { background: #ff5c93; color: #fff; font-weight: 800; font-size: 21px; padding: 9px 26px; border-radius: 999px; box-shadow: 0 5px 0 #d93b74; margin-bottom: 5px; }',
    '.s-tasks { padding: 20px 20px 12px; gap: 10px; background: rgba(255,255,255,0.58); border-radius: 42px; }',
    '.s-op { height: 44px; padding: 0 18px; border-radius: 999px; background: #fff; color: #e8791d; font-size: 19px; font-weight: 800; }',
    '.s-op::before { content: ""; flex: none; width: 12px; height: 12px; border-radius: 50%; background: #e8791d; animation: s-pulse 1.2s ease-in-out infinite; }',
    '.s-op b { color: #6b2140; font-weight: 700; }',
    '.s-grid { gap: 11px; }',
    '.s-cell { border-radius: 50%; font-weight: 800; color: #e0356f; background: radial-gradient(circle at 26% 22%, #fff 0 10%, #ffe9f0 11% 100%); border: 3.5px solid #ff9dbd; }',
    '.s-cell[data-state="bad"] { background: #e0356f; border-color: #fff; color: #fff; box-shadow: 0 0 0 5px rgba(224,53,111,0.3); animation: s-pulse 1s ease-in-out infinite; }',
    '.s-cell[data-state="fixing"] { background: #ffd9a8; border-color: #e8791d; color: #b3540a; animation: s-pulse 1.6s ease-in-out infinite; }',
    '.s-cell[data-state="partial"] { background: #fff2b8; border-color: #f0c23a; color: #8a6a00; }',
    '.s-cell[data-state="paused"], .s-cell[data-state="unknown"] { background: #f3e6ec; border-color: #d9c2cd; border-style: dashed; color: #b79aa8; }',
    '.s-kinds { font-size: 19px; color: #b0557a; font-weight: 700; }',
    '.s-kinds b { color: #6b2140; margin-left: 4px; }',
    '.s-cells { gap: 11px; padding-bottom: 5px; }',
    '.s-cells > a { background: #fff; border-radius: 32px; padding: 13px 2px 11px; box-shadow: 0 5px 0 #ffadc7; }',
    '.s-cells b { height: 42px; font-size: 37px; font-weight: 900; color: #e0356f; }',
    '.s-cells a[data-tone="quiet"] b { color: #f0b3c8; }',
    '.s-cells span { font-size: 18px; color: #b0557a; font-weight: 700; margin-top: 2px; }',
    '.s-rec { gap: 12px; padding: 8px 26px 8px 8px; background: #fff; border-radius: 999px; box-shadow: 0 5px 0 #ffadc7; margin-bottom: 5px; font-size: 24px; font-weight: 800; color: #e0356f; }',
    '#soft .s-rec .deck-rec { gap: 14px; }',
    '#soft .s-rec .deck-rec i { position: relative; flex: none; width: 62px; height: 62px; border-radius: 50%; background: #ffe3ec; overflow: hidden; }',
    '#soft .s-rec .deck-rec i img { position: absolute; width: 142px; height: 142px; left: -36px; top: -12px; }',
    '#soft .s-rec[data-rec] .deck-rec i { box-shadow: 0 0 0 5px #e0356f; animation: s-pulse 1.2s ease-in-out infinite; }',
    '#soft .s-rec .deck-rec em { font-size: 21px; color: #6b2140; }',
    '#soft .s-rec .deck-recap { font-size: 19px; font-weight: 800; color: #fff; background: #ff5c93; padding: 6px 16px; border-radius: 999px; }',
    '.s-rec .s-link { font-size: 19px; color: #c06a8c; font-weight: 700; }',
    '#soft[data-off]:not([data-tone="bad"]) .s-tasks, #soft[data-off]:not([data-tone="bad"]) .s-cells, #soft[data-off]:not([data-tone="bad"]) .s-sync { opacity: 0.6; }',
  ];

  var style = document.createElement('style');
  style.textContent = base.concat(skin === 'loopy' ? loopy : apple).concat(D.css ? [String(D.css)] : []).join('\n');
  document.documentElement.appendChild(style);
  document.documentElement.setAttribute('data-skin', skin);

  // —— 画卡 ——
  var soft = make('div'); soft.id = 'soft'; soft.setAttribute('data-tone', 'ok');
  var ring = skin === 'apple'
    ? '<div class="s-ring"><svg viewBox="0 0 88 88"><circle cx="44" cy="44" r="37" fill="none" stroke="rgba(0,0,0,0.08)" stroke-width="8"/><circle class="s-arc" cx="44" cy="44" r="37" fill="none" stroke="#34c759" stroke-width="8" stroke-linecap="round" stroke-dasharray="0 233"/></svg><div class="s-ring-in"><span class="num s-rate">--</span><i>同步率</i></div></div>'
    : '';
  soft.innerHTML =
    '<div class="s-head"><div class="s-ava"></div><div class="s-who"><small>操作员</small><b></b></div>' + ring + '</div>'
    + '<div class="s-status' + (skin === 'apple' ? ' s-tile' : '') + '"><div class="s-n num"></div><div class="s-txt"><small></small><b></b><span></span></div></div>'
    + (skin === 'loopy' ? '<div class="s-sync"><span>同步率</span><div class="s-bar"><i></i></div><b class="num s-rate">--</b><span class="num s-next"></span></div>' : '')
    + '<div class="s-duty' + (skin === 'apple' ? ' s-tile' : '') + '"><i class="s-dot"></i><b class="s-on"></b><em></em><b class="num s-time"></b><span class="duty-btn">下班</span></div>'
    + '<div class="s-tasks' + (skin === 'apple' ? ' s-tile' : '') + '"><div class="s-op" hidden><span></span><b></b><em class="num"></em></div><div class="s-wall"><div class="s-grid"></div></div><p class="s-kinds num"></p></div>'
    + '<div class="s-cells">'
    + '<a class="deck-notebook' + (skin === 'apple' ? ' s-tile' : '') + '"><b><i class="s-note"></i><i class="s-lock" hidden></i></b><span>随手记</span></a>'
    + '<a class="deck-meeting' + (skin === 'apple' ? ' s-tile' : '') + '" data-tone="quiet"><b class="num">0</b><span>会议纪要</span></a>'
    + '<a class="deck-todo' + (skin === 'apple' ? ' s-tile' : '') + '" data-tone="quiet"><b class="num">0</b><span>待办</span></a>'
    + '<a class="deck-daily' + (skin === 'apple' ? ' s-tile' : '') + '" data-tone="quiet"><b class="num">0</b><span>每日总结</span></a>'
    + '</div>'
    + '<div class="s-rec' + (skin === 'apple' ? ' s-tile' : '') + '"><span class="deck-rec"><i></i><b>录音</b><em class="num"></em></span><span class="deck-recap" hidden></span><span class="s-link num"></span></div>';
  hero.appendChild(soft);

  var star = null;
  if (skin === 'loopy') {
    // decoding = sync：图片当场解码当场画。默认是“先空着、解完码再补画”，离屏出图时常常等不到补画那一下，图就是空的。
    star = document.createElement('img'); star.id = 'soft-star'; star.alt = ''; star.decoding = 'sync';
    var box = D.star || { x: W - 150, y: 0, w: 150, h: 150 };
    star.style.cssText = 'left:' + box.x * K + 'px;top:' + box.y * K + 'px;width:' + box.w * K + 'px;height:' + box.h * K + 'px;';
    hero.appendChild(star);
    if (images.mic) { var mic = document.createElement('img'); mic.alt = ''; mic.decoding = 'sync'; mic.src = images.mic; soft.querySelector('.deck-rec i').appendChild(mic); }
  }

  var part = {
    ava: soft.querySelector('.s-ava'), name: soft.querySelector('.s-who b'), role: soft.querySelector('.s-who small'),
    arc: soft.querySelector('.s-arc'), rates: soft.querySelectorAll('.s-rate'), next: soft.querySelector('.s-next'), bar: soft.querySelector('.s-bar i'),
    n: soft.querySelector('.s-n'), small: soft.querySelector('.s-txt small'), big: soft.querySelector('.s-txt b'), sub: soft.querySelector('.s-txt span'),
    duty: soft.querySelector('.s-duty'), on: soft.querySelector('.s-on'), dutyWord: soft.querySelector('.s-duty em'), time: soft.querySelector('.s-time'), dutyBtn: soft.querySelector('.duty-btn'),
    op: soft.querySelector('.s-op'), wall: soft.querySelector('.s-wall'), grid: soft.querySelector('.s-grid'), kinds: soft.querySelector('.s-kinds'),
    memoLock: soft.querySelector('.s-lock'), meeting: soft.querySelector('.deck-meeting'), todo: soft.querySelector('.deck-todo'), daily: soft.querySelector('.deck-daily'),
    rec: soft.querySelector('.s-rec'), recTime: soft.querySelector('.deck-rec em'), recWord: soft.querySelector('.deck-rec b'), recap: soft.querySelector('.s-rec .deck-recap'), link: soft.querySelector('.s-link'),
  };

  // —— 上下班：状态由程序通过 __deckDuty 给（deck.js 也在收，这里接着往下传） ——
  var duty = { on: false, closed: 0, since: 0, missing: false };
  var oldDuty = window.__deckDuty;
  window.__deckDuty = function (on, closed, sinceMs, missing) {
    duty = { on: !!on, closed: closed || 0, since: sinceMs || Date.now(), missing: !!missing };
    if (oldDuty) { try { oldDuty(on, closed, sinceMs, missing); } catch (error) { errors.push('上下班状态没传下去：' + error.message); } }
    paintDuty(); paint();
  };
  function paintDuty() {
    var seconds = duty.closed + (duty.on ? Math.max(0, Math.floor((Date.now() - duty.since) / 1000)) : 0);
    if (duty.on) part.duty.removeAttribute('data-off'); else part.duty.setAttribute('data-off', '');
    if (duty.on) soft.removeAttribute('data-off'); else soft.setAttribute('data-off', '');
    part.on.textContent = duty.on ? '在线' : '离开中';
    part.dutyBtn.textContent = duty.on ? '下班' : '上班';
    if (!duty.on && !seconds && duty.missing) { part.dutyWord.textContent = '有一段没按下班'; part.time.textContent = ''; return; }
    part.dutyWord.textContent = '今日已工作';
    part.time.textContent = two(seconds / 3600) + ':' + two(seconds % 3600 / 60) + ':' + two(seconds % 60);
  }

  // 点在哪：只有“上班 / 下班”这颗按钮在这里认，别的交给程序按类名认（随手记、会议纪要、待办、每日总结、录音、回顾）。
  window.__deckHit = function (x, y) {
    var node = document.elementFromPoint(x, y);
    return node && node.closest && node.closest('#soft .duty-btn') ? 'duty' : '';
  };

  // —— 任务格子：区域大小固定，按任务数算出每行几个、每个多大 ——
  var gridKey = '', lastFit = null;
  function fitGrid() {
    var total = part.grid.children.length;
    var width = part.wall.clientWidth, height = part.wall.clientHeight;
    if (!total || width < 40 || height < 20) return;
    var gap = skin === 'loopy' ? 11 : 12, cap = 68, best = null;
    for (var per = 3; per <= 30; per += 1) {
      var rows = Math.ceil(total / per);
      var size = Math.min((width - gap * (per - 1)) / per, (height - gap * (rows - 1)) / rows, cap);
      // 差不多大（差 3 像素以内）时取每行更多的排法：更宽、更扁，把一行占满，不会排成又窄又高的一柱。
      if (size > 0 && (!best || size >= best.size - 3)) best = { size: size, per: Math.min(per, total), rows: rows };
    }
    if (!best) return;
    var size = Math.floor(best.size * 10) / 10;
    part.grid.style.setProperty('--sz', size + 'px');
    part.grid.style.setProperty('--per', best.per);
    if (size < 28) part.grid.setAttribute('data-tiny', ''); else part.grid.removeAttribute('data-tiny');
    lastFit = { size: size, per: best.per, rows: best.rows, total: total, width: width, height: height };
  }
  window.__fitWall = fitGrid;
  window.addEventListener('resize', fitGrid);

  function count(node) { var value = parseInt(text(node), 10); return Number.isFinite(value) ? value : 0; }
  function setCell(cell, source) {
    if (!source) return;
    var value = count(source.querySelector('.readout-number'));
    cell.setAttribute('data-tone', value > 0 ? (source.getAttribute('data-tone') || 'warn') : 'quiet');
    cell.querySelector('b').textContent = String(value);
  }

  // —— 把藏起来的那一套上的字和数抄过来 ——
  var avatarKey = null, starKey = null;
  function paint() {
    var tone = hero.getAttribute('data-tone') || 'ok';
    soft.setAttribute('data-tone', tone);

    // 名字和头像
    var name = text($('badge-name')) || '操作员';
    part.name.textContent = name;
    var img = $('badge-img'), src = img ? img.getAttribute('src') || '' : '';
    var key = src && src.indexOf('data:image/svg') !== 0 ? src : 'letter:' + name.slice(0, 1);
    if (key !== avatarKey) {
      avatarKey = key;
      if (key.indexOf('letter:') === 0) { part.ava.style.backgroundImage = ''; part.ava.textContent = name.slice(0, 1); }
      else { part.ava.textContent = ''; part.ava.style.backgroundImage = 'url("' + src + '")'; }
    }

    // 同步率和刷新倒计时
    var rate = text($('dr-rate')), rateValue = parseFloat(rate) || 0;
    Array.prototype.forEach.call(part.rates, function (node) { node.textContent = skin === 'apple' ? Math.round(rateValue) + '%' : rate; });
    if (part.arc) {
      part.arc.setAttribute('stroke-dasharray', (232.5 * Math.min(100, rateValue) / 100).toFixed(1) + ' 233');
      part.arc.setAttribute('stroke', rateValue >= 80 ? '#34c759' : rateValue >= 50 ? '#ff9500' : '#ff3b30');
    }
    if (part.bar) part.bar.style.width = Math.max(0, Math.min(100, rateValue)) + '%';
    var left = text($('dr-count'));
    var linked = text($('rail-foot')).indexOf('LINK OK') === 0;
    var nextText = /\d/.test(left) ? left + ' 后刷新' : '';
    if (part.next) part.next.textContent = nextText;
    part.link.textContent = linked ? (skin === 'loopy' ? '已连接' : '已连接' + (nextText ? ' · ' + nextText : '')) : '等待连接';

    // 状态：数字、小标签、一句话、一行原因
    var small = text($('tc-small')), big = text($('tc-big')), shown = count($('tc-count'));
    var total = part.grid.children.length || document.querySelectorAll('#wall .hex').length;
    var cute = skin === 'loopy';
    part.small.textContent = small;
    if (tone === 'bad') { part.n.textContent = cute ? two(shown) : String(shown); part.big.textContent = cute ? '有 ' + shown + ' 个任务出错啦' : shown + ' 个任务异常'; }
    else if (big === '维修') { part.n.textContent = cute ? two(shown) : String(shown); part.big.textContent = cute ? '正在修 ' + shown + ' 个任务' : '正在修 ' + shown + ' 个任务'; }
    else if (big === '等你') { part.n.textContent = cute ? two(shown) : String(shown); part.big.textContent = cute ? '有 ' + shown + ' 件事等你哦' : shown + ' 件事等你处理'; }
    else if (!small) { part.n.textContent = '…'; part.big.textContent = '正在读取任务'; }
    else if (!total) { part.n.textContent = cute ? '00' : '0'; part.big.textContent = '还没有任务'; }
    else { part.n.textContent = cute ? two(total) : String(total); part.big.textContent = '全部正常'; }
    part.small.hidden = !small;
    var why = q('.deck-why'), whyText = why && !why.hidden ? text(why.children[0]) + (text(why.children[1]) ? '  ' + text(why.children[1]) : '') : '';
    part.sub.textContent = whyText || (!small ? '' : !total ? '这台电脑上建了自动任务，会自己出现在这里' : tone === 'ok' ? (cute ? total + ' 个任务都在好好跑' : total + ' 个任务在运行，没发现异常') : '共 ' + total + ' 个任务');

    // 右上角的图：自带的 Loopy 皮肤各种状态都用原版 Loopy 这一张（2026-12-03 定：不用换装的那几张）；自己做的皮肤可以给每种状态配不同的图。
    if (star) {
      var face = tone === 'bad' ? 'bad' : big === '维修' ? 'fixing' : big === '等你' ? 'waiting' : !duty.on ? 'off' : 'ok';
      if (face !== starKey && images[face]) { starKey = face; star.src = images[face]; }
    }

    // 正在修的小条
    var op = q('.deck-op');
    if (op && !op.hidden) {
      part.op.hidden = false;
      part.op.children[0].textContent = text(op.children[1]); part.op.children[1].textContent = text(op.children[2]); part.op.children[2].textContent = text(op.children[3]);
    } else part.op.hidden = true;

    // 任务格子
    var cells = Array.prototype.slice.call(document.querySelectorAll('#wall .hex'));
    var signature = cells.map(function (cell) { return text(cell) + ':' + (cell.getAttribute('data-state') || ''); }).join('|') + '#' + (part.op.hidden ? 0 : 1);
    if (signature !== gridKey) {
      gridKey = signature;
      part.grid.replaceChildren.apply(part.grid, cells.map(function (cell) {
        var node = make('div', 's-cell num');
        node.setAttribute('data-state', cell.getAttribute('data-state') || 'unknown');
        node.textContent = String(parseInt(text(cell), 10) || text(cell)).padStart(2, '0');
        return node;
      }));
      fitGrid();
    }
    var kinds = $('kinds');
    if (kinds && part.kinds.getAttribute('data-src') !== kinds.innerHTML) { part.kinds.setAttribute('data-src', kinds.innerHTML); part.kinds.innerHTML = kinds.innerHTML; }

    // 四格
    part.memoLock.hidden = !window.__memoLocked;
    var meetings = Number(window.__meetingCount) || 0;
    part.meeting.setAttribute('data-tone', meetings ? 'warn' : 'quiet'); part.meeting.querySelector('b').textContent = String(meetings);
    if (text(part.meeting.children[1]) !== '会议纪要') part.meeting.children[1].textContent = '会议纪要';
    setCell(part.todo, q('#stats > .deck-todo') || q('#stats > .readout:nth-child(2)'));
    setCell(part.daily, q('#stats > .deck-daily') || q('#stats > .readout:nth-child(1)'));

    // 录音和回顾
    var rail = q('.rail-bottom'), recording = !!(rail && rail.hasAttribute('data-rec'));
    if (recording) part.rec.setAttribute('data-rec', ''); else part.rec.removeAttribute('data-rec');
    part.recWord.textContent = recording ? '录音中' : '录音';
    part.recTime.textContent = recording ? text(q('.rail-bottom > .deck-rec em')) : '';
    var chip = q('.rail-bottom > .deck-recap');
    part.recap.hidden = !chip || chip.hidden;
    if (chip && !chip.hidden) part.recap.textContent = text(chip);
    part.link.hidden = recording && !part.recap.hidden;

    if (duty.on) paintDuty();
  }
  // deck.js 里这两个函数是按类名找第一格来改的，会改到这张卡的格子上（把“会议纪要”四个字改成数字）。这里接过来，统一由 paint 画。
  window.__meetingPaint = function () { paint(); };
  window.__memoPaint = function () { paint(); };
  setInterval(paint, 500);
  var oldRec = window.__deckRec;
  window.__deckRec = function (on, sinceMs) { if (oldRec) oldRec(on, sinceMs); paint(); };
  paintDuty(); paint();

  // 给出图自检用：报告内容有没有排不下、任务格子排成了什么样。
  window.__deckReport = function () {
    function rect(node) { if (!node) return null; var r = node.getBoundingClientRect(); return { x: Math.round(r.left / K * 10) / 10, y: Math.round(r.top / K * 10) / 10, w: Math.round(r.width / K * 10) / 10, h: Math.round(r.height / K * 10) / 10 }; }
    function spill(node) { return node ? Math.max(0, node.scrollHeight - node.clientHeight) + Math.max(0, node.scrollWidth - node.clientWidth) : null; }
    paint();
    var squeezed = Array.prototype.filter.call(soft.querySelectorAll('.s-duty, .s-rec, .s-sync, .s-head'), function (node) { return node.scrollWidth > node.clientWidth + 1; }).map(function (node) { return node.className.split(' ')[0]; });
    if (squeezed.length) errors.push('这几行排不下：' + squeezed.join('、'));
    if (star && !(star.naturalWidth > 0)) errors.push('Loopy 的图没有显示出来：' + star.getAttribute('src'));
    // 每个能点的地方，从它正中间点下去，最上面那一层是不是它自己（有没有被别的东西盖住）。和程序认点击用的是同一套办法。
    var blocked = [['上下班按钮', '.duty-btn'], ['录音', '.deck-rec'], ['随手记', '.deck-notebook'], ['会议纪要', '.deck-meeting'], ['待办', '.deck-todo'], ['每日总结', '.deck-daily']].filter(function (pair) {
      var node = soft.querySelector(pair[1]), r = node.getBoundingClientRect();
      var top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
      return !(top && top.closest && top.closest(pair[1]) === node);
    }).map(function (pair) { return pair[0]; });
    if (blocked.length) errors.push('这几处点不到：' + blocked.join('、'));
    return JSON.stringify({
      errors: errors, skin: skin, size: { w: W, h: H }, card: card,
      star: star ? { loaded: star.naturalWidth > 0, box: rect(star) } : null,
      content_overflow_px: spill(soft),
      readouts_overflow_px: spill(soft.querySelector('.s-cells')),
      wall: rect(part.wall), grid: lastFit,
      readouts: rect(soft.querySelector('.s-cells')), footer: rect(part.rec),
    });
  };
})();
