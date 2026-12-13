/**
 * Download Button, adapted from beUI (https://beui.dev/micro-interactions/download-button).
 *
 * MIT License
 *
 * Copyright (c) 2026 Saurabh Chauhan
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all
 * copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
 * SOFTWARE.
 *
 * Changes from the original (same behaviour as the team's shared copy in
 * download-button-1213/kit, ported to plain JS and CSS for this static site):
 * - It enhances an existing download link, so the page works without script
 *   and the link can still be copied or opened with a modifier key.
 * - data-dl="handoff": the browser's own download (big installers, files on
 *   another origin). The link is followed as usual and the button goes
 *   straight to done, named "Download started", with no made-up progress.
 * - data-dl="stream": a same-origin file is read with fetch and the fill
 *   follows the real bytes received out of the real size, then it is saved
 *   ("Downloaded"). If the size is unknown, the body is compressed or the
 *   file is over 200 MB, it hands off to the browser's own download instead.
 * - The finish jumps the fill to full instead of sweeping, so no fill moves
 *   without a real report behind it. Sound is off. Reduced motion is kept.
 * - The progressbar and the live region sit outside the button.
 */
(function () {
  'use strict';
  var DONE_MS = 1300;
  var LIMIT = 200 * 1024 * 1024;
  var TEXT = { downloading: 'Downloading', downloaded: 'Downloaded', started: 'Download started', progress: 'Download progress' };
  var TRAY = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="overflow:hidden">' +
    '<path d="M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3"/><g class="dlb-arrow"><path d="M12 3v11"/><path d="M7.5 9.5L12 14l4.5-4.5"/></g></svg>';
  var NS = 'http://www.w3.org/2000/svg';

  function el(tag, cls) { var e = document.createElement(tag); if (cls) e.className = cls; return e; }

  function nativeDownload(url, name) {
    var a = document.createElement('a');
    a.href = url;
    if (name) a.download = name;
    a.rel = 'noopener';
    a.style.display = 'none';
    document.body.appendChild(a);
    a.click();
    a.remove();
    return 'handoff';
  }

  function saveBlob(blob, name) {
    var url = URL.createObjectURL(blob);
    nativeDownload(url, name);
    setTimeout(function () { URL.revokeObjectURL(url); }, 60000);
  }

  function fileName(res, url) {
    var cd = res.headers.get('content-disposition') || '';
    var m = /filename\*\s*=\s*UTF-8''([^;]+)/i.exec(cd);
    if (m) { try { return decodeURIComponent(m[1].trim()); } catch (e) { /* plain name below */ } }
    m = /filename\s*=\s*"?([^";]+)"?/i.exec(cd);
    if (m) return m[1].trim();
    var last = new URL(url, location.href).pathname.split('/').filter(Boolean).pop();
    return last ? decodeURIComponent(last) : 'download';
  }

  // Real progress only: report() gets bytes received / bytes total, nothing else.
  function stream(url, name, report) {
    return fetch(url).then(function (res) {
      if (!res.ok) throw new Error('Download failed: ' + res.status);
      var total = Number(res.headers.get('content-length'));
      var enc = (res.headers.get('content-encoding') || 'identity').toLowerCase();
      if (!res.body || !(total > 0) || enc !== 'identity' || total > LIMIT) {
        if (res.body) res.body.cancel();
        return nativeDownload(url, name);
      }
      var reader = res.body.getReader(), chunks = [], got = 0;
      function pump() {
        return reader.read().then(function (r) {
          if (r.done) {
            saveBlob(new Blob(chunks, { type: res.headers.get('content-type') || 'application/octet-stream' }), name || fileName(res, url));
            return undefined;
          }
          chunks.push(r.value);
          got += r.value.byteLength;
          report(got / total);
          return pump();
        });
      }
      return pump();
    });
  }

  function enhance(a) {
    var mode = a.getAttribute('data-dl');
    var idleHTML = a.innerHTML;
    var phase = 'idle', timer = 0, labelBefore = a.getAttribute('aria-label');

    var ink = el('span', 'dlb-c');
    ink.innerHTML = idleHTML;
    var fill = el('span', 'dlb-fill');
    fill.setAttribute('aria-hidden', 'true');
    var copy = el('span', 'dlb-c');
    copy.innerHTML = idleHTML;
    fill.appendChild(el('span', 'dlb-stripes'));
    fill.appendChild(el('span', 'dlb-edge'));
    fill.appendChild(copy);
    var check = document.createElementNS(NS, 'svg');
    check.setAttribute('class', 'dlb-check');
    check.setAttribute('viewBox', '0 0 24 24');
    check.setAttribute('aria-hidden', 'true');
    check.innerHTML = '<path d="M4.5 12.5l5 5L19.5 7" pathLength="1"/>';
    a.textContent = '';
    a.appendChild(ink);
    a.appendChild(fill);
    a.appendChild(check);
    a.classList.add('dlb');

    var live = el('span', 'dlb-sr');
    live.setAttribute('aria-live', 'polite');
    a.insertAdjacentElement('afterend', live);
    var bar = null;

    function setP(v, jump) {
      if (jump) a.classList.add('dlb-jump');
      a.style.setProperty('--p', String(v));
      if (jump) { void a.offsetWidth; a.classList.remove('dlb-jump'); }
    }
    function setContent(html) { ink.innerHTML = html; copy.innerHTML = html; }
    function lockWidth() { a.style.width = a.getBoundingClientRect().width + 'px'; void a.offsetWidth; }

    function report(v) {
      if (!isFinite(v)) return;
      v = Math.min(1, Math.max(0, v));
      setP(v);
      var pct = Math.round(v * 100);
      var spans = a.querySelectorAll('.dlb-pct');
      for (var i = 0; i < spans.length; i++) spans[i].textContent = pct + '%';
      if (bar) bar.setAttribute('aria-valuenow', String(pct));
    }

    function toIdle() {
      phase = 'idle';
      a.removeAttribute('data-phase');
      a.removeAttribute('aria-busy');
      a.removeAttribute('title');
      if (labelBefore === null) a.removeAttribute('aria-label'); else a.setAttribute('aria-label', labelBefore);
      live.textContent = '';
      if (bar) { bar.remove(); bar = null; }
    }

    function finish(byBrowser) {
      var name = byBrowser ? TEXT.started : TEXT.downloaded;
      if (!a.style.width) lockWidth();
      var wide = a.style.width;
      setP(1, true);
      if (bar) { bar.remove(); bar = null; }
      a.removeAttribute('aria-busy');
      phase = 'done';
      a.setAttribute('data-phase', 'done');
      a.setAttribute('aria-label', name);
      a.title = name;
      live.textContent = name;
      // Fold into a round badge as tall as the button.
      a.style.width = a.offsetHeight + 'px';
      timer = setTimeout(function () {
        // Open back into the button while the colour drains, then reset under it.
        setContent(idleHTML);
        a.style.width = wide;
        toIdle();
        setTimeout(function () {
          if (phase === 'idle') { a.style.width = ''; setP(0, true); }
        }, 450);
      }, DONE_MS);
    }

    function fail() {
      clearTimeout(timer);
      setContent(idleHTML);
      a.style.width = '';
      setP(0, true);
      toIdle();
    }

    a.addEventListener('click', function (e) {
      if (phase !== 'idle') { e.preventDefault(); return; }
      if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
      setP(0, true);
      if (mode !== 'stream') {
        // The browser follows the link and starts its own download.
        finish(true);
        return;
      }
      e.preventDefault();
      lockWidth();
      phase = 'downloading';
      a.setAttribute('data-phase', 'downloading');
      a.setAttribute('aria-busy', 'true');
      setContent(TRAY + '<span>' + TEXT.downloading + ' <span class="dlb-pct">0%</span></span>');
      bar = el('span', 'dlb-sr');
      bar.setAttribute('role', 'progressbar');
      bar.setAttribute('aria-label', TEXT.progress);
      bar.setAttribute('aria-valuemin', '0');
      bar.setAttribute('aria-valuemax', '100');
      bar.setAttribute('aria-valuenow', '0');
      a.insertAdjacentElement('afterend', bar);
      var href = a.getAttribute('href');
      var name = a.getAttribute('download') || undefined;
      stream(href, name, report).then(function (outcome) { finish(outcome === 'handoff'); }, fail);
    });
    // Space presses it too, as on a button.
    a.addEventListener('keydown', function (e) {
      if (e.key === ' ' && !e.repeat) { e.preventDefault(); a.click(); }
    });
  }

  function init() {
    var links = document.querySelectorAll('a[data-dl]');
    for (var i = 0; i < links.length; i++) enhance(links[i]);
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
