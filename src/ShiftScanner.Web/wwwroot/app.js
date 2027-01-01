// Shift Scanner in the browser: the screens. All reading and storage happens in worker.js, on this device.
const app = document.getElementById('app');
function testFlag(name) { try { return localStorage.getItem(name) === '1'; } catch { return false; } }   // for checking iPhone-only screens on a desktop
const isIOS = /iPad|iPhone|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1) || testFlag('test-ios');
const standalone = window.matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;
const ANDROID_APK = 'https://github.com/Timewellwasted31/ShiftScheduleScanner/releases/latest/download/ShiftScanner.apk';
const IPHONE_IPA = 'https://github.com/Timewellwasted31/ShiftScheduleScanner/releases/latest/download/ShiftScanner.ipa';

// ---- the worker ----
const worker = new Worker('worker.js', { type: 'module' });
const waiting = new Map();
let nextId = 1, readyResolve, readyReject, startStage = 'Starting';
const ready = new Promise((yes, no) => { readyResolve = yes; readyReject = no; });
worker.onmessage = e => {
  const m = e.data;
  if (m.ready) return readyResolve();
  if (m.fatal) return readyReject(new Error(m.fatal));
  if (m.stage) { startStage = m.stage; return; }
  if (m.storageProblem) return;
  const done = waiting.get(m.id);
  if (!done) return;
  waiting.delete(m.id);
  if (m.pixels && m.result.image) m.result.image.pixels = new Uint8ClampedArray(m.pixels);
  done(m.result);
};
worker.onerror = e => readyReject(new Error(e.message || 'The reader could not start.'));
async function call(command, args, photo) {
  await ready;
  return new Promise(resolve => {
    const id = nextId++;
    waiting.set(id, resolve);
    worker.postMessage({ id, command, args, photo }, photo ? [photo.rgba] : []);
  });
}

// ---- small helpers for building screens ----
function h(tag, attrs, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v == null || v === false) continue;
    if (k === 'class') el.className = v;
    else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (k in el && k !== 'list') el[k] = v;
    else el.setAttribute(k, v);
  }
  for (const kid of kids.flat(Infinity)) if (kid != null && kid !== false) el.append(kid.nodeType ? kid : document.createTextNode(kid));
  return el;
}
const title = t => h('h1', null, t);
const heading = t => h('h2', null, t);
const body = (t, cls) => h('p', { class: cls || '' }, t);
const small = (t, cls) => h('p', { class: 'small ' + (cls || '') }, t);
const label = t => h('p', { class: 'label' }, t);
const card = (kids, cls, onclick) => h('div', { class: 'card ' + (cls || '') + (onclick ? ' tap' : ''), onclick }, kids);
const primary = (t, onclick) => h('button', { class: 'btn primary', onclick }, t);
const secondary = (t, onclick) => h('button', { class: 'btn secondary', onclick }, t);
const textButton = (t, onclick) => h('button', { class: 'btn text', onclick }, t);
const steps = (n, total, name) => h('div', null, label(`STEP ${n} OF ${total} · ${name.toUpperCase()}`),
  h('div', { class: 'steps' }, Array.from({ length: total }, (_, i) => h('i', { class: i < n ? 'done' : '' }))));
const tappable = (head, lines, action, go) => card([heading(head), lines.map(l => small(l, 'ink')), h('p', { class: 'go' }, action + '  ›')], '', go);

function qrPicture(rows) {
  const n = rows.length, ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  svg.setAttribute('viewBox', `0 0 ${n} ${n}`);
  svg.setAttribute('class', 'qr');
  svg.setAttribute('shape-rendering', 'crispEdges');
  let d = '';
  rows.forEach((row, y) => { for (let x = 0; x < row.length; x++) if (row[x] === '1') d += `M${x} ${y}h1v1h-1z`; });
  const path = document.createElementNS(ns, 'path');
  path.setAttribute('d', d);
  svg.append(path);
  return svg;
}

// ---- dialogs ----
function sheet(build) {
  return new Promise(resolve => {
    const veil = h('div', { class: 'veil' });
    const close = value => { veil.remove(); resolve(value); };
    veil.append(h('div', { class: 'sheet' }, build(close)));
    veil.addEventListener('click', e => { if (e.target === veil) close(undefined); });
    document.body.append(veil);
  });
}
const alertBox = (head, text, ok = 'OK') => sheet(close => [heading(head), body(text), primary(ok, () => close(true))]);
const confirmBox = (head, text, yes, no = 'Cancel') => sheet(close => [heading(head), body(text), primary(yes, () => close(true)), secondary(no, () => close(false))]);
const chooseBox = (head, options) => sheet(close => [heading(head), options.map(o => secondary(o, () => close(o))), textButton('Cancel', () => close(undefined))]);
const promptBox = (head, text, placeholder, ok) => sheet(close => {
  const box = h('textarea', { placeholder });
  return [heading(head), body(text), box, primary(ok, () => close(box.value)), secondary('Cancel', () => close(undefined))];
});

// ---- navigation ----
const stack = [];
let current = null, leave = null;
async function show(screen, params, replace) {
  if (leave) { leave(); leave = null; }
  if (replace) stack.pop();
  stack.push({ screen, params });
  current = { screen, params };
  swipes = {};
  app.replaceChildren();
  await screen(params || {});
}
function back() {
  if (stack.length < 2) return;
  stack.pop();
  const to = stack.pop();
  return show(to.screen, to.params);
}
function home() { stack.length = 0; return show(Home); }
function page(kids, bottom) {
  const low = (bottom || []).filter(Boolean);
  app.replaceChildren(...[h('div', { class: 'page' }, kids), low.length ? h('div', { class: 'bottom' }, low) : null].filter(Boolean));
}

// A quick sideways flick, as in the phone app.
let swipes = {}, touch = null;
document.addEventListener('touchstart', e => { const t = e.touches[0]; touch = e.touches.length === 1 ? { x: t.clientX, y: t.clientY, at: Date.now() } : null; }, { passive: true });
document.addEventListener('touchend', e => {
  if (!touch || document.querySelector('.veil')) return;
  const t = e.changedTouches[0], dx = t.clientX - touch.x, dy = t.clientY - touch.y, quick = Date.now() - touch.at < 700;
  touch = null;
  if (!quick || Math.abs(dx) < window.innerWidth * 0.28 || Math.abs(dx) < 2.5 * Math.abs(dy)) return;
  const go = dx < 0 ? swipes.left : swipes.right;
  if (go) go();
}, { passive: true });

