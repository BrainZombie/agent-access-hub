// Adapter for the documented @oai/sky API. It issues no keyboard or pointer input.
// Pass an exact selector or a Window previously returned by sky. No shared cache.
function known(w) {
  return !!w && Number.isSafeInteger(w.id) && typeof w.app === 'string' && !!w.app.trim();
}

function same(a, b) {
  return known(a) && known(b) && a.app === b.app && a.id === b.id && a.title === b.title;
}

function unique(windows, selector) {
  const keys = Object.keys(selector);
  if (!keys.length || !keys.every(k => ['app', 'id', 'title'].includes(k)) ||
      !keys.some(k => k === 'id' ? Number.isSafeInteger(selector[k]) : typeof selector[k] === 'string' && selector[k].trim())) {
    throw new Error('Select by exact window title, app or ID');
  }
  const matches = windows.filter(w => keys.every(k => w[k] === selector[k]));
  if (matches.length !== 1) throw new Error('Expected one open window, found ' + matches.length);
  return matches[0];
}

// Windows are front-first on the tested host. Use ordering only as a veto,
// never as a substitute for checking a screenshot against the intended window.
async function front(sky, target) {
  const wins = await sky.list_windows();
  return same(wins[0], target) && wins.filter(w => w.id === target.id).length === 1;
}

async function read(sky, target, image, reason) {
  const state = await sky.get_window_state({
    window: target, include_screenshot: image, include_text: true
  });
  if (!same(state.window, target)) throw new Error('Target changed. Observe again.');
  if (!image && state.screenshots?.length) throw new Error('Unexpected capture. Discard the observation.');
  if (image && (!Array.isArray(state.screenshots) || !state.screenshots.length || !await front(sky, state.window))) {
    throw new Error('Unstable capture. Discard this observation and any image. Recheck the target.');
  }
  return { ...state, capture: image ? 'check-visually' : reason };
}

export async function observe(sky, selector, { screenshot = false, activate = false } = {}) {
  if (typeof screenshot !== 'boolean' || typeof activate !== 'boolean') throw new TypeError('Expected boolean options');
  const w = unique(await sky.list_windows(), selector);
  if (!known(w)) throw new Error('Unsupported window identity');
  const target = await sky.get_window({ app: w.app, id: w.id });
  if (!same(w, target)) throw new Error('Window changed during selection');
  if (!screenshot) return read(sky, target, false, 'text');
  if (activate) await sky.activate_window({ window: target });
  if (!await front(sky, target)) return read(sky, target, false, 'not-front');
  return read(sky, target, true);
}
