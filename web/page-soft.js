// 完整页面跟着皮肤走（苹果风、Loopy，以及用它们做底的自定义皮肤）。
// 完整页面的样式是按 EVA 写的：黑底、橙线、直角、切角。这里不重写一份，而是把那份样式里写死的颜色换成变量，
// 再把变量换成这个皮肤的颜色，最后盖一层：去掉扫描线和蜂巢底纹、不放开机动画、直角和切角改成圆角。
// 页面上的内容、按钮、数据一处不动。
(function () {
  var D = window.DECK_DESIGN || {};
  if (D.layer !== 'soft') return;
  var loopy = D.skin === 'loopy';
  var sheet = document.querySelector('style');
  if (sheet) {
    sheet.textContent = sheet.textContent
      .replace(/#000000\b|#000\b/gi, 'var(--black)')
      .replace(/#(2b241b|2a2118|17120c|050403|1c1815|171514|151210|141008|140a02|121110|100c08|0b0a0a|0b0703|1a1200|3a2a12|4a433c|5a5148)\b/gi, 'var(--panel-2)')
      .replace(/#(1a0000|140303)\b/gi, 'var(--red-soft)')
      .replace(/#fff\b|#ffffff\b|#d9cdbb\b/gi, 'var(--fg)')
      .replace(/rgba\(\s*255,\s*122,\s*26,/g, 'rgba(var(--acc-rgb),')
      .replace(/rgba\(\s*61,\s*255,\s*122,/g, 'rgba(var(--green-rgb),')
      .replace(/rgba\(\s*255,\s*31,\s*31,/g, 'rgba(var(--red-rgb),')
      .replace(/rgba\(\s*255,\s*194,\s*26,/g, 'rgba(var(--amber-rgb),')
      .replace(/rgba\(\s*(244,\s*23[0-9],\s*2[0-9]{2}|255,\s*255,\s*255),/g, 'rgba(var(--ink-rgb),')
      .replace(/rgba\(\s*(20|30|6|10|11|12),\s*[0-9]{1,2},\s*[0-9]{1,2},\s*0?\.[5-9][0-9]*\)/g, 'var(--fg)');
  }
  var vars = loopy
    ? '--black:#fff3f7;--panel:#ffffff;--panel-2:#ffe9f0;--orange:#e0356f;--orange-dim:rgba(224,53,111,0.3);--acc-rgb:224,53,111;--amber:#e8791d;--amber-rgb:232,121,29;--red:#d81e4a;--red-rgb:216,30,74;--red-soft:#ffe1e8;--green:#1faa6b;--green-rgb:31,170,107;--cyan:#b0557a;--fg:#6b2140;--ink-rgb:107,33,64;--muted:#b0557a;--faint:#e3a9c0;--round:22px;'
      + '--serif:ui-rounded,"SF Pro Rounded","PingFang SC",sans-serif;--cond:ui-rounded,"SF Pro Rounded","PingFang SC",sans-serif;--text:ui-rounded,"SF Pro Rounded","PingFang SC",sans-serif;'
    : '--black:#f5f5f7;--panel:#ffffff;--panel-2:#ececf0;--orange:#007aff;--orange-dim:rgba(0,0,0,0.14);--acc-rgb:0,122,255;--amber:#ff9500;--amber-rgb:255,149,0;--red:#ff3b30;--red-rgb:255,59,48;--red-soft:#ffe5e3;--green:#34c759;--green-rgb:52,199,89;--cyan:#007aff;--fg:#1d1d1f;--ink-rgb:29,29,31;--muted:#6e6e73;--faint:#aeaeb2;--round:16px;'
      + '--serif:-apple-system,"SF Pro Display","PingFang SC",sans-serif;--cond:-apple-system,"SF Pro Text","PingFang SC",sans-serif;--text:-apple-system,"SF Pro Text","PingFang SC",sans-serif;';
  var css = [
    ':root { color-scheme: light !important; ' + vars + ' --hazard: linear-gradient(var(--orange), var(--orange)); --hazard-red: linear-gradient(var(--red), var(--red)); }',
    'html, body { background: var(--black) !important; background-image: none !important; -webkit-font-smoothing: antialiased; }',
    'body::before, body::after { display: none !important; }',
    '#boot { display: none !important; }',
    // 直角和切角改成圆角：切角是用 clip-path 切出来的，统一去掉。
    '* { clip-path: none !important; letter-spacing: 0 !important; text-shadow: none !important; }',
    '.cond, .sec-en, .sec-no { text-transform: none !important; }',
    '.hex { border-radius: ' + (loopy ? '50%' : '24%') + ' !important; height: var(--hex-w, 56px) !important; }',
    '.block, .project, .item, .notice, .hero, .frame, .hero-in, .plate, .badge-photo, .badge-photo img, .readouts, .readout, .ctl, .ctl button, button, input, textarea, details, summary, .why li, .log-row, .memo, .card { border-radius: var(--round) !important; }',
    '.badge-photo img { filter: none !important; }',
    '.scan-clip, .plate-lines, .hatch, .screw, .decal, .leader, .bolt, .rail-lamp, .rail-ticks, .rail-hazard { display: none !important; }',
    '.tc-big, .tc-count, .badge-name, h1, h2 { transform: none !important; font-weight: ' + (loopy ? '900' : '700') + ' !important; }',
  ];
  css.push('.hero, .frame, .hero-in, .plate { background: var(--panel) !important; }');
  css.push('.hero { border: 1px solid var(--orange-dim) !important; overflow: hidden; }');
  css.push('.frame, .hero-in { padding: 0 !important; border: 0 !important; }');
  css.push('.rail-top { background: var(--panel-2) !important; } .rail-top .rail-tag { background: var(--orange) !important; color: #fff !important; }');
  css.push('.hero::before, .hero::after, .frame::before, .frame::after, .hero-in::before, .hero-in::after, .dr-en, #tc-en, .badge-code { display: none !important; }');
  css.push('.hex { aspect-ratio: 1 / 1; height: auto !important; line-height: 1 !important; display: inline-flex !important; align-items: center; justify-content: center; }');
  // EVA 自己的东西不带进别的皮肤：英文跑马灯、同步率波形线、英文小标签、闪烁和抖动。
  css.push('.ticker, .dr-canvas, .sec-en, .readout-code, .stripe { display: none !important; }');
  css.push('.masthead { border: 0 !important; background: none !important; } .mast-row { border: 0 !important; }');
  css.push('.tc-big, .readout-number, .hex, .sec-no { animation: none !important; filter: none !important; }');
  css.push('.tc-big { font-size: clamp(54px, 9vw, 84px) !important; letter-spacing: -0.02em !important; }');
  css.push('.sec-no { border-radius: 14px !important; color: #fff !important; }');
  css.push('.rail-top { gap: 12px; } .rail-top .dr-rate { margin-left: auto !important; }');
  // 任务格子和卡片上是同一个样子：不再是错开的蜂窝，一行行排整齐。
  css.push('.wall { gap: 8px !important; } .wall-row { margin: 0 !important; gap: 8px !important; }');
  css.push('.hex { width: 42px !important; height: 42px !important; font-family: var(--cond) !important; font-size: 14px !important; font-weight: 700 !important; box-sizing: border-box; }');
  css.push('.hex:hover { transform: scale(1.1) !important; }');
  if (loopy) {
    // Loopy：白底粉圈粉字，和卡片上的小圆圈一样。
    css.push('.hex, .hex[data-lit="0"], .hex[data-lit="1"] { background: #fff !important; border: 3px solid #ff9bbb !important; color: #e0356f !important; box-shadow: inset 0 -3px 0 rgba(255,155,187,0.25); }');
    css.push('.hex[data-state="bad"] { background: #e0356f !important; border-color: #b81f55 !important; color: #fff !important; }');
    css.push('.hex[data-state="fixing"] { background: #ffe9c7 !important; border-color: #f0a030 !important; color: #a8640a !important; }');
    css.push('.hex[data-state="partial"] { background: #fff6d6 !important; border-color: #e6c14a !important; color: #8a6a00 !important; }');
    css.push('.hex[data-state="paused"], .hex[data-state="unknown"] { background: #f3e6ec !important; border: 3px dashed #d9c2cd !important; color: #b79aa8 !important; box-shadow: none; }');
    css.push('.tc-big { color: #1faa6b !important; } #hero[data-state="bad"] .tc-big, .hero.alert .tc-big { color: var(--red) !important; }');
    css.push('.loopy-star { position: absolute; right: 6px; top: -6px; width: 150px; height: 150px; object-fit: contain; pointer-events: none; z-index: 2; }');
    css.push('.readout-number { color: var(--orange) !important; }');
  } else {
    // 苹果风：绿色圆角方块白字，和卡片上的一样。
    css.push('.hex, .hex[data-lit="0"], .hex[data-lit="1"] { background: linear-gradient(180deg, #5fe07f, #34c759) !important; color: #fff !important; box-shadow: 0 2px 5px rgba(52,199,89,0.3), inset 0 1px 0 rgba(255,255,255,0.5); }');
    css.push('.hex[data-state="bad"] { background: linear-gradient(180deg, #ff6259, #ff3b30) !important; }');
    css.push('.hex[data-state="fixing"] { background: linear-gradient(180deg, #ffb340, #ff9500) !important; }');
    css.push('.hex[data-state="partial"] { background: linear-gradient(180deg, #ffd84d, #ffcc00) !important; color: #5c4a00 !important; }');
    css.push('.hex[data-state="paused"], .hex[data-state="unknown"] { background: linear-gradient(180deg, #c7c7cc, #aeaeb2) !important; box-shadow: none; }');
  }
  if (D.pageCss) css.push(String(D.pageCss));
  var style = document.createElement('style');
  style.textContent = css.join('\n');
  document.documentElement.appendChild(style);
  document.documentElement.setAttribute('data-skin', D.skin || 'apple');
  // “OPERATOR · 操作员”只留中文；Loopy 皮肤把 Loopy 请到这一页的右上角（和卡片上是同一张图）。
  function tidy() {
    var role = document.querySelector('.badge-role');
    if (role && /OPERATOR/.test(role.textContent)) role.textContent = '操作员';
    var body = document.querySelector('.hero-body'), star = D.images && D.images.ok;
    if (loopy && body && star && !body.querySelector('.loopy-star')) { var img = document.createElement('img'); img.className = 'loopy-star'; img.alt = ''; img.src = star; body.appendChild(img); }
  }
  tidy(); document.addEventListener('DOMContentLoaded', tidy);

  // 样式里还有一些零散写死的深色底（各种近黑的半透明色），换变量换不干净。这里在页面画好后再扫一遍：
  // 底色还是深色的改成浅色小块，字还是浅色的改成这个皮肤的字色。页面内容一变就再扫一次（最多每半秒一次）。
  function parts(color) { var m = /rgba?\(([^)]+)\)/.exec(color || ''); if (!m) return null; var n = m[1].split(',').map(parseFloat); return { r: n[0], g: n[1], b: n[2], a: n.length > 3 ? n[3] : 1 }; }
  function light(c) { return 0.299 * c.r + 0.587 * c.g + 0.114 * c.b; }
  function sweep() {
    Array.prototype.forEach.call(document.body.querySelectorAll('*'), function (node) {
      if (node.closest('#boot') || node.tagName === 'CANVAS' || node.tagName === 'svg' || node.closest('svg')) return;
      var cs = getComputedStyle(node), bg = parts(cs.backgroundColor), fg = parts(cs.color);
      if (bg && bg.a > 0.3 && light(bg) < 70) node.style.setProperty('background-color', 'var(--panel-2)', 'important');
      if (fg && fg.a > 0.3 && light(fg) > 215) node.style.setProperty('color', 'var(--fg)', 'important');
    });
  }
  var due = null;
  function later() { if (due) return; due = setTimeout(function () { due = null; sweep(); }, 500); }
  sweep(); later();
  new MutationObserver(later).observe(document.body, { childList: true, subtree: true });
})();