// ---- photos ----
function pickPhoto(camera) {
  // For automated checks: a page script can name a picture to use instead of opening the file chooser.
  if (window.shiftScannerTestPhoto) return fetch(window.shiftScannerTestPhoto).then(r => r.blob());
  return new Promise(resolve => {
    const input = h('input', { type: 'file', accept: 'image/*', style: 'display:none' });
    if (camera) input.setAttribute('capture', 'environment');
    input.addEventListener('change', () => { resolve(input.files[0] || null); input.remove(); });
    input.addEventListener('cancel', () => { resolve(null); input.remove(); });
    document.body.append(input);
    input.click();
  });
}
// The browser decodes the file (and turns it upright); the reader gets plain pixels.
async function pixelsOf(file) {
  let bitmap;
  try { bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' }); }
  catch { bitmap = await createImageBitmap(file); }
  const scale = Math.min(1, Math.sqrt(16000000 / (bitmap.width * bitmap.height)));   // phones cap a canvas near 16 megapixels
  const width = Math.round(bitmap.width * scale), height = Math.round(bitmap.height * scale);
  const canvas = h('canvas', { width, height });
  const g = canvas.getContext('2d', { willReadFrequently: true });
  g.drawImage(bitmap, 0, 0, width, height);
  bitmap.close && bitmap.close();
  const data = g.getImageData(0, 0, width, height);
  return { rgba: data.data.buffer, width, height };
}

// ---- screens: first run ----
// An iPhone keeps a Home Screen app's data apart from Safari's, so anything set up in Safari is not there
// when the icon is opened. The Home Screen step therefore comes before setup.
let setUpInBrowser = false;
function AddToHomeFirst() {
  const step = text => h('div', {}, h('div', { class: 'grow' }, text));
  page([
    h('div', { style: 'height:20px' }),
    h('div', { style: 'width:84px;height:84px;border-radius:22px;background:var(--primary);display:flex;align-items:center;justify-content:center;font-size:40px' }, '📅'),
    title('First, add it to your Home Screen'),
    h('p', { class: 'muted', style: 'font-size:17px' }, 'Do this before setting up. The iPhone keeps the Home Screen app separate from Safari, so a setup done here would have to be done again.'),
    card([h('div', { class: 'steps-list' },
      step("Tap the Share button (the square with an arrow) in Safari. If you don't see it, tap ••• first."),
      step('Scroll down and tap "Add to Home Screen", then "Add".'),
      step('Close Safari and open Shift Scanner from its new icon.'),
      step('Set up there. It opens like an app and keeps your weeks.'))]),
    small('Not in Safari? Open this page in Safari first: other iPhone browsers may not offer "Add to Home Screen".'),
  ], [textButton('Set up here in the browser instead', () => { setUpInBrowser = true; show(Welcome, {}, true); })]);
}

async function Welcome() {
  if (isIOS && !standalone && !setUpInBrowser) return AddToHomeFirst();
  const point = (icon, head, text) => h('div', { class: 'row', style: 'align-items:flex-start;gap:12px' }, h('div', { style: 'font-size:22px' }, icon), h('div', { class: 'grow' }, heading(head), small(text)));
  page([
    h('div', { style: 'height:20px' }),
    h('div', { style: 'width:84px;height:84px;border-radius:22px;background:var(--primary);display:flex;align-items:center;justify-content:center;font-size:40px' }, '📅'),
    title('Shift Scanner'),
    h('p', { class: 'muted', style: 'font-size:17px' }, 'Photograph the schedule posted at work. Get your shifts, ready for your calendar.'),
    point('👤', 'Your row first', "It finds your name and reads your shifts. Coworkers' shift times can be kept on this device too; you can switch that off."),
    point('📵', 'Works offline', 'Reading happens in this browser, on this device. No account. Your photo is never uploaded.'),
    point('✅', 'You confirm everything', "Nothing is saved until you've checked it."),
    installCard(),
  ], [primary('Set up', () => show(Profile))]);
}

// On an iPhone the page should be added to the Home Screen: it then opens like an app and keeps its data.
function installCard() {
  if (!isIOS || standalone) return null;
  return card([heading('Add it to your Home Screen'),
    small('In Safari, tap the Share button, then "Add to Home Screen". Open Shift Scanner from the new icon: it works like an app.', 'ink'),
    small('The Home Screen app keeps its own data, separate from Safari: the setup and weeks saved here stay here, and setup is done once more there.', 'ink')], 'ok');
}

async function Profile({ edit }) {
  const p = await call('profile');
  const before = [...p.before], clock = [...p.clock];
  let use24 = !new Intl.DateTimeFormat(undefined, { hour: 'numeric' }).resolvedOptions().hour12, zone = p.timeZone;
  const box = (placeholder, value, type) => h('input', { type: type || 'text', placeholder, value: value || '', autocomplete: 'off' });
  const first = box('First', p.first), second = box('optional', p.second), third = box('optional', p.third), last = box('Last', p.last);
  const named = (text, input) => h('div', { class: 'field' }, small(text, 'ink'), input);
  const employer = box('e.g. Corner Market', p.employer);
  const hint = small('');
  const showHint = () => hint.textContent = `Shown in your calendar: "${employer.value.trim() || 'Work'} Shift – CSR".`;
  employer.addEventListener('input', showHint); showHint();

  const list = h('div', { style: 'display:flex;flex-direction:column;gap:6px' });
  const clockText = t => { const [hh, mm] = t.split(':').map(Number); return use24 ? t : `${hh % 12 || 12}:${String(mm).padStart(2, '0')} ${hh < 12 ? 'AM' : 'PM'}`; };
  const dayText = d => d === 0 ? 'the day of the shift' : d === 1 ? 'the day before' : d === 7 ? '1 week before' : d % 7 === 0 ? `${d / 7} weeks before` : `${d} days before`;
  const amount = m => {
    const n = (v, unit) => `${+v.toFixed(1)} ${unit}${v === 1 ? '' : 's'}`;
    if (m >= 10080 && m % 10080 === 0) return n(m / 10080, 'week');
    if (m >= 1440 && m % 1440 === 0) return n(m / 1440, 'day');
    if (m >= 60 && m % 60 === 0) return n(m / 60, 'hour');
    return n(m, 'minute');
  };
  function showReminders() {
    const row = (text, remove) => h('div', { class: 'row' }, h('div', { class: 'grow' }, text), h('button', { class: 'pill remove', onclick: () => { remove(); showReminders(); } }, 'Remove'));
    list.replaceChildren();
    if (before.length + clock.length === 0) list.append(small('No reminders. Add one below.'));
    [...clock].sort((a, b) => b.days - a.days || a.time.localeCompare(b.time)).forEach(c => list.append(row(`${clockText(c.time)}, ${dayText(c.days)}`, () => clock.splice(clock.indexOf(c), 1))));
    [...before].sort((a, b) => b - a).forEach(b => list.append(row(`${amount(b)} before the shift starts`, () => before.splice(before.indexOf(b), 1))));
  }
  showReminders();

  // Add a reminder: at a clock time some days ahead, or a set amount before the shift.
  let byClock = true, daysBefore = 1, unit = ['hours', 60];
  const atTime = h('button', { class: 'pill on' }, 'At a set time'), beforeStart = h('button', { class: 'pill' }, 'Before the shift');
  const time = h('input', { type: 'time', value: '20:00' });
  const dayChoices = [['The day of the shift', 0], ['The day before', 1], ['2 days before', 2], ['3 days before', 3], ['1 week before', 7]];
  const dayPick = h('button', { class: 'pill' }, 'The day before  ▾');
  dayPick.onclick = async () => { const pick = await chooseBox('Which day?', dayChoices.map(c => c[0])); const c = dayChoices.find(x => x[0] === pick); if (c) { daysBefore = c[1]; dayPick.textContent = c[0] + '  ▾'; } };
  const clockRow = h('div', { style: 'display:flex;flex-direction:column;gap:8px' }, time, h('div', null, dayPick));
  const number = h('input', { type: 'number', value: '1', inputMode: 'decimal', style: 'width:90px' });
  const units = [['minutes', 1], ['hours', 60], ['days', 1440], ['weeks', 10080]];
  const unitPick = h('button', { class: 'pill' }, 'hours  ▾');
  unitPick.onclick = async () => { const pick = await chooseBox('Minutes, hours, days or weeks?', units.map(u => u[0])); const u = units.find(x => x[0] === pick); if (u) { unit = u; unitPick.textContent = u[0] + '  ▾'; } };
  const beforeRow = h('div', { class: 'row', style: 'display:none' }, number, unitPick, 'before');
  const mode = c => { byClock = c; clockRow.style.display = c ? 'flex' : 'none'; beforeRow.style.display = c ? 'none' : 'flex'; atTime.classList.toggle('on', c); beforeStart.classList.toggle('on', !c); };
  atTime.onclick = () => mode(true); beforeStart.onclick = () => mode(false);
  const problem = small('', 'warn');
  const add = secondary('Add reminder', () => {
    problem.textContent = '';
    if (byClock) { const c = { days: daysBefore, time: time.value || '20:00' }; if (!clock.some(x => x.days === c.days && x.time === c.time)) clock.push(c); }
    else { const n = parseFloat(number.value); if (n > 0 && n <= 1000) { const m = n * unit[1]; if (!before.includes(m)) before.push(m); } else problem.textContent = 'Enter a number, like 1 or 30.'; }
    showReminders();
  });

  const zoneLabel = body(zone.replace(/_/g, ' '));
  const error = small('', 'warn');
  page([
    edit ? label('PROFILE') : steps(1, 4, 'You'),
    title(edit ? 'Your details' : 'About you'),
    h('div', { class: 'field' }, body("Your name, as it's printed on the schedule"), h('div', { class: 'grid2' }, named('First name', first), named('Second name', second), named('Third name', third), named('Last name', last))),
    h('div', { class: 'field' }, body('Where you work'), employer, hint),
    card([heading('Reminders'), list, h('div', { class: 'line', style: 'margin:8px 0' }), small('Add a reminder', 'ink'), h('div', { class: 'row' }, atTime, beforeStart), clockRow, beforeRow, problem, add,
      small('Reminders are written into the calendar file for each shift.')]),
    card([heading('Time zone'), zoneLabel, small('Tap to change. Shifts follow daylight saving automatically.')], '', async () => {
      const picked = await pickZone(zone);
      if (picked) { zone = picked; zoneLabel.textContent = zone.replace(/_/g, ' '); }
    }),
    error,
  ], [
    primary(edit ? 'Save' : 'Next', async () => {
      const r = await call('profileSave', { first: first.value, second: second.value, third: third.value, last: last.value, employer: employer.value, timeZone: zone, before, clock, edit: !!edit });
      if (r.error) { error.textContent = r.error; return; }
      if (edit) back(); else show(Photo);
    }),
    edit ? secondary('Cancel', back) : null,
  ]);
}

function pickZone(now) {
  return sheet(close => {
    const search = h('input', { type: 'text', placeholder: 'Search, e.g. Toronto', autocomplete: 'off', autocapitalize: 'off', spellcheck: false });
    const rows = h('div', { class: 'list' }), more = small('Loading time zones…');
    const fill = async () => {
      const r = await call('zones', { q: search.value });
      rows.replaceChildren(...r.zones.map(z => h('div', { style: 'cursor:pointer', onclick: () => close(z.id) }, z.text)));
      more.textContent = r.more;
    };
    search.addEventListener('input', fill); fill();
    return [heading('Time zone'), small('Now: ' + now.replace(/_/g, ' '), 'ink'), search, more, rows, secondary('Keep ' + now.replace(/_/g, ' '), () => close(undefined))];
  });
}

async function Photo() {
  const tip = (n, text) => h('div', { class: 'row', style: 'gap:12px' }, h('div', { class: 'chip', style: 'width:28px;height:28px;border-radius:14px;padding:0;display:flex;align-items:center;justify-content:center' }, n), h('div', { class: 'grow' }, text));
  const use = async camera => { const file = await pickPhoto(camera); if (file) show(Reading, { mode: 'setup', file }); };
  page([
    steps(2, 4, 'Your schedule'),
    title('Show me your schedule'),
    body("Take a photo of a full week's schedule. I'll learn its layout from this one, so later weeks need just a snap.", 'muted'),
    card([heading('For the best result'), tip('1', 'Get the whole table in, including the row of day names.'), tip('2', 'Hold steady and tap the schedule to focus.'), tip('3', 'An angle or a curled page is fine. Magnets too.')]),
  ], [primary('Take photo', () => use(true)), secondary('Choose from gallery', () => use(false))]);
}

async function Reading({ mode, file }) {
  const names = ['Straightening the photo', 'Finding the table lines', 'Reading the day headers', 'Looking for your name', 'Reading your row'];
  const stage = body('Getting ready…', 'muted center'), elapsed = small('', 'center');
  page([h('div', { style: 'height:90px' }), h('div', { class: 'spinner' }), h('h2', { class: 'center', style: 'font-size:22px' }, 'Reading your schedule'), stage, elapsed, small('Everything stays on this device.', 'center')]);
  const began = Date.now();
  let loaded = false;
  ready.then(() => loaded = true, () => {});
  const tick = setInterval(() => {
    const s = (Date.now() - began) / 1000;
    stage.textContent = (loaded ? names[Math.min(names.length - 1, Math.floor(s / 6))] : startStage) + '…';
    elapsed.textContent = `${Math.round(s)} s`;
  }, 500);
  leave = () => clearInterval(tick);
  stack.pop();   // "back" from what comes next skips this screen
  let photo;
  try { photo = await pixelsOf(file); }
  catch { clearInterval(tick); await alertBox('Photo', "That photo couldn't be opened."); return showTop(); }
  let r;
  try { r = await call(mode === 'setup' ? 'setupRead' : 'scan', {}, photo); }
  catch (e) { r = { error: String(e.message || e), title: 'Something went wrong' }; }
  clearInterval(tick);
  if (r.error) { await alertBox(r.title || 'Something went wrong', r.error, r.failed ? 'OK' : 'Try another photo'); return showTop(); }
  window.shiftScannerLastTiming = r.timing;
  if (mode === 'setup') return show(Confirm, { index: 0 });
  if (r.coworkers) readCoworkers();
  show(Week, { view: r.week });
}
function showTop() { const to = stack.pop(); return to ? show(to.screen, to.params) : show(Welcome); }

// The other rows are read one at a time after the user's own week is on screen.
let coworkerRun = null;
function readCoworkers() {
  if (coworkerRun) return coworkerRun;
  coworkerRun = (async () => {
    try { for (;;) { const r = await call('coworkerStep'); if (r.done || r.error) break; } }
    finally { coworkerRun = null; document.dispatchEvent(new Event('coworkers-read')); }
  })();
  return coworkerRun;
}

// ---- setup: one question at a time, on the photo ----
async function Confirm({ index }) {
  const stage = h('div', { class: 'stage' }), count = h('span', null, ''), panel = h('div', { class: 'panel' });
  const canvas = h('canvas'), busy = h('div', { class: 'spinner busy', style: 'display:none' });
  stage.append(canvas, busy);
  app.replaceChildren(h('div', { class: 'confirm' }, h('div', { class: 'top' }, h('button', { onclick: goBack }, '‹  Back'), count), stage, panel));
  let step = null, fit = 1, ox = 0, oy = 0;
  const resize = () => place();
  window.addEventListener('resize', resize);
  leave = () => window.removeEventListener('resize', resize);

  async function act(args) {
    busy.style.display = 'block'; panel.style.pointerEvents = 'none';
    let r;
    try { r = await call('confirmAct', { index: step.index, ...args }); }
    finally { busy.style.display = 'none'; panel.style.pointerEvents = ''; }
    return follow(r);
  }
  async function goBack() { follow(await call('confirmBack', { index: step ? step.index : index })); }
  function follow(r) {
    if (r.error) return alertBox(r.title || 'Something went wrong', r.error);
    if (r.stay) { const p = panel.querySelector('.problem'); if (p) p.textContent = r.problem; return; }
    if (r.go === 'photo') return back();
    if (r.go === 'week') return show(SetupWeek);
    return load(r.index);
  }
  async function load(i) {
    const r = await call('confirm', { index: i });
    if (r.error) return alertBox(r.title || 'Something went wrong', r.error);
    step = r;
    stack[stack.length - 1].params = current.params = { index: r.index };
    count.textContent = `CHECK ${r.index + 1} OF ${r.count}`;
    canvas.width = r.image.width; canvas.height = r.image.height;
    canvas.getContext('2d').putImageData(new ImageData(r.image.pixels, r.image.width, r.image.height), 0, 0);
    let input = null;
    if (r.input) {
      input = h('input', { type: r.input === 'time' ? 'time' : 'text', value: r.inputValue, placeholder: r.inputHint, autocomplete: 'off', enterKeyHint: 'done' });
      input.addEventListener('keydown', e => { if (e.key === 'Enter') { input.blur(); act({ action: 'yes', text: input.value }); } });
    }
    panel.replaceChildren(...[
      h('div', { class: 'q' }, r.question),
      r.detail ? h('p', { class: 'muted', style: 'font-size:14px' }, r.detail) : null,
      input, input ? small('', 'warn problem') : null,
      r.choices.map((c, n) => (n === 0 ? primary : secondary)(c, () => act({ action: 'choice', choice: n }))),
      r.yes ? primary(r.yes, () => act({ action: 'yes', text: input ? input.value : '' })) : null,
      r.alt ? textButton(r.alt, async () => {
        if (r.altKind === 'firstDay') { const day = await chooseBox('Which day is the first column?', r.days); if (day) act({ action: 'firstDay', day }); }
        else act({ action: 'alt' });
      }) : null,
    ].flat().filter(Boolean));
    place();
    requestAnimationFrame(place);
  }
  function place() {
    if (!step) return;
    const w = stage.clientWidth, hh = stage.clientHeight, iw = step.image.width, ih = step.image.height;
    fit = Math.min(w / iw, hh / ih); ox = (w - iw * fit) / 2; oy = (hh - ih * fit) / 2;
    Object.assign(canvas.style, { left: ox + 'px', top: oy + 'px', width: iw * fit + 'px', height: ih * fit + 'px' });
    stage.querySelectorAll('.tag,.dot').forEach(x => x.remove());
    for (const c of step.chips) stage.append(h('div', { class: 'tag', style: `left:${ox + c.x * fit}px;top:${oy + c.y * fit}px` }, c.text));
    for (const d of step.handles) {
      const sideways = d.edge === 'left' || d.edge === 'right';
      const homeX = ox + d.x * fit, homeY = oy + d.y * fit;
      const dot = h('div', { class: 'dot', style: `left:${homeX}px;top:${homeY}px` }, sideways ? '↔' : '↕');
      let from = null, dx = 0, dy = 0;
      dot.addEventListener('pointerdown', e => { from = { x: e.clientX, y: e.clientY }; dot.setPointerCapture(e.pointerId); e.preventDefault(); });
      dot.addEventListener('pointermove', e => {
        if (!from) return;
        dx = sideways ? e.clientX - from.x : 0; dy = sideways ? 0 : e.clientY - from.y;
        dot.style.transform = `translate(${dx}px,${dy}px)`;
      });
      const drop = () => { if (!from) return; from = null; act({ action: 'edge', edge: d.edge, x: (homeX + dx - ox) / fit, y: (homeY + dy - oy) / fit }); };
      dot.addEventListener('pointerup', drop); dot.addEventListener('pointercancel', drop);
      stage.append(dot);
    }
  }
  canvas.addEventListener('click', e => {
    if (!step || !step.tap) return;
    const box = canvas.getBoundingClientRect();
    act({ action: 'tap', x: (e.clientX - box.left) / fit, y: (e.clientY - box.top) / fit });
  });
  await load(index || 0);
}

// ---- a week ----
function weekParts(v) {
  // A day waiting for the user's answer opens its question; so does the red card.
  const decide = i => () => show(Decide, { week: v.week, day: i });
  const days = h('div', { class: 'list' }, v.days.map((d, i) => h('div', { class: 'row', style: d.decide ? 'cursor:pointer' : '', onclick: d.decide ? decide(i) : null },
    h('div', { style: 'width:74px' }, h('div', { style: 'font-weight:700;font-size:16px' }, d.dow), small(d.date)),
    h('div', { class: 'grow ' + (d.tone === 'warn' ? 'warn' : d.tone === 'muted' ? 'muted' : ''), style: 'font-size:16px' }, d.what),
    d.decide ? h('span', { class: 'chip warn' }, 'Decide  ›') : d.role ? h('span', { class: 'chip' }, d.role) : null)));
  const first = v.pending && v.pending.length ? decide(v.pending[0]) : null;
  const flags = card([heading(v.flagsOk ? 'Everything checks out' : 'Needs a look'), v.flagNote ? small(v.flagNote, 'ink') : null, v.flags.map(f => small('•  ' + f, 'ink')),
    v.pendingText ? h('p', { class: 'warn', style: 'font-weight:700;margin-top:6px' }, v.pendingText) : null], v.flagsOk ? 'ok' : 'bad', first);
  return { days: card([days]), flags };
}

async function SetupWeek() {
  const r = await call('setupWeek');
  const v = r.week, parts = weekParts(v);
  page([steps(4, 4, 'Your week'), title(v.title), body(v.lead, 'muted'), parts.days, small(v.total), parts.flags], [
    primary('Save my setup', async () => { await call('setupSave'); if (navigator.storage && navigator.storage.persist) navigator.storage.persist(); home(); }),
    secondary("Something's wrong", back),
  ]);
}

async function Week({ week, view }) {
  const v = view || (await call('week', { week })).week;
  if (!v) return home();
  stack[stack.length - 1].params = current.params = { week: v.week };
  const parts = weekParts(v), kids = [label('YOUR WEEK'), title(v.title), body(v.lead, 'muted'), parts.days, parts.flags], bottom = [];
  if (v.saved && v.calendar) {
    const c = v.calendar;
    const first = v.pending && v.pending.length ? () => show(Decide, { week: v.week, day: v.pending[0] }) : null;
    kids.push(card([heading(c.heading), small(c.text, 'ink'), c.held ? small(c.held + (first ? ' Tap to decide  ›' : ''), 'warn') : null], c.made ? 'ok' : '', first));
    if (c.shifts > 0) bottom.push(primary(c.made ? 'Make the calendar file again' : `Add ${c.shifts} shift(s) to my calendar`, () => addToCalendar(v.week)));
  }
  if (v.saved && v.coworkers) {
    const c = v.coworkers;
    kids.push(card([heading('Coworkers'), small(c.text, 'ink'), c.texts.map(t => t.note ? small(t.note, 'ink') : secondary(t.label, () => openText(t.phone, t.body)))], '',
      c.open ? e => { if (e.target.tagName !== 'BUTTON') show(Coworkers, { week: v.week }); } : null));
    if (c.reading) {
      readCoworkers();
      const again = () => { if (current.screen === Week && current.params.week === v.week) show(Week, { week: v.week }, true); };
      document.addEventListener('coworkers-read', again, { once: true });
      leave = () => document.removeEventListener('coworkers-read', again);
    }
  }
  bottom.push((bottom.length ? secondary : primary)('Done', home));
  if (v.saved) bottom.push(textButton('Delete this week', async () => {
    if (await confirmBox('Delete this week?', 'The week and its coworker shifts are removed from this device. Shifts already added to your calendar stay there.', 'Delete')) { await call('weekDelete', { week: v.week }); home(); }
  }));
  page(kids, bottom);
}

// One day the reader would not decide: the cell from the photo, what was read, and the user's answer.
async function Decide({ week, day }) {
  const v = await call('decide', { week, day });
  if (v.error) return back();
  let picture;
  if (v.image) {
    const canvas = h('canvas', { width: v.image.width, height: v.image.height, style: 'width:100%;max-height:240px;object-fit:contain;border-radius:8px;background:#fff' });
    canvas.getContext('2d').putImageData(new ImageData(v.image.pixels, v.image.width, v.image.height), 0, 0);
    picture = [small(v.caption, 'ink'), canvas];
  } else picture = [small(v.noPicture, 'ink')];
  const start = h('input', { type: 'time', value: v.start }), end = h('input', { type: 'time', value: v.end });
  const role = h('input', { type: 'text', value: v.role, placeholder: 'optional', autocomplete: 'off' });
  const remember = h('input', { type: 'checkbox', checked: true });
  const act = async args => {
    const r = await call('decideAct', { week: v.week, day: v.day, ...args });
    if (r.error) return alertBox(r.title || 'Something went wrong', r.error);
    // Straight on to the next day that needs an answer; otherwise back to the week, read again.
    if (r.next !== null && r.next !== undefined) show(Decide, { week: v.week, day: r.next }, true);
    else back();
  };
  const clock = t => { const [hh, mm] = t.split(':').map(Number); return `${hh % 12 || 12}:${String(mm).padStart(2, '0')} ${hh < 12 ? 'AM' : 'PM'}`; };
  page([
    h('p', { class: 'label warn' }, v.label), title(v.title),
    card(picture),
    card([heading("Why I didn't decide"), v.flags.map(f => small('•  ' + f, 'ink')), v.read ? small(v.read) : null], 'bad'),
    card([heading('If you work that day'), small(v.timesNote, 'ink'),
      h('div', { class: 'grid2', style: 'margin-top:6px' }, h('div', { class: 'field' }, label('Starts'), start), h('div', { class: 'field' }, label('Ends'), end)),
      h('div', { class: 'field', style: 'margin-top:6px' }, label('Role, as it should show in your calendar'), role),
      v.remember ? h('div', { class: 'row', style: 'margin-top:6px' }, h('div', { class: 'grow small ink' }, v.remember), h('label', { class: 'switch' }, remember, h('span'))) : null]),
  ], [
    primary('I work this shift', async () => {
      if (!start.value || !end.value) return alertBox('Shift times', 'Set the start and end times from the schedule.');
      if (end.value < start.value && !await confirmBox('Shift times', `${clock(start.value)} to ${clock(end.value)} ends the next day. Is that right?`, 'Yes, overnight', 'No, fix it')) return;
      act({ kind: 'shift', start: start.value, end: end.value, role: role.value, remember: !!v.remember && remember.checked });
    }),
    secondary("I'm off that day", () => act({ kind: 'off' })),
    textButton('Decide later', back),
  ]);
}

function openText(phone, text) {
  location.href = `sms:${phone}${isIOS ? '&' : '?'}body=${encodeURIComponent(text)}`;
}

// The shifts as a calendar file: the phone's calendar opens it and asks before adding the events.
async function addToCalendar(week) {
  const r = await call('ics', { week });
  if (r.error) return alertBox('Calendar', r.error);
  const file = new File([r.text], r.name, { type: 'text/calendar' });
  const url = URL.createObjectURL(file);
  const link = h('a', { href: url, style: 'display:none' });
  if (!isIOS) link.download = r.name;   // an iPhone opens a calendar file straight in its "add to calendar" sheet
  document.body.append(link); link.click(); link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 60000);
  const canShare = navigator.canShare && navigator.canShare({ files: [file] });
  const again = await sheet(close => [heading('Calendar file made'),
    body(isIOS ? `${r.count} shift(s). Your iPhone should now offer to add them to your calendar. If nothing appeared, share the file to Calendar instead.`
               : `${r.count} shift(s) saved as ${r.name}. Open the downloaded file and your calendar offers to add them.`),
    canShare ? secondary('Share the file', () => close('share')) : null, primary('Done', () => close(undefined))]);
  if (again === 'share') { try { await navigator.share({ files: [file], title: 'Shifts' }); } catch { /* closed */ } }
  if (current.screen === Week) show(Week, { week }, true);
}

