import api from '../services/api'

export const pushSupported = () =>
  'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window

export async function currentPushDevice() {
  if (!pushSupported()) return null
  const worker = await navigator.serviceWorker.getRegistration()
  return (await worker?.pushManager.getSubscription()) ?? null
}

export async function disablePushDevice() {
  const device = await currentPushDevice()
  if (!device) return
  try {
    await api.post('/avisos-vencimento/dispositivo/remover', { endpoint: device.endpoint }, { timeout: 4000 })
  } finally {
    await device.unsubscribe()
  }
}
