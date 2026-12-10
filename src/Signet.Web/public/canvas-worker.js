// Signet Isolated OffscreenCanvas Background Worker
// Served with strict HTTP CSP: default-src 'none'; script-src 'self' blob:; connect-src 'none'; img-src 'none';
// Dedicated Workers have no DOM, no window, no document.cookie, and no localStorage.

const BLOCKED_GLOBALS = [
  'fetch',
  'XMLHttpRequest',
  'WebSocket',
  'EventSource',
  'importScripts',
  'BroadcastChannel',
  'caches',
  'indexedDB',
];

for (const key of BLOCKED_GLOBALS) {
  try {
    Object.defineProperty(self, key, {
      value: undefined,
      writable: false,
      configurable: false,
    });
  } catch {
    // ignore non-configurable globals
  }
}

let canvas = null;
let ctx = null;
let width = 1;
let height = 1;
let dpr = 1;
let theme = null;
let pointer = { x: 0, y: 0, active: false };
let paused = false;
let mod = null;
let rafId = null;
let startTime = 0;
let lastTimestamp = 0;
let userScriptUrl = null;

// Dedicated heartbeat interval on the worker event loop:
// keeps static setup()-only scripts alive while immediately stalling if setup() or render() hangs.
setInterval(() => {
  if (!paused) {
    self.postMessage({ type: 'heartbeat' });
  }
}, 800);

function stopLoop() {
  if (rafId !== null) {
    cancelAnimationFrame(rafId);
    rafId = null;
  }
}

function makeSetupApi() {
  return { canvas, ctx, width, height, dpr, theme };
}

function applySize(w, h, nextDpr) {
  width = Math.max(1, w);
  height = Math.max(1, h);
  dpr = Math.min(Math.max(1, nextDpr || 1), 2);
  if (canvas) {
    canvas.width = Math.max(1, Math.floor(width * dpr));
    canvas.height = Math.max(1, Math.floor(height * dpr));
  }
  if (ctx) {
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }
}

function scheduleNextFrame() {
  if (!mod || !mod.render || paused) return;
  rafId = requestAnimationFrame(tick);
}

function tick(now) {
  rafId = null;
  if (!mod || !mod.render || paused || !ctx) return;

  const dt = Math.min(0.1, Math.max(0.001, (now - lastTimestamp) / 1000));
  lastTimestamp = now;
  const time = (now - startTime) / 1000;

  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

  try {
    mod.render({
      canvas,
      ctx,
      width,
      height,
      dpr,
      time,
      dt,
      theme,
      pointer,
    });
  } catch (err) {
    self.postMessage({ type: 'error', message: err instanceof Error ? err.message : String(err) });
    stopLoop();
    return;
  }

  scheduleNextFrame();
}

self.onmessage = async (event) => {
  const msg = event.data;
  if (!msg || typeof msg !== 'object') return;

  if (msg.type === 'init') {
    stopLoop();
    if (userScriptUrl) {
      try { URL.revokeObjectURL(userScriptUrl); } catch {}
      userScriptUrl = null;
    }

    canvas = msg.canvas;
    ctx = canvas.getContext('2d');
    if (!ctx) {
      self.postMessage({ type: 'error', message: 'Failed to initialize OffscreenCanvas 2D context.' });
      return;
    }

    theme = msg.theme;
    paused = Boolean(msg.paused);
    applySize(msg.width, msg.height, msg.dpr);

    try {
      const blob = new Blob([msg.compiledJs], { type: 'text/javascript' });
      userScriptUrl = URL.createObjectURL(blob);
      const loaded = await import(userScriptUrl);

      const setup = typeof loaded.setup === 'function' ? loaded.setup : undefined;
      const render =
        typeof loaded.render === 'function'
          ? loaded.render
          : typeof loaded.default === 'function'
            ? loaded.default
            : undefined;
      const cleanup = typeof loaded.cleanup === 'function' ? loaded.cleanup : undefined;

      if (!setup && !render) {
        throw new Error('Script must export a render(frame) or setup(api) function.');
      }

      mod = { setup, render, cleanup };
      if (setup) {
        setup(makeSetupApi());
      }

      startTime = performance.now();
      lastTimestamp = startTime;
      self.postMessage({ type: 'ready' });
      self.postMessage({ type: 'heartbeat' });
      if (render && !paused) {
        scheduleNextFrame();
      }
    } catch (err) {
      self.postMessage({ type: 'error', message: err instanceof Error ? err.message : String(err) });
    }
    return;
  }

  if (msg.type === 'resize') {
    applySize(msg.width, msg.height, msg.dpr);
    if (mod && mod.setup) {
      try {
        mod.setup(makeSetupApi());
      } catch (err) {
        self.postMessage({ type: 'error', message: err instanceof Error ? err.message : String(err) });
      }
    }
    return;
  }

  if (msg.type === 'pointer') {
    pointer = msg.pointer;
    return;
  }

  if (msg.type === 'theme') {
    theme = msg.theme;
    return;
  }

  if (msg.type === 'visibility') {
    paused = Boolean(msg.hidden);
    if (paused) {
      stopLoop();
    } else {
      lastTimestamp = performance.now();
      self.postMessage({ type: 'heartbeat' });
      scheduleNextFrame();
    }
    return;
  }

  if (msg.type === 'stop') {
    stopLoop();
    try { mod && mod.cleanup && mod.cleanup(); } catch {}
    mod = null;
    if (userScriptUrl) {
      try { URL.revokeObjectURL(userScriptUrl); } catch {}
      userScriptUrl = null;
    }
  }
};
