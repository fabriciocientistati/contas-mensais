// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { AxiosError, type AxiosResponse } from 'axios'
import SendMail from '../planning/SendMail'
import api from '../services/api'

let root: Root
let container: HTMLDivElement
const close = vi.fn()

beforeEach(() => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
  HTMLDialogElement.prototype.showModal = function () {
    this.open = true
  }
  HTMLDialogElement.prototype.close = function () {
    this.open = false
  }
  close.mockClear()
  container = document.createElement('div')
  document.body.append(container)
  root = createRoot(container)
})
afterEach(() => {
  act(() => root.unmount())
  container.remove()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

async function show(data: object) {
  vi.spyOn(api, 'get').mockResolvedValue({ data })
  await act(async () =>
    root.render(
      <SendMail kind="fatura" title="Enviar" body={{ cardId: 'c', due: '2027-01-01' }} onClose={close}>
        Texto
      </SendMail>,
    ),
  )
}
const submit = () =>
  act(async () => {
    container.querySelector('form')!.requestSubmit()
  })

it('envia a fatura para o endereço escolhido e fecha', async () => {
  await show({
    available: true,
    addresses: [
      { id: null, email: 'conta@example.invalid' },
      { id: 'r', email: 'casa@example.invalid' },
    ],
  })
  const post = vi.spyOn(api, 'post').mockResolvedValue({})
  container.querySelector('select')!.value = '1'
  await submit()
  expect(post).toHaveBeenCalledExactlyOnceWith('/avisos-email/envios/fatura', {
    cardId: 'c',
    due: '2027-01-01',
    destination: 'r',
  })
  expect(close).toHaveBeenCalledOnce()
})

it('mantém a janela aberta e explica a espera entre envios', async () => {
  await show({ available: true, addresses: [{ id: null, email: 'conta@example.invalid' }] })
  vi.spyOn(api, 'post').mockRejectedValue(
    new AxiosError('', '', undefined, undefined, {
      status: 429,
      data: { detail: 'Aguarde dois minutos para repetir.' },
    } as AxiosResponse),
  )
  await submit()
  expect(container.querySelector('[role=alert]')!.textContent).toBe('Aguarde dois minutos para repetir.')
  expect(close).not.toHaveBeenCalled()
})

it('orienta quem não tem endereço confirmado, sem oferecer o envio', async () => {
  await show({ available: true, addresses: [] })
  expect(container.textContent).toContain('Você ainda não tem um e-mail confirmado')
  expect(container.querySelector('select')).toBeNull()
  expect(container.querySelector('.btn.primary')).toBeNull()
})
