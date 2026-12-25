// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AxiosError, type AxiosResponse, type InternalAxiosRequestConfig } from 'axios'
import type { Profile } from '../finance'
import api, { switchContext } from '../services/api'

const profile = (id: string): Profile => ({
  id,
  nome: id,
  email: id + '@example.invalid',
  csrfToken: crypto.randomUUID(),
  expiresAt: new Date(Date.now() + 60000).toISOString(),
  timeZone: 'America/Cuiaba',
  podeGerenciarUsuarios: false,
  podeAcessarFinanceiro: true,
  podeAcessarLegado: false,
})
const a = profile('a')
const b = profile('b')
const response = (config: InternalAxiosRequestConfig, status = 200): AxiosResponse => ({
  config,
  status,
  statusText: '',
  headers: {},
  data: {},
})
const failure = (config: InternalAxiosRequestConfig, status: number) =>
  new AxiosError('Teste', undefined, config, undefined, response(config, status))

describe('Separação de sessões e espaços no cliente HTTP', () => {
  const original = api.defaults.adapter
  const transport = vi.fn(async (config: InternalAxiosRequestConfig) => response(config))
  const reset = vi.fn()
  beforeEach(() => {
    api.defaults.adapter = transport
    window.addEventListener('session:reset', reset)
  })
  afterEach(() => {
    window.removeEventListener('session:reset', reset)
    switchContext(null)
    api.defaults.adapter = original
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('bloqueia as operações privadas sem sessão antes de enviar a requisição', async () => {
    await expect(api.get('/lancamentos')).rejects.toMatchObject({ code: 'ERR_CANCELED' })
    expect(transport).not.toHaveBeenCalled()
    const { config } = await api.get('/auth/me')
    expect(config.withCredentials).toBe(true)
    expect(config.headers.get('X-App-Request')).toBe('1')
    expect(config.headers.has('Authorization')).toBe(false)
  })

  it('envia CSRF nas escritas e o espaço selecionado somente em rotas financeiras', async () => {
    switchContext(a, b.id)
    const read = await api.get('/financeiro/resumo')
    expect(read.config.headers.get('X-Espaco')).toBe(b.id)
    expect(read.config.headers.has('X-CSRF-Token')).toBe(false)
    const write = await api.put('/orcamentos', {})
    expect(write.config.headers.get('X-CSRF-Token')).toBe(a.csrfToken)
    expect(write.config.headers.get('X-Espaco')).toBe(b.id)
    for (const path of ['/auth/me', '/usuarios', '/familia', '/espacos', '/legado']) {
      expect((await api.get(path)).config.headers.has('X-Espaco')).toBe(false)
    }
    switchContext(b)
    const own = await api.post('/lancamentos', {})
    expect(own.config.headers.has('X-Espaco')).toBe(false)
    expect(own.config.headers.get('X-CSRF-Token')).toBe(b.csrfToken)
  })

  it('consulta os contadores de outro espaço sem mudar o destino dos pagamentos', async () => {
    switchContext(a, b.id)
    const home = await api.get('/notificacoes/resumo', { headers: { 'X-Espaco': a.id } })
    expect(home.config.headers.get('X-Espaco')).toBe(a.id)
    const payment = await api.post('/lancamentos/conta/pagar', {}, { headers: { 'X-Espaco': a.id } })
    expect(payment.config.headers.get('X-Espaco')).toBe(b.id)
    const read = await api.post('/notificacoes/lidas', { all: true })
    expect(read.config.headers.get('X-Espaco')).toBe(b.id)
    expect(read.config.headers.get('X-CSRF-Token')).toBe(a.csrfToken)
  })

  it('mantém a sessão ao perder acesso a um espaço que não está aberto', async () => {
    switchContext(a, b.id)
    transport.mockImplementationOnce(async (config) => {
      throw failure(config, 403)
    })
    await expect(
      api.get('/notificacoes/resumo', { headers: { 'X-Espaco': 'outra-casa' } }),
    ).rejects.toBeInstanceOf(AxiosError)
    expect(reset).not.toHaveBeenCalled()
    expect((await api.get('/notificacoes')).config.headers.get('X-Espaco')).toBe(b.id)
  })

  it('cancela as requisições pendentes ao trocar de usuário', async () => {
    switchContext(a)
    const pending = api.get('/financeiro/resumo')
    switchContext(b)
    expect(transport.mock.calls[0][0].signal?.aborted).toBe(true)
    await expect(pending).rejects.toMatchObject({ code: 'ERR_CANCELED' })
  })

  it('descarta a resposta do espaço anterior mesmo com sinal de cancelamento externo', async () => {
    switchContext(a, b.id)
    const controller = new AbortController()
    const pending = api.get('/lancamentos', { signal: controller.signal })
    switchContext(a)
    expect(controller.signal.aborted).toBe(false)
    await expect(pending).rejects.toMatchObject({ code: 'ERR_CANCELED' })
  })

  it('um erro tardio da sessão anterior não encerra a nova', async () => {
    switchContext(a)
    transport.mockImplementationOnce(async (config) => {
      throw failure(config, 401)
    })
    const pending = api.get('/lancamentos', { signal: new AbortController().signal })
    switchContext(b)
    await expect(pending).rejects.toBeInstanceOf(AxiosError)
    expect(reset).not.toHaveBeenCalled()
    await expect(api.get('/lancamentos')).resolves.toHaveProperty('status', 200)
  })

  it.each([
    [401, 'expired'],
    [403, 'revoked'],
  ] as const)('bloqueia a visão compartilhada após a resposta %s', async (status, reason) => {
    switchContext(a, b.id)
    transport.mockImplementationOnce(async (config) => {
      throw failure(config, status)
    })
    await expect(api.get('/lancamentos')).rejects.toBeInstanceOf(AxiosError)
    expect(reset).toHaveBeenCalledWith(expect.objectContaining({ detail: reason }))
    await expect(api.post('/lancamentos', {})).rejects.toMatchObject({ code: 'ERR_CANCELED' })
    expect(transport).toHaveBeenCalledTimes(1)
  })

  it('falha de rede não grava nem repete uma ação de A na sessão de B', async () => {
    const legacy = JSON.stringify([{ action: 'synthetic' }])
    localStorage.setItem('offline-queue', legacy)
    switchContext(a)
    transport.mockImplementationOnce(async (config) => {
      throw new AxiosError('Offline', 'ERR_NETWORK', config)
    })
    await expect(api.post('/lancamentos', {})).rejects.toMatchObject({ code: 'ERR_NETWORK' })
    switchContext(null)
    switchContext(b)
    window.dispatchEvent(new Event('online'))
    await api.get('/lancamentos')
    expect(transport.mock.calls.map(([config]) => config.method)).toEqual(['post', 'get'])
    expect(localStorage.length).toBe(1)
    expect(localStorage.getItem('offline-queue')).toBe(legacy)
    expect(sessionStorage.length).toBe(0)
  })
})