// ---- home ----
async function Home() {
  const v = await call('home');
  const kids = [h('div', { class: 'row', style: 'margin-top:8px' }, h('div', { class: 'grow' }, title('Hi ' + v.first)), h('button', { class: 'pill', onclick: () => show(Settings) }, 'Profile'))];
  kids.push(installCard());
  if (v.justSetUp) kids.push(card([heading("✓ You're set up"), small('From now on, just photograph each new week.', 'ink')], 'ok'));
  let headEl, countEl;
  if (v.next) {
    const n = v.next;
    const shift = card([headEl = h('div', { class: 'head' }, n.head), h('div', { class: 'date' }, n.date), h('div', { class: 'times' }, n.times), h('div', { class: 'sub' }, n.sub),
      countEl = h('div', { class: 'count' }, n.countdown), h('div', { class: 'hint' }, 'Double-tap to see who you work with that day')], 'shift');
    let lastTap = 0;
    shift.addEventListener('click', () => { const now = Date.now(); if (now - lastTap < 450 && n.week) show(Coworkers, { week: n.week, day: n.day }); lastTap = now; });
    kids.push(shift);
  } else kids.push(card([heading('No upcoming shift'), small(v.noWeeks ? "Scan this week's schedule to see your next shift here." : 'The weeks scanned so far have no shift still to come. Scan the new schedule when it\'s posted.', 'ink')]));
  kids.push(h('button', { class: 'swipe', onclick: () => show(Options) }, 'Swipe left for options  ›'));
  kids.push(card([heading('Recent weeks'), v.weeks.length === 0 ? small("No weeks scanned yet. Photograph this week's schedule to start.", 'ink') : null,
    h('div', { class: 'list' }, v.weeks.map(w => h('div', { class: 'row', style: 'cursor:pointer', onclick: () => show(Week, { week: w.week }) },
      h('div', { class: 'grow' }, h('div', { style: 'font-weight:700;font-size:16px' }, w.title), small(w.sub)), h('span', { class: 'chip ' + (w.tone === 'ok' ? '' : w.tone) }, w.status))))]));
  const scan = async camera => { const file = await pickPhoto(camera); if (file) show(Reading, { mode: 'scan', file }); };
  page(kids, [primary("Scan this week's schedule", () => scan(true)), secondary('Choose a photo', () => scan(false))]);
  swipes.left = () => show(Options);
  // Keeps the time to the shift current while the screen is open.
  const timer = setInterval(async () => {
    if (current.screen !== Home || !v.next || coworkerRun) return;
    const now = await call('home');
    if (current.screen !== Home) return;
    if (!now.next || now.next.day !== v.next.day) return show(Home, {}, true);
    headEl.textContent = now.next.head; countEl.textContent = now.next.countdown;
  }, 20000);
  leave = () => clearInterval(timer);
}

