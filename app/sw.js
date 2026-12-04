// Gör att appen startar snabbt och kan läggas på hemskärmen. Data hämtas alltid färskt från servern.
const CACHE = 'skarmtid-v2';
const FILER = ['./', 'index.html', 'stil.css', 'app.js', 'vendor/supabase-2.119.0.js', 'manifest.webmanifest',
  'ikoner/ikon-192.png', 'ikoner/ikon-512.png', 'ikoner/apple-touch-icon.png'];

self.addEventListener('install', e => {
  e.waitUntil(caches.open(CACHE).then(c => c.addAll(FILER)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', e => {
  e.waitUntil(caches.keys()
    .then(nycklar => Promise.all(nycklar.filter(n => n !== CACHE).map(n => caches.delete(n))))
    .then(() => self.clients.claim()));
});

self.addEventListener('fetch', e => {
  const url = new URL(e.request.url);
  if (e.request.method !== 'GET' || url.origin !== location.origin) return; // API-anrop går direkt till servern
  // Nätet först (så att uppdateringar syns direkt), sparad kopia om nätet saknas.
  e.respondWith(
    fetch(e.request)
      .then(svar => {
        const kopia = svar.clone();
        caches.open(CACHE).then(c => c.put(e.request, kopia));
        return svar;
      })
      .catch(() => caches.match(e.request).then(s => s || caches.match('index.html'))));
});
