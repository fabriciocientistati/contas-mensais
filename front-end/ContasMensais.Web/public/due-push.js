/* global self */
self.addEventListener('push', (event) => {
  let alert
  try {
    alert = event.data?.json()
  } catch {
    // Sem conteúdo legível, vale o lembrete padrão.
  }
  const smart = alert?.tag === 'alertas' && typeof alert.body === 'string'
  event.waitUntil(
    self.registration.showNotification('Contas Mensais', {
      body: smart ? alert.body : 'Você tem lembretes de vencimento. Abra o aplicativo para consultar.',
      icon: '/pwa-192x192.png',
      badge: '/pwa-192x192.png',
      tag: smart ? 'alertas' : 'vencimentos',
    }),
  )
})

self.addEventListener('notificationclick', (event) => {
  if (!['vencimentos', 'alertas'].includes(event.notification.tag)) return
  event.notification.close()
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((windows) => {
      const current = windows.find((window) => new URL(window.url).origin === self.location.origin)
      return current ? current.focus() : self.clients.openWindow('/')
    }),
  )
})