// ---- who's working ----
async function Coworkers({ week, day }) {
  const v = await call('coworkers', { week, day });
  if (v.error) return home();
  let open = v.open;
  const buttons = v.days.map((d, i) => h('button', { onclick: () => { open = i; fill(); } }, d.dow, h('br'), String(d.n)));
  const list = h('div', { class: 'list' });
  const row = (name, time, chip, bold) => h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', { style: bold ? 'font-weight:700' : '' }, name), small(time, bold ? 'ink' : '')), chip ? h('span', { class: 'chip' }, chip) : null);
  function fill() {
    buttons.forEach((b, i) => b.classList.toggle('on', i === open));
    const d = v.days[open];
    list.replaceChildren(row('You', d.you, null, true), ...d.rows.map(r => row(r.name, r.time, r.together ? 'With you' : null)),
      ...(d.rows.length === 0 ? [small('No coworker shifts were read for this day.', 'ink')] : []),
      ...(d.unread.length ? [small("Couldn't read: " + d.unread.join('; '))] : []));
  }
  fill();
  const toWeek = () => show(Week, { week: v.week });
  // A swipe moves to the stored week after or before, on the same weekday; a double tap on the title opens the user's whole week.
  const other = to => () => {
    const [y, m, d] = to.split('-').map(Number), on = new Date(Date.UTC(y, m - 1, d + open));
    show(Coworkers, { week: to, day: on.toISOString().slice(0, 10) }, true);
  };
  const head = title(v.title);
  let lastTap = 0;
  head.addEventListener('click', () => { const now = Date.now(); if (now - lastTap < 450) toWeek(); lastTap = now; });
  const hint = [v.earlier && v.later ? 'Swipe left or right for the next or previous week.' : v.later ? 'Swipe left for the next week.' : v.earlier ? 'Swipe right for the previous week.' : '',
    'Double-tap the week title for your whole week.'].filter(Boolean).join(' ');
  page([label("WHO'S WORKING"), head, h('div', { class: 'days' }, buttons), card([list]),
    h('p', { class: 'small', style: 'color:var(--primary);font-weight:600' }, hint),
    small('Read once from the photo and not double-checked like your own row. "Couldn\'t read" means something was printed that wasn\'t a clear shift.')],
    [secondary('Back', back)]);
  swipes.left = v.later ? other(v.later) : null; swipes.right = v.earlier ? other(v.earlier) : null;
}

