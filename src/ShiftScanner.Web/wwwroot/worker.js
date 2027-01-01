// Runs the reading code off the page's main thread, as a module worker. Nothing here talks to a server:
// the photo, the text reader and the stored weeks all stay in this browser.
let api, tess, calls, lastSaved = '', readerMs = 0;

// ---- the browser's own storage (IndexedDB): one record holding the app's small files ----
function store(mode) {
  return new Promise((resolve, reject) => {
    const open = indexedDB.open('shift-scanner', 1);
    open.onupgradeneeded = () => open.result.createObjectStore('kv');
    open.onerror = () => reject(open.error);
    open.onsuccess = () => resolve(open.result.transaction('kv', mode).objectStore('kv'));
  });
}
async function loadFiles() {
  try {
    const kv = await store('readonly');
    return await new Promise(resolve => { const get = kv.get('files'); get.onsuccess = () => resolve(get.result || '{}'); get.onerror = () => resolve('{}'); });
  } catch { return '{}'; }
}
async function saveFiles() {
  const now = calls.ExportFiles();
  if (now === lastSaved) return;
  try {
    const kv = await store('readwrite');
    await new Promise((resolve, reject) => { const put = kv.put(now, 'files'); put.onsuccess = resolve; put.onerror = () => reject(put.error); });
    lastSaved = now;
  } catch (e) { postMessage({ storageProblem: String(e) }); }
}

async function start() {
  // The .NET runtime starts first, and before this worker has a message handler (it does not come up otherwise).
  const { dotnet } = await import('./_framework/dotnet.js');
  const runtime = await dotnet.create();
  postMessage({ stage: 'Loading the text reader' });

  const simd = WebAssembly.validate(new Uint8Array([0,97,115,109,1,0,0,0,1,5,1,96,0,1,123,3,2,1,0,10,10,1,8,0,65,0,253,15,253,98,11]));
  const core = simd ? 'tesseract-core-simd-lstm' : 'tesseract-core-lstm';
  const source = await (await fetch('ocr/' + core + '.js')).text();
  const TesseractCore = new Function(source + '; return TesseractCore;')();
  tess = await TesseractCore({ locateFile: f => 'ocr/' + f });
  tess.FS.writeFile('eng.traineddata', new Uint8Array(await (await fetch('ocr/eng.traineddata')).arrayBuffer()));
  api = new tess.TessBaseAPI();
  if (api.Init(null, 'eng', 1) !== 0) throw new Error('The text reader could not start.');
  api.SetVariable('preserve_interword_spaces', '1');
  api.SetVariable('user_defined_dpi', '300');

  runtime.setModuleImports('host', {
    ocr(view, mode, whitelist) {
      const began = performance.now();
      const bytes = view.slice();
      const at = tess._malloc(bytes.length);
      tess.HEAPU8.set(bytes, at);
      const pix = tess._pixReadMem(at, bytes.length);
      tess._free(at);
      api.SetPageSegMode(mode);
      api.SetVariable('tessedit_char_whitelist', whitelist);
      api.SetImage(pix);
      api.Recognize(null);
      const text = api.GetUTF8Text();
      const confidence = api.MeanTextConf();
      api.Clear();
      const holder = tess._malloc(4);
      tess.setValue(holder, pix, 'i32');
      tess._pixDestroy(holder);
      tess._free(holder);
      readerMs += performance.now() - began;
      return confidence + String.fromCharCode(10) + text;
    },
  });
  const config = runtime.getConfig();
  calls = (await runtime.getAssemblyExports(config.mainAssemblyName)).ShiftScanner.Web.Api;
  lastSaved = await loadFiles();
  calls.ImportFiles(lastSaved);
}

async function handle(e) {
  const { id, command, args, photo } = e.data;
  try {
    if (photo) calls.SetPhoto(new Uint8Array(photo.rgba), photo.width, photo.height);
    const began = performance.now();
    readerMs = 0;
    const result = JSON.parse(calls.Call(command, JSON.stringify(args || {})));
    // How long the request took, and how much of that was the text reader (for tuning).
    if (result && typeof result === 'object') result.timing = { ms: Math.round(performance.now() - began), readerMs: Math.round(readerMs) };
    let pixels = null;
    if (result && result.image) {
      const bytes = calls.TakeImage();
      pixels = bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength);
    }
    await saveFiles();
    postMessage({ id, result, pixels }, pixels ? [pixels] : []);
  } catch (err) {
    postMessage({ id, result: { error: String(err && err.message || err), title: 'Something went wrong', failed: true } });
  }
}

start().then(() => { self.onmessage = handle; postMessage({ ready: true }); })
       .catch(e => postMessage({ fatal: String(e && e.message || e) }));
