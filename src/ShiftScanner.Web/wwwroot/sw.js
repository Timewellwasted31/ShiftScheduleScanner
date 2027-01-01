// Keeps a copy of the app's own files so it opens with no connection. Nothing else is fetched or stored:
// photos and shifts never pass through here.
const CACHE = 'shift-scanner-v1';

self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', e => e.waitUntil(
  caches.keys().then(names => Promise.all(names.filter(n => n !== CACHE).map(n => caches.delete(n)))).then(() => self.clients.claim())));

// Files whose names carry a fingerprint never change, and the text reader's files are fixed per release.
const fixed = url => /\/_framework\/.+\.[a-z0-9]{10}\./.test(url.pathname) || url.pathname.includes('/ocr/');

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin) return;
  e.respondWith((async () => {
    const cache = await caches.open(CACHE);
    const kept = await cache.match(e.request, { ignoreSearch: true });
    if (kept && fixed(url)) return kept;
    try {
      // Everything else: the newest copy when online, the kept copy when not.
      const fresh = await fetch(e.request, { cache: 'no-cache' });
      if (fresh.ok) cache.put(e.request, fresh.clone());
      return fresh;
    } catch (err) {
      if (kept) return kept;
      throw err;
    }
  })());
});