// ---- profile and options ----
async function Settings() {
  const v = await call('settings');
  const keep = h('input', { type: 'checkbox', checked: v.keep });
  keep.addEventListener('change', () => call('settingsKeep', { on: keep.checked }));
  page([
    label('PROFILE'), title('Your profile'),
    tappable('Your details', v.details, 'Change your details', () => show(Profile, { edit: true })),
    tappable('How your schedule is read', v.reading, 'Redo setup with a new photo', () => show(Photo)),
    tappable('Get your shifts by text', ['Show your code to a coworker who has Shift Scanner. Each time they scan the schedule, they can text you your shifts.'], 'Show my code', () => show(MyCode)),
    tappable('Text coworkers their shifts', [v.followers], v.followerCount === 0 ? "Scan a coworker's code" : 'Add or remove people', () => show(Followers)),
    card([h('div', { class: 'row' }, h('div', { class: 'grow' }, heading("Keep coworkers' shifts")), h('label', { class: 'switch' }, keep, h('span'))),
      small("After your own week is read, the other rows' names and shift times are read too and kept on this device only. They never go to a calendar and are never sent anywhere.", 'ink'),
      small(v.stored, 'ink'),
      v.hasStored ? textButton('Delete the stored coworker shifts', async () => {
        if (await confirmBox("Coworkers' shifts", 'Delete all the coworker shifts stored on this device? Your own weeks are kept.', 'Delete')) { await call('coworkersClear'); show(Settings, {}, true); }
      }) : null]),
    card([heading('Where everything is kept'), small("In this browser's storage on this device, and nowhere else. Clearing this site's data in the browser's settings removes your setup and weeks.", 'ink')]),
    h('button', { class: 'small', style: 'background:none;align-self:center;padding:14px 8px;text-decoration:underline', onclick: askIPhoneApp }, 'Advanced: full iPhone app'),
  ], [secondary('Back', back)]);
}

