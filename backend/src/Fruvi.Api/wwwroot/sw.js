// So notificacao: nao guarda paginas, entao o app continua sempre atualizado.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));

self.addEventListener('push', e => {
  let d = {};
  try { d = e.data.json(); } catch {}
  // aviso da equipe sai com o ícone do app da equipe
  const icon = String(d.url || '').startsWith('/equipe') ? '/equipe/icones/equipe-192.png' : '/icones/fruvi-192.png?v=2';
  e.waitUntil(self.registration.showNotification(d.title || 'Fruvi', {
    body: d.body || '', tag: d.tag || undefined, icon, data: { url: d.url || '/' }
  }));
});

self.addEventListener('notificationclick', e => {
  e.notification.close();
  const url = new URL(e.notification.data?.url || '/', self.location.origin);
  if (url.origin !== self.location.origin) return;
  e.waitUntil((async () => {
    const open = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
    const same = open.find(c => new URL(c.url).pathname === url.pathname);
    if (!same) return self.clients.openWindow(url.href);
    same.postMessage({ fruviHash: url.hash });
    return same.focus();
  })());
});
