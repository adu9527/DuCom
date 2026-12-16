/* Design-replica interaction only — not production code. */
(function () {
  'use strict';

  // Give every titled element an accessible name if it doesn't already have one.
  document.querySelectorAll('[title]:not([aria-label])').forEach((el) => {
    el.setAttribute('aria-label', el.getAttribute('title'));
  });
  document.querySelectorAll('button:not([aria-label])').forEach((el) => {
    if (!el.textContent.trim()) el.setAttribute('aria-label', 'button');
  });

  // Switches: click / Enter / Space toggle; keep ARIA state in sync.
  document.querySelectorAll('.switch').forEach((sw) => {
    sw.setAttribute('role', 'switch');
    sw.setAttribute('tabindex', '0');
    const sync = () => sw.setAttribute('aria-checked', sw.classList.contains('is-on') ? 'true' : 'false');
    sync();
    const toggle = () => { sw.classList.toggle('is-on'); sync(); };
    sw.addEventListener('click', toggle);
    sw.addEventListener('keydown', (e) => {
      if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); toggle(); }
    });
    sw.addEventListener('focus', () => sw.classList.add('is-focus'));
    sw.addEventListener('blur', () => sw.classList.remove('is-focus'));
  });

  // Segmented controls: single-select visual state.
  document.querySelectorAll('.segmented').forEach((group) => {
    const segs = Array.from(group.querySelectorAll('.seg'));
    segs.forEach((seg) => {
      seg.setAttribute('role', 'button');
      seg.setAttribute('tabindex', '0');
      seg.setAttribute('aria-pressed', seg.classList.contains('is-on') ? 'true' : 'false');
      const select = () => {
        segs.forEach((s) => { s.classList.remove('is-on'); s.setAttribute('aria-pressed', 'false'); });
        seg.classList.add('is-on');
        seg.setAttribute('aria-pressed', 'true');
      };
      seg.addEventListener('click', select);
      seg.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); select(); }
      });
    });
  });

  // Main window: project selector popup.
  const projectWrap = document.querySelector('.project-wrap');
  if (projectWrap) {
    const chip = projectWrap.querySelector('.project-chip');
    const popup = projectWrap.querySelector('.ab-popup');
    if (chip && popup) {
      chip.setAttribute('role', 'button');
      chip.setAttribute('tabindex', '0');
      chip.setAttribute('aria-haspopup', 'listbox');
      chip.setAttribute('aria-expanded', 'false');
      const toggle = (force) => {
        const open = typeof force === 'boolean' ? force : popup.hidden;
        popup.hidden = !open;
        chip.classList.toggle('is-open', open);
        chip.setAttribute('aria-expanded', open ? 'true' : 'false');
      };
      chip.addEventListener('click', () => toggle());
      chip.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); toggle(); }
        if (e.key === 'Escape') toggle(false);
      });
      popup.querySelectorAll('.menu-item').forEach((item) => {
        item.setAttribute('role', 'option');
        item.setAttribute('tabindex', '0');
        item.addEventListener('click', () => {
          if (item.dataset.target) {
            const target = chip.querySelector('.target');
            if (target) target.textContent = item.dataset.target;
          }
          popup.querySelectorAll('.menu-item').forEach((i) => { i.classList.remove('is-selected'); i.setAttribute('aria-selected', 'false'); });
          item.classList.add('is-selected');
          item.setAttribute('aria-selected', 'true');
          toggle(false);
        });
        item.addEventListener('keydown', (e) => {
          if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); item.click(); }
          if (e.key === 'Escape') toggle(false);
        });
      });
      document.addEventListener('click', (e) => { if (!projectWrap.contains(e.target)) toggle(false); });
    }
  }

  // Main window: build action split-button menu.
  const splitAction = document.querySelector('.split-action');
  if (splitAction) {
    const caret = splitAction.querySelector('.caret');
    const menu = splitAction.querySelector('.build-popup');
    if (caret && menu) {
      caret.setAttribute('role', 'button');
      caret.setAttribute('tabindex', '0');
      caret.setAttribute('aria-label', '更多构建操作');
      caret.setAttribute('aria-haspopup', 'menu');
      caret.setAttribute('aria-expanded', 'false');
      const toggle = (force) => {
        const open = typeof force === 'boolean' ? force : menu.hidden;
        menu.hidden = !open;
        caret.classList.toggle('is-open', open);
        caret.setAttribute('aria-expanded', open ? 'true' : 'false');
      };
      caret.addEventListener('click', (e) => { e.stopPropagation(); toggle(); });
      caret.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); toggle(); }
        if (e.key === 'Escape') toggle(false);
      });
      menu.querySelectorAll('.menu-item').forEach((item) => {
        item.setAttribute('role', 'menuitem');
        item.setAttribute('tabindex', '0');
        item.addEventListener('click', () => toggle(false));
      });
      document.addEventListener('click', (e) => { if (!splitAction.contains(e.target)) toggle(false); });
    }
  }

  // Main window: pause <-> resume visual toggle.
  const pauseBtn = document.querySelector('.pause-btn');
  if (pauseBtn) {
    const setPaused = (paused) => {
      pauseBtn.classList.toggle('is-paused', paused);
      pauseBtn.setAttribute('aria-pressed', paused ? 'true' : 'false');
      pauseBtn.title = paused ? '继续' : '暂停';
      pauseBtn.setAttribute('aria-label', pauseBtn.title);
      pauseBtn.innerHTML = paused
        ? '<svg viewBox="0 0 16 16"><path d="M5 3.3v9.4c0 .5.5.8.9.5l7-4.7a.6.6 0 0 0 0-1l-7-4.7A.6.6 0 0 0 5 3.3Z"/></svg>'
        : '<svg viewBox="0 0 16 16"><rect x="4.2" y="3.2" width="2.6" height="9.6" rx="1.1"/><rect x="9.2" y="3.2" width="2.6" height="9.6" rx="1.1"/></svg>';
    };
    pauseBtn.addEventListener('click', () => setPaused(!pauseBtn.classList.contains('is-paused')));
  }

  // Main window: follow toggle and send demo.
  const followBtn = document.querySelector('.follow-toggle');
  if (followBtn) {
    const toggle = () => {
      const on = followBtn.classList.toggle('toggle-active');
      followBtn.setAttribute('aria-pressed', on ? 'true' : 'false');
    };
    followBtn.addEventListener('click', toggle);
  }
  const sendInput = document.querySelector('.send-input');
  const sendBtn = document.querySelector('.send-action');
  const logBody = document.getElementById('logBody');
  if (sendInput && sendBtn && logBody) {
    const send = () => {
      const text = sendInput.value.trim();
      if (!text) { sendInput.focus(); return; }
      const line = document.createElement('div');
      line.className = 'log-line is-current';
      logBody.querySelectorAll('.log-line.is-current').forEach((el) => el.classList.remove('is-current'));
      const now = new Date();
      const ts = now.toTimeString().slice(0, 8) + '.' + String(now.getMilliseconds()).padStart(3, '0');
      const count = logBody.querySelectorAll('.log-line').length + 31;
      line.innerHTML = `<span class="ln">${count}</span><span class="ts">[${ts}]</span><span class="msg"></span>`;
      line.querySelector('.msg').textContent = text;
      logBody.appendChild(line);
      const lines = logBody.querySelectorAll('.log-line');
      if (lines.length > 80) lines[0].remove();
      const wrap = logBody.parentElement;
      wrap.scrollTop = wrap.scrollHeight;
      sendInput.value = '';
      sendInput.focus();
    };
    sendInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); send(); }
    });
    sendBtn.addEventListener('click', send);
  }
})();
