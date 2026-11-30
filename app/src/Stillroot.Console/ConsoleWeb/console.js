// Stillroot ConsoleView page: xterm.js on one side, the host (ConsoleView.cs) on the other.
// Host -> page: {t:'o', d} output, {t:'reset'}, {t:'note', d}, {t:'r', id} read the screen, {t:'fit'} report the size.
// Page -> host: {t:'ready'|'size', cols, rows}, {t:'in', d} typed input, {t:'buf', id, text}.
(() => {
  'use strict';
  const host = window.chrome && window.chrome.webview;
  const build = Number(new URLSearchParams(location.search).get('build')) || undefined;
  const term = new Terminal({
    cursorBlink: true,
    scrollback: 5000,
    fontFamily: '"Cascadia Mono", Consolas, "Courier New", monospace',
    fontSize: 14,
    theme: { background: '#1e1e1e', foreground: '#d4d4d4' },
    windowsPty: { backend: 'conpty', buildNumber: build },
  });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  const el = document.getElementById('terminal');
  term.open(el);

  const post = (m) => { if (host) host.postMessage(m); };
  let cols = 0, rows = 0, ready = false;

  // force: report the size even when it did not change (the host asks before it starts a process).
  function refit(force) {
    // A hidden or collapsed view (its page navigated away, the window minimised) measures as nothing: keep the
    // last real size instead of shrinking the pseudo console to 2x1, which would leave the next run unreadable.
    if (document.visibilityState !== 'visible' || el.clientWidth < 40 || el.clientHeight < 20) return;
    try { fit.fit(); } catch (e) { /* not measurable yet */ }
    if (ready && (force === true || term.cols !== cols || term.rows !== rows)) {
      cols = term.cols; rows = term.rows;
      post({ t: 'size', cols, rows });
    }
  }

  // The visible rows as text; a wrapped row continues the line above it.
  function visibleText() {
    const b = term.buffer.active;
    const lines = [];
    for (let y = b.viewportY; y < b.viewportY + term.rows; y++) {
      const line = b.getLine(y);
      if (!line) continue;
      const s = line.translateToString(false);
      if (line.isWrapped && lines.length) lines[lines.length - 1] += s; else lines.push(s);
    }
    return lines.map((l) => l.replace(/\s+$/, '')).join('\n').replace(/\n+$/, '');
  }

  term.onData((d) => post({ t: 'in', d }));

  if (host) {
    host.addEventListener('message', (e) => {
      const m = e.data;
      if (!m || typeof m.t !== 'string') return;
      switch (m.t) {
        case 'o': term.write(String(m.d)); break;
        case 'reset': term.reset(); break;
        case 'fit': refit(true); break;
        case 'note': term.write('\x1b[90m' + String(m.d).replace(/[\x00-\x1f\x7f-\x9f]/g, ' ') + '\x1b[0m\r\n'); break;
        // The callback runs after every earlier write is parsed, so the text includes all output sent so far.
        case 'r': term.write('', () => post({ t: 'buf', id: m.id, text: visibleText() })); break;
      }
    });
  }

  new ResizeObserver(() => refit(false)).observe(el);
  document.addEventListener('visibilitychange', () => refit(false));

  // Keyboard focus that reaches the page (Tab, a click, UI Automation SetFocus) goes to the terminal, so the user's
  // keys reach the program. The page itself never types: input comes only from the user's keyboard (onData).
  window.addEventListener('focus', () => term.focus());

  // Report the first size once fonts are in and layout is done.
  document.fonts.ready.then(() => requestAnimationFrame(() => {
    try { fit.fit(); } catch (e) { /* keep the default size */ }
    cols = term.cols; rows = term.rows; ready = true;
    post({ t: 'ready', cols, rows });
  }));
})();
