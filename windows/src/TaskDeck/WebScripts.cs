namespace TaskDeck;

// 注入网页的几段脚本。
static class WebScripts
{
    // 网页原本从 Claude 的数据库读数据；这里换成由本程序直接塞数据进去。和苹果版 bridge 一字不差。
    // 前面多垫一小段：苹果版网页用 webkit.messageHandlers.<名字>.postMessage 找宿主，Windows 上转给 WebView2 的消息通道。
    public const string Bridge = """
    (function () {
      function handler(name) { return { postMessage: function (m) { try { window.chrome.webview.postMessage({ type: 'host', handler: name, body: m }); } catch (e) {} } }; }
      var pendingWaiting = {}, waitingSeq = 0;
      window.chrome.webview.addEventListener('message', function (event) {
        var m = event.data;
        if (!m || m.type !== 'waitingResult' || !pendingWaiting[m.id]) return;
        var p = pendingWaiting[m.id]; delete pendingWaiting[m.id];
        if (m.ok) p.resolve(true); else p.reject(new Error(m.error || '保存失败'));
      });
      window.webkit = { messageHandlers: { taskdeck: handler('taskdeck'), todo: handler('todo'), setup: handler('setup'),
        taskdeckWaiting: { postMessage: function (m) {
          return new Promise(function (resolve, reject) {
            var id = ++waitingSeq;
            pendingWaiting[id] = { resolve: resolve, reject: reject };
            try { window.chrome.webview.postMessage({ type: 'waiting', id: id, body: m }); }
            catch (e) { delete pendingWaiting[id]; reject(e); }
          });
        } }
      } };
    })();
    (function () {
      var listeners = [], snap = null;
      window.__repairText = function (action) {
        var name = /^叫 (.+) 来修$/.exec(action || '');
        return (name ? name[1] : window.__aiName || 'AI') + ' 正在修';
      };
      function wrap(data) { return { exists: true, data: function () { return data; } }; }
      window.__push = function (data) { snap = data; window.__lastSnap = data; listeners.forEach(function (cb) { try { cb(wrap(data)); } catch (error) {} }); };
      window.claude = { use: function () { return Promise.resolve({
        collection: function () { return { onSnapshot: function (cb) { setTimeout(function () { cb({ docs: [] }); }, 0); } }; },
        doc: function (path) { return { __path: path,
          onSnapshot: function (cb) { listeners.push(cb); if (snap) setTimeout(function () { cb(wrap(snap)); }, 0); },
          set: function (data) {
            var path = this.__path || '';
            if (path.indexOf('requests/') === 0 && window.webkit && webkit.messageHandlers && webkit.messageHandlers.taskdeck) {
              webkit.messageHandlers.taskdeck.postMessage({ type: 'request', id: path.slice(9), data: data });
              return Promise.resolve();
            }
            return Promise.reject({ code: '本机版只能看' });
          }
        }; }
      }); } };
    })();
    """;

    static string Read(string name) => File.ReadAllText(Path.Combine(Paths.WebDir, name));
    public static string SoftJs() => Read("deck-soft.js");
    public static string PageSoftJs() => Read("page-soft.js");

    // 工卡页面要注入的网页层脚本：deck.js，软皮肤（苹果风、Loopy）后面再叠 deck-soft.js。顺序不能反。
    public static string DeckLayer(DeckDesign design) => design.Layer == "soft" ? DeckJs() + "\n;\n" + SoftJs() : DeckJs();

    public static string DeckJs() => File.ReadAllText(Path.Combine(Paths.WebDir, "deck.js"));

    // 苹果版在“文档结束”时注入 deck.js；WebView2 没有这个时机，等 DOM 解析完再跑，效果一样。
    public static string AtDocumentEnd(string script) =>
        "(function(){function run(){\n" + script + "\n}\nif(document.readyState==='loading'){document.addEventListener('DOMContentLoaded',run,{once:true});}else{run();}})();";

