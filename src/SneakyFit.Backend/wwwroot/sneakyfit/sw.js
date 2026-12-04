const CACHE = 'sneakyfit-scanner-v4';
const ROOT = '/sneakyfit/';
const SHELL = [ROOT, ROOT + 'scanner.css', ROOT + 'scanner.js', ROOT + 'icon.svg?v=cat1', ROOT + 'icon-180.png?v=cat1', ROOT + 'icon-192.png?v=cat1', ROOT + 'icon-512.png?v=cat1', ROOT + 'cat-face.png', ROOT + 'sneakyfit-wordmark.png', ROOT + 'vendor/zxing-browser-0.1.5.min.js'];
self.addEventListener('install', event => { event.waitUntil(caches.open(CACHE).then(cache => cache.addAll(SHELL)).then(() => self.skipWaiting())); });
self.addEventListener('activate', event => { event.waitUntil(caches.keys().then(keys => Promise.all(keys.filter(key => key.startsWith('sneakyfit-scanner-') && key !== CACHE).map(key => caches.delete(key)))).then(() => self.clients.claim())); });
self.addEventListener('fetch', event => {
  const url = new URL(event.request.url);
  if (event.request.method !== 'GET' || url.origin !== self.location.origin || !SHELL.includes(url.pathname + url.search)) return;
  event.respondWith(fetch(event.request).then(response => {
    if (response.ok && response.type === 'basic') { const copy = response.clone(); event.waitUntil(caches.open(CACHE).then(cache => cache.put(event.request, copy))); }
    return response;
  }).catch(() => caches.match(event.request).then(response => response || Response.error())));
});