async function MyCode() {
  const phone = h('input', { type: 'tel', placeholder: 'e.g. 555 010 2030', autocomplete: 'tel' });
  const problem = small('', 'warn'), holder = h('div', { style: 'display:flex;flex-direction:column;gap:10px' });
  function draw(v) {
    problem.textContent = v.error || '';
    if (document.activeElement !== phone) phone.value = v.phone || '';
    holder.replaceChildren(...(v.qr ? [qrPicture(v.qr), small(v.under, 'ink center')] : []));
  }
  const showCode = async () => { phone.blur(); draw(await call('myCode', { phone: phone.value })); };
  phone.addEventListener('keydown', e => { if (e.key === 'Enter') showCode(); });
  page([
    label('PROFILE'), title('Get your shifts by text'),
    body('A coworker who has Shift Scanner photographs this code once. After that, each time they scan the schedule, their app offers to text you your shifts.', 'muted'),
    h('div', { class: 'field' }, body('Your mobile number'), phone, problem),
    card([holder, small('The code holds your name as printed on the schedule, this number and your key. The key locks the texts sent to you: only someone who photographed this code can send a week your app accepts. It is shown here and nowhere else.'),
      textButton('Make a new key', async () => {
        if (await confirmBox('Make a new key?', 'Everyone who scanned your code before will have to scan the new one. Texts made with the old key will be refused.', 'New key')) draw(await call('newKey'));
      })]),
    card([heading('When a shift text arrives'), small("A web page can't read text messages. Copy the whole message in your texting app and paste it here.", 'ink'),
      secondary('Paste a shift text', async () => {
        const pasted = await promptBox('Paste the text', 'Paste the whole message you were sent.', 'Here are your shifts…', 'Add');
        if (!pasted || !pasted.trim()) return;
        const r = await call('paste', { text: pasted });
        alertBox(r.title, r.message || r.error);
      })]),
  ], [primary('Show my code', showCode), secondary('Back', back)]);
  draw(await call('myCode'));
}