    // 鼠标：拖超过 4 点算挪工卡（交给程序），否则算单击，用 __deckHit 判断点到了什么（它会跳过看不见的开场动画层）。
    // 右键交给程序弹菜单；滚轮不让网页滚动。zoom 是网页缩放倍数，4 点 = 4/zoom 个 CSS 像素。
    public static string Input(double zoom) => """
    (function () {
      var ZOOM = __ZOOM__, down = null, dragging = false;
      function post(m) { try { window.chrome.webview.postMessage(m); } catch (e) {} }
      // 点到了什么：和苹果版 DeckWebView.mouseUp 里那一句判断同样的顺序。只有任务格子、头像才打开完整页面；
      // 状态块写着“等你”时返回 wait（打开完整页面并滚到那件事）；点在别处什么都不做。
      function hitAt(x, y) {
        // 窄条盖在原卡上，不能让下面的头像、打卡或挂孔收到点击。
        var target = document.elementFromPoint(x, y);
        if (target && target.closest('#td-compact')) {
          if (target.closest('#td-expand')) return 'expand';
          if (target.closest('#td-compact-rec')) return 'compact-rec';
          return '';
        }
        if (target && target.closest('#td-collapse')) return 'collapse';
        try { if (window.__deckHit) { var h = window.__deckHit(x, y); if (h) return h; } } catch (e) {}
        // 跳过看不见的开场动画层（.boot），找下面真正点到的东西。
        var el = null, stack = document.elementsFromPoint(x, y).filter(function (n) { return n.closest && !n.closest('.boot'); });
        el = stack[0];
        if (!el) return '';
        if (el.closest('.deck-rec,.mq-head')) return 'rec';
        if (el.closest('.deck-notebook')) return 'notebook';
        if (el.closest('.deck-todo')) return 'todo';
        if (el.closest('.deck-recap')) return 'recap';
        if (el.closest('.deck-daily')) return 'daily';
        if (el.closest('.deck-meeting')) return 'meeting';
        if (stack.some(function (n) { return n.closest('#wall,.badge-photo,.s-tasks,.s-ava'); })) return 'full';
        if (stack.some(function (n) { return n.closest('.s-status,.title-card,.deck-why'); })) {
          var b = document.getElementById('tc-big'); b = b ? b.textContent.trim() : '';
          return b === '等你' ? 'wait' : (b === '正常' || !b ? '' : 'full');
        }
        return '';
      }
      // 工卡上的鼠标一律不给网页自己处理（苹果版的网页收不到任何鼠标事件）：不然四格是链接、格子是按钮，点了会自己跳。
      ['click', 'dblclick', 'mousedown', 'mouseup', 'auxclick'].forEach(function (type) {
        window.addEventListener(type, function (e) { e.preventDefault(); e.stopPropagation(); }, true);
      });
      window.addEventListener('pointerdown', function (e) {
        if (e.button !== 0) return;
        down = { x: e.clientX, y: e.clientY }; dragging = false;
      }, true);
      window.addEventListener('pointermove', function (e) {
        if (!down || dragging || !(e.buttons & 1)) return;
        var dx = e.clientX - down.x, dy = e.clientY - down.y, limit = 4 / ZOOM;
        if (dx * dx + dy * dy > limit * limit) { dragging = true; down = null; post({ type: 'drag' }); }
      }, true);
      window.addEventListener('pointerup', function (e) {
        if (!down || e.button !== 0) return;
        var d = down; down = null;
        post({ type: 'click', hit: hitAt(d.x, d.y) });
      }, true);
      window.addEventListener('contextmenu', function (e) { e.preventDefault(); post({ type: 'menu' }); }, true);
      window.addEventListener('wheel', function (e) { e.preventDefault(); }, { passive: false, capture: true });
      document.addEventListener('dragstart', function (e) { e.preventDefault(); }, true);
      document.addEventListener('selectstart', function (e) { e.preventDefault(); }, true);
    })();
    """.Replace("__ZOOM__", zoom.ToString(System.Globalization.CultureInfo.InvariantCulture));
}
