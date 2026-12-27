/* global self */
self.addEventListener('push', (event) => {
  event.waitUntil(
    self.registration.showNotification('Contas Mensais', {
      body: 'Você tem lembretes de vencimento. Abra o aplicativo para consultar.',
      icon: '/pwa-192x192.png',
      badge: '/pwa-192x192.png',
      tag: 'vencimentos',
    }),
  )
})

self.addEventListener('notificationclick', (event) => {
  if (event.notification.tag !== 'vencimentos') return
  event.notification.close()
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((windows) => {
      const current = windows.find((window) => new URL(window.url).origin === self.location.origin)
      return current ? current.focus() : self.clients.openWindow('/')
    }),
  )
})