async function Followers() {
  const list = h('div', { class: 'list' });
  const fill = v => list.replaceChildren(heading('People you text'), ...(v.people.length === 0 ? [small('Nobody yet.', 'ink')] : []),
    ...v.people.map(f => h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', null, f.name), small(f.phone)),
      h('button', { class: 'pill remove', onclick: async () => fill(await call('followerRemove', { phone: f.phone })) }, 'Remove'))));
  const add = async camera => {
    const file = await pickPhoto(camera);
    if (!file) return;
    let photo;
    try { photo = await pixelsOf(file); } catch { return alertBox('Photo', "That photo couldn't be opened."); }
    const r = await call('followerScan', {}, photo);
    if (!r.confirm) return alertBox(r.title, r.message || r.error);
    if (await confirmBox(r.title, r.message, 'Add')) fill(await call('followerAdd', r.confirm));
  };
  page([
    label('PROFILE'), title('Text coworkers their shifts'),
    body('Ask the coworker to open Profile › Show my code on their phone, then photograph it. After each schedule you scan, you get a button that opens a text to them with their shifts; you press send.', 'muted'),
    card([list]),
    small('Their row is read twice, like your own. A day that isn\'t clear is sent as "couldn\'t be read", never as a guess.'),
  ], [primary("Scan a coworker's code", () => add(true)), secondary('Choose a photo of a code', () => add(false)), secondary('Back', back)]);
  fill(await call('followers'));
}

async function Options() {
  const option = (icon, head, text, screen) => card([h('div', { class: 'row' }, h('div', { style: 'font-size:26px;width:44px' }, icon), h('div', { class: 'grow' }, heading(head), small(text, 'ink')), h('div', { style: 'font-size:26px;color:var(--primary)' }, '›'))], '', () => show(screen));
  page([
    label('OPTIONS'), title('Options'),
    option('🔳', 'My code', 'Show the code a coworker scans to text you your shifts.', MyCode),
    option('💬', 'People I text', 'Coworkers who get their shifts from your scans.', Followers),
    option('📲', 'Share the app', 'Show a code that opens Shift Scanner on another phone.', ShareApp),
    option('👤', 'Profile and setup', 'Your details, how the schedule is read, coworkers.', Settings),
  ], [secondary('Back', back)]);
  swipes.right = back;
}

async function ShareApp() {
  const here = location.origin + location.pathname.replace(/index\.html$/, '');
  const [web, apk] = await Promise.all([call('qr', { text: here }), call('qr', { text: ANDROID_APK })]);
  let which = 'web';
  const holder = h('div', { style: 'display:flex;flex-direction:column;gap:10px' });
  const a = h('button', { class: 'pill on' }, 'Any phone (web)'), b = h('button', { class: 'pill' }, 'Android app');
  const fill = () => {
    a.classList.toggle('on', which === 'web'); b.classList.toggle('on', which === 'apk');
    holder.replaceChildren(qrPicture(which === 'web' ? web.qr : apk.qr), small(which === 'web' ? here : ANDROID_APK, 'center'),
      small(which === 'web' ? "Point another phone's camera at this code. It opens Shift Scanner in that phone's browser; nothing to install. On an iPhone, add it to the Home Screen from Safari's Share menu."
        : "Point an Android phone's camera at this code. It downloads the newest Shift Scanner for Android; tapping the downloaded file installs it.", 'ink'));
  };
  a.onclick = () => { which = 'web'; fill(); }; b.onclick = () => { which = 'apk'; fill(); };
  fill();
  page([label('OPTIONS'), title('Share the app'), h('div', { class: 'row' }, a, b), card([holder]),
    small('This device sends nothing: the other phone opens the page or downloads the app itself.')], [secondary('Back', back)]);
  swipes.right = back;
}

