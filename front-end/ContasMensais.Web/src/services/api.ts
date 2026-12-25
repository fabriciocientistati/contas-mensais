import axios from 'axios'
import type { Profile } from '../finance'

const api = axios.create({
  baseURL: import.meta.env.VITE_API_URL || '/api',
  withCredentials: true,
  timeout: 25000,
  headers: { 'X-App-Request': '1' },
})
let user: Profile | null = null
let owner = ''
let lifetime = new AbortController()
let active = new WeakSet<object>()
export function switchContext(next: Profile | null, space = '') {
  lifetime.abort()
  lifetime = new AbortController()
  active = new WeakSet()
  user = next
  owner = space
}
export function resetView(reason: 'expired' | 'revoked' | 'changed') {
  switchContext(null)
  window.dispatchEvent(new CustomEvent('session:reset', { detail: reason }))
}
api.interceptors.request.use(
  (config) => {
    const path = config.url || ''
    const guest = ['/auth/login', '/auth/me', '/auth/recuperar', '/auth/aceitar-convite'].includes(path)
    if (!user && !guest) throw new axios.CanceledError('Sessão encerrada.')
    if (user && !guest && config.method !== 'get') config.headers.set('X-CSRF-Token', user.csrfToken)
    const summary = path === '/notificacoes/resumo' && config.headers.has('X-Espaco')
    if (
      user &&
      owner &&
      !summary &&
      user.id !== owner &&
      !/^\/(auth|familia|espacos|usuarios|legado)(\/|$)/.test(path)
    )
      config.headers.set('X-Espaco', owner)
    if (!config.signal) config.signal = lifetime.signal
    active.add(config)
    return config
  },
  (error) => {
    throw error
  },
  { synchronous: true },
)
api.interceptors.response.use(
  (response) => {
    if (!active.has(response.config)) throw new axios.CanceledError('Sessão alterada.')
    return response
  },
  (error) => {
    if (axios.isAxiosError(error) && error.config && active.has(error.config) && user) {
      if (error.response?.status === 401) resetView('expired')
      if (
        error.response?.status === 403 &&
        owner &&
        owner !== user.id &&
        error.config.headers.get('X-Espaco') === owner
      )
        resetView('revoked')
    }
    return Promise.reject(error)
  },
)
export default api
