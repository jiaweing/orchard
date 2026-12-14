/* Error ids for orchard.jiaweing.com, so a problem someone reports can be found again.

   - Every page load gets an id. The 404 page shows its first 8 characters, the site's build and a Copy button; a script
     error on any page shows a small notice with the same three things and a "Report this" link to a GitHub issue that
     already holds the id, build, address and browser.
   - Each error (message, stack, build, address, browser) and each 404 goes to the site's own Plausible
     (data.amajor.ai, the analytics the pages already load) as a custom event with the id as a property, so the id
     someone pastes can be looked up there: event "Client error" or "404", property error_id.
   - BUILD is the short commit the page was published from, written in by tools/stamp_site_build.py in the Pages
     workflow. A copy that was not published (opened from disk) says "dev" and links nowhere.
   Loaded early in <head> (no defer) so errors from the other scripts are caught. */
(function () {
  var BUILD = 'dev';
  var REPO = 'https://github.com/jiaweing/orchard';
  var MAX_REPORTS = 10, MAX_FIELD = 1900, MAX_TOTAL = 8000;

  function newId() {
    var c = window.crypto;
    if (c && typeof c.randomUUID === 'function') return c.randomUUID();
    var b = new Uint8Array(16);
    if (c && c.getRandomValues) c.getRandomValues(b);
    else for (var i = 0; i < 16; i++) b[i] = Math.floor(Math.random() * 256);
    var h = '';
    for (var j = 0; j < 16; j++) h += (b[j] < 16 ? '0' : '') + b[j].toString(16);
    return h.slice(0, 8) + '-' + h.slice(8, 12) + '-' + h.slice(12, 16) + '-' + h.slice(16, 20) + '-' + h.slice(20);
  }
  function cut(s, n) { s = String(s == null ? '' : s); return s.length > n ? s.slice(0, n - 1) + '…' : s; }
  function commitUrl() { return BUILD === 'dev' ? null : REPO + '/commit/' + BUILD; }

  // Plausible keeps calls made before its script has loaded and sends them once it has.
  window.plausible = window.plausible || function () { (window.plausible.q = window.plausible.q || []).push(arguments); };
  function track(name, props) {
    var total = 0, out = {};
    for (var k in props) {
      var v = cut(props[k], MAX_FIELD);
      if (total + v.length > MAX_TOTAL) v = cut(v, Math.max(16, MAX_TOTAL - total));
      total += v.length;
      out[k] = v;
    }
    try { window.plausible(name, { props: out }); } catch (e) {}
  }

  function details(id, at) {
    return 'Error id: ' + id + '\nVersion: ' + BUILD + '\nPage: ' + location.href + '\nTime: ' + at;
  }
  function issueUrl(id, at, message) {
    var body = details(id, at) + '\nBrowser: ' + navigator.userAgent + (message ? '\nError: ' + cut(message, 300) : '') +
      '\n\nWhat were you doing when this happened?\n';
    return REPO + '/issues/new?title=' + encodeURIComponent('Site error ' + id.slice(0, 8)) + '&body=' + encodeURIComponent(body);
  }
  function copy(text, button) {
    function done(ok) {
      var label = button.getAttribute('data-label') || button.textContent;
      button.setAttribute('data-label', label);
      button.textContent = ok ? 'Copied' : 'Copy failed';
      clearTimeout(button._t);
      button._t = setTimeout(function () { button.textContent = label; }, 2000);
    }
    function fallback() {
      var t = document.createElement('textarea');
      t.value = text; t.setAttribute('readonly', ''); t.style.position = 'fixed'; t.style.opacity = '0';
      document.body.appendChild(t); t.select();
      var ok = false;
      try { ok = document.execCommand('copy'); } catch (e) {}
      t.remove(); done(ok);
    }
    if (navigator.clipboard && window.isSecureContext) navigator.clipboard.writeText(text).then(function () { done(true); }, fallback);
    else fallback();
  }
  function versionNode() {
    var url = commitUrl(), el = document.createElement(url ? 'a' : 'span');
    if (url) { el.href = url; el.target = '_blank'; el.rel = 'noopener'; el.title = 'The commit this page was published from'; }
    el.className = 'tr-code';
    el.textContent = BUILD;
    return el;
  }
  function whenBody(fn) {
    if (document.body) fn();
    else document.addEventListener('DOMContentLoaded', fn);
  }

  var pageId = newId(), pageAt = new Date().toISOString();
  window.orchardTrace = { id: pageId, build: BUILD };

  // The 404 page: fill in its id row, and count the miss with its id.
  whenBody(function () {
    var row = document.querySelector('[data-trace]');
    if (!row) return;
    row.querySelector('[data-trace-id]').textContent = pageId.slice(0, 8);
    row.querySelector('[data-trace-id]').title = pageId;
    var slot = row.querySelector('[data-build]');
    if (slot) slot.parentNode.replaceChild(versionNode(), slot);
    row.querySelector('[data-trace-copy]').addEventListener('click', function (e) { copy(details(pageId, pageAt), e.currentTarget); });
    row.querySelector('[data-trace-report]').href = issueUrl(pageId, pageAt, 'Page not found');
    row.hidden = false;
    track('404', { error_id: pageId, path: location.pathname + location.search, referrer: document.referrer, version: BUILD });
  });

  // Script errors on any page.
  var sent = 0, seen = {}, note = null;
  var css =
    '.tr-note{position:fixed;right:16px;bottom:16px;z-index:60;width:min(380px,calc(100vw - 32px));max-height:50dvh;overflow:auto;' +
    'padding:14px 16px;border-radius:20px;background:var(--card,#f5f5f5);color:var(--fg,#0a0a0a);font:14px/1.5 var(--text,system-ui,sans-serif)}' +
    '.tr-note p{margin:0 28px 0 0}.tr-note .tr-meta{margin-top:4px;font-size:13px;color:var(--muted,#737373)}' +
    '.tr-code{font:12.5px "Cascadia Mono",Consolas,ui-monospace,monospace;color:var(--fg,#0a0a0a)}a.tr-code{text-decoration:underline;text-underline-offset:2px}' +
    '.tr-acts{display:flex;gap:8px;margin-top:10px;flex-wrap:wrap}' +
    '.tr-btn{display:inline-flex;align-items:center;height:32px;padding:0 14px;border:0;border-radius:999px;background:var(--btn2,#ebebeb);color:var(--fg,#0a0a0a);' +
    'font:500 13px var(--text,system-ui,sans-serif);text-decoration:none;cursor:pointer}.tr-btn:hover{background:var(--btn2-hover,#e0e0e0)}' +
    '.tr-x{position:absolute;top:8px;right:8px;display:grid;place-items:center;width:32px;height:32px;border:0;border-radius:999px;background:none;color:var(--muted,#737373);cursor:pointer}' +
    '.tr-x:hover{background:var(--btn2,#ebebeb);color:var(--fg,#0a0a0a)}.tr-x svg{width:16px;height:16px}' +
    '@media (max-width:767px){.tr-note{left:12px;right:12px;width:auto;bottom:calc(84px + env(safe-area-inset-bottom))}.tr-btn,.tr-x{min-height:44px;min-width:44px}.tr-x{top:2px;right:2px}}';

  function show(id, at, message) {
    whenBody(function () {
      if (!note) {
        var style = document.createElement('style');
        style.textContent = css;
        document.head.appendChild(style);
        note = document.createElement('div');
        note.className = 'tr-note';
        note.setAttribute('role', 'status');
        note.innerHTML =
          '<p>Something on this page did not work. Reloading usually fixes it.</p>' +
          '<div class="tr-meta">Error id <span class="tr-code" data-id></span> · Version <span data-v></span></div>' +
          '<div class="tr-acts"><button type="button" class="tr-btn" data-copy>Copy details</button>' +
          '<a class="tr-btn" data-report target="_blank" rel="noopener">Report this</a></div>' +
          '<button type="button" class="tr-x" aria-label="Close"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg></button>';
        note.querySelector('[data-v]').appendChild(versionNode());
        note.querySelector('.tr-x').addEventListener('click', function () { note.hidden = true; });
        note.querySelector('[data-copy]').addEventListener('click', function (e) { copy(note._details, e.currentTarget); });
        document.body.appendChild(note);
      }
      note.querySelector('[data-id]').textContent = id.slice(0, 8);
      note.querySelector('[data-id]').title = id;
      note.querySelector('[data-report]').href = issueUrl(id, at, message);
      note._details = details(id, at);
      note.hidden = false;
    });
  }

  function handle(message, stack, source) {
    var key = cut(message, 200) + '|' + cut(stack, 300);
    if (seen[key]) return;
    seen[key] = true;
    var id = sent === 0 ? pageId : newId(), at = new Date().toISOString();
    if (sent++ < MAX_REPORTS) {
      track('Client error', {
        error_id: id, message: message, stack: stack, source: source, version: BUILD,
        url: location.href, user_agent: navigator.userAgent, ts: at
      });
    }
    show(id, at, message);
  }

  function sameOrigin(file) {
    if (!file) return false;
    try { return new URL(file, location.href).origin === location.origin; } catch (e) { return false; }
  }
  window.addEventListener('error', function (e) {
    if (!(e instanceof ErrorEvent)) return; // a failed image or script load, not a script error
    // Errors from browser extensions and other sites' scripts arrive without a usable message; only this site's count.
    if (!sameOrigin(e.filename) || /^Script error\.?$/.test(e.message) || /ResizeObserver loop/.test(e.message)) return;
    var err = e.error, stack = err && err.stack ? err.stack : e.filename + ':' + e.lineno + ':' + e.colno;
    handle(e.message || (err && String(err)) || 'Error', stack, 'error');
  });
  window.addEventListener('unhandledrejection', function (e) {
    var r = e.reason;
    if (r && r.name === 'AbortError') return;
    var message = r && r.message ? r.message : String(r);
    handle(message, r && r.stack ? r.stack : '', 'unhandledrejection');
  });
})();