// The full iPhone app, put on for free. Apple lets a free app run seven days per signing, so the steps
// use SideStore, which signs it on the phone and renews it by itself. Ticks are remembered on this device.
// The steps are too much for most people, so the way in is a small link at the bottom of Profile, and it
// asks first whether the words the steps use are familiar.
async function askIPhoneApp() {
  const terms = ['Sideloading an app, and what an .ipa file is', 'Setting up a VPN profile on the iPhone', 'Developer Mode, and trusting a developer app in Settings',
    'Signing an app with your own Apple Account, and the 7-day limit', 'A pairing file between the iPhone and a computer', 'Building an automation in the Shortcuts app'];
  const go = await sheet(close => [
    h('h2', { class: 'warn' }, 'Only for very experienced users'),
    body("You don't need this. The page you're using now does the same job on an iPhone and never expires."),
    body('Putting the full app on an iPhone for free takes a computer, about an hour, and several other tools. It can stop working after an iPhone update, and nobody can help if a step goes wrong.'),
    card([heading('Are you familiar with all of these?'), h('div', { class: 'list' }, terms.map(t => h('div', { class: 'small ink' }, t)))], 'bad'),
    primary('No, take me back', () => close(false)),
    textButton('Yes, I know all of these', () => close(true))]);
  if (go) show(IPhoneApp);
}

async function IPhoneApp() {
  const link = (text, href) => h('a', { href, target: '_blank', rel: 'noopener', style: 'color:var(--primary);font-weight:700' }, text);
  let done = {};
  try { done = JSON.parse(localStorage.getItem('iphone-steps') || '{}'); } catch { /* start fresh */ }
  const step = (id, head, ...lines) => {
    const box = h('input', { type: 'checkbox', checked: !!done[id], style: 'width:22px;height:22px;flex:none;accent-color:var(--primary)' });
    box.addEventListener('change', () => { done[id] = box.checked; try { localStorage.setItem('iphone-steps', JSON.stringify(done)); } catch { /* not kept */ } });
    return h('div', { class: 'row', style: 'align-items:flex-start;gap:12px' }, box, h('div', { class: 'grow' }, h('div', { style: 'font-weight:700' }, head), lines.map(l => h('p', { class: 'small ink', style: 'margin-top:4px' }, l))));
  };
  const part = (head, ...kids) => card([heading(head), h('div', { class: 'list' }, kids)]);
  page([
    label('PROFILE · ADVANCED'), title('The iPhone app'),
    body("You don't need this: the page you're using now does the same job on an iPhone and never expires. The full app adds one thing, putting shifts straight into your calendar without a file.", 'muted'),
    card([heading('How the free route works'),
      small('Apple only lets an app installed for free run for 7 days at a time. An app called SideStore, which lives on your iPhone, signs Shift Scanner with your own Apple Account and renews it by itself before the 7 days are up. A computer is needed once, to put SideStore on.', 'ink'),
      small('Limits Apple sets for free accounts: 3 such apps on the phone at once (SideStore counts as one).', 'ink'),
      small('This iPhone build is new: it has not been tried on a real iPhone yet.', 'warn')], 'ok'),
    part('Once: what you need',
      step('need', 'Gather these', 'An iPhone on iOS 15 or later, with a passcode.', 'A computer (Windows, Mac or Linux) and the iPhone\'s USB cable.', 'Your Apple Account email and password. They are typed into SideStore\'s tools, never into Shift Scanner.', 'Wi-Fi, and about 20 minutes.')),
    part('Once: put SideStore on the iPhone',
      step('guide', 'Open SideStore\'s own guide', ['These steps follow it. If anything here differs from what you see, their guide wins: ', link('docs.sidestore.io', 'https://docs.sidestore.io/docs/installation/prerequisites'), '.']),
      step('vpn', 'On the iPhone: set up the VPN it asks for', 'Follow the "Preparing Your Devices" part of the guide. The VPN stays on the phone and sends nothing out; SideStore uses it to install and renew apps.'),
      step('iloader', 'On the computer: install iloader', 'It is the small program from the same guide that puts SideStore on the phone.'),
      step('install', 'Plug the iPhone in and install SideStore', 'Open iloader, sign in with your Apple Account, pick your iPhone, and choose "Install SideStore (Stable)". Tap Trust on the phone if it asks.'),
      step('trust', 'On the iPhone: allow it', 'Settings › General › VPN & Device Management: tap your Apple Account under "Developer App" and trust it.', 'Settings › Privacy & Security › Developer Mode: turn it on. The phone restarts.'),
      step('signin', 'Open SideStore and sign in', 'Turn the VPN on first. Sign in with the same Apple Account, open "My Apps", and tap the "7 DAYS" counter beside SideStore once to finish its setup.')),
    part('Once: add Shift Scanner',
      step('ipa', 'Download the app file on the iPhone', ['Tap ', link('ShiftScanner.ipa', IPHONE_IPA), ' in Safari and choose Download. It is saved in the Files app under Downloads.']),
      step('add', 'Add it in SideStore', 'With the VPN on, open SideStore › My Apps, tap +, and pick ShiftScanner.ipa. After a minute Shift Scanner appears on your Home Screen.')),
    part('Make the renewal automatic',
      step('auto1', 'Let SideStore renew in the background', 'SideStore renews its apps by itself when the iPhone is on Wi-Fi with the VPN on. Leave the VPN on, or use the next step.'),
      step('auto2', 'Add a daily automation (recommended)', 'Open the Shortcuts app › Automation › + › Time of Day, pick a time you are usually home, and set it to run daily without asking.', 'Add two actions: "Set VPN" to turn the SideStore VPN on, then SideStore\'s "Refresh All Apps".', 'If Shortcuts says the refresh "took too long", check SideStore › Settings › View Refresh Attempts: it usually still succeeded.'),
      step('auto3', 'Know the one thing that can break it', 'After an iOS update the link between SideStore and the phone can expire. SideStore then says it can\'t renew, and the computer is needed once more (the guide calls it replacing the pairing file). Shift Scanner keeps your weeks.')),
    card([heading('If the app stops opening'), small('That means 7 days passed without a renewal. Nothing is lost: open SideStore with the VPN on and tap the day counter beside Shift Scanner, and it opens again with your setup and weeks.', 'ink')]),
    small('SideStore and iloader are separate free projects, not part of Shift Scanner.'),
  ], [secondary('Back', back)]);
  swipes.right = back;
}

// ---- start ----
async function start() {
  page([h('div', { style: 'height:90px' }), h('div', { class: 'spinner' }), h('h2', { class: 'center' }, 'Shift Scanner'), small('Getting ready… the first time takes a little longer.', 'center')]);
  if ('serviceWorker' in navigator) navigator.serviceWorker.register('sw.js').catch(() => {});
  try {
    const r = await call('start');
    if (r.setUp) home(); else show(Welcome);
  } catch (e) {
    page([h('div', { style: 'height:60px' }), title("Shift Scanner couldn't start"), body(String(e.message || e), 'muted'),
      small('It needs a recent browser: Safari on iOS 16.4 or later, or a current Chrome, Edge or Firefox.')], [primary('Try again', () => location.reload())]);
  }
}
start();
