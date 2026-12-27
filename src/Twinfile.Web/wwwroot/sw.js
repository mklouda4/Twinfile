// Aby šel web nainstalovat jako aplikace a uměl říct, že neběží. Soubory, výpisy složek ani odpovědi serveru
// se schválně neukládají: v prohlížeči nemá po odhlášení zůstat nic z disku.
const CACHE = "twinfile-offline-1";
const OFFLINE = "/offline.html";
const FILES = [OFFLINE, "/css/ds/tokens.css", "/css/ds/base.css", "/app.css", "/js/app.js", "/icons/app-192.png"];
const PAGES = ["/", "/explorer", "/compare", "/browse"];

self.addEventListener("install", e => {
  self.skipWaiting();
  e.waitUntil(caches.open(CACHE).then(cache => cache.addAll(FILES.map(url => new Request(url, { cache: "reload" })))));
});

self.addEventListener("activate", e => e.waitUntil((async () => {
  for (const name of await caches.keys()) if (name.startsWith("twinfile-") && name !== CACHE) await caches.delete(name);
  await clients.claim();
})()));

self.addEventListener("fetch", e => {
  const url = new URL(e.request.url);
  if (e.request.method !== "GET" || url.origin !== location.origin) return;
  // Stahování a přihlášení jdou mimo, náhradní stránka patří jen k obyčejným stránkám.
  const saved = e.request.mode === "navigate" ? PAGES.includes(url.pathname) && OFFLINE : FILES.includes(url.pathname) && url.pathname;
  if (saved) e.respondWith(fetch(e.request).catch(async () => await caches.match(saved) ?? Response.error()));
});
