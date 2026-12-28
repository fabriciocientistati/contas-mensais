// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import FormularioNovaConta from '../components/FormularioNovaConta'
import api from '../services/api'
import type { Entry, Summary } from '../finance'

const summary = {
  today: '2026-12-28',
  wallets: [{ id: 'w1', name: 'Banco' }],
  categories: [],
} as unknown as Summary
const entry = (extra: Partial<Entry> = {}) =>
  ({
    id: 'e1',
    kind: 'receita',
    description: 'Salário',
    amountCents: 100000,
    dueDate: '2026-12-31',
    walletId: 'w1',
    seriesId: 's1',
    seriesKind: 'recorrente',
    cancelled: false,
    paidDate: null,
    version: 1,
    ...extra,
  }) as Entry

describe('Valor real ao confirmar', () => {
  let root: Root
  let container: HTMLDivElement
  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
    HTMLDialogElement.prototype.showModal = function () {
      this.open = true
    }
    HTMLDialogElement.prototype.close = function () {
      this.open = false
    }
    vi.spyOn(api, 'get').mockImplementation(((path: string) =>
      Promise.resolve({ data: path.endsWith('/historico') ? [] : {} })) as typeof api.get)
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
  async function open(item: Entry) {
    const none = () => {}
    await act(async () =>
      root.render(
        <FormularioNovaConta
          {...{ summary, year: 2026, month: 12, readOnly: false, refresh: none, onClose: none, cards: none }}
          newWallet={none}
          entry={item}
          quick
        />,
      ),
    )
    return vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
  }
  const type = (value: string) =>
    act(() => {
      const input = container.querySelector<HTMLInputElement>('input[inputmode=decimal]')!
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(input, value)
      input.dispatchEvent(new Event('input', { bubbles: true }))
    })
  const submit = () =>
    act(async () => {
      container.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })
  const text = () => container.textContent!.replace(/\u00a0/g, ' ')

  it('desconta só neste mês, a menos que a pessoa escolha os próximos', async () => {
    const post = await open(entry())
    expect(container.querySelector<HTMLInputElement>('input[inputmode=decimal]')!.value).toBe('1000,00')
    type('900,00')
    expect(text()).toContain('R$ 100,00 a menos que o previsto. Os próximos meses continuam em R$ 1.000,00.')
    await submit()
    expect(post).toHaveBeenCalledWith(
      '/lancamentos/e1/pagar',
      expect.objectContaining({ amountCents: 90000, scope: 'one' }),
    )
  })
  it('leva um aumento para os próximos meses', async () => {
    const post = await open(entry())
    type('1200,00')
    act(() => container.querySelector<HTMLInputElement>('.amount-next input')!.click())
    expect(text()).toContain('Os próximos meses também passam para R$ 1.200,00.')
    await submit()
    expect(post).toHaveBeenCalledWith(
      '/lancamentos/e1/pagar',
      expect.objectContaining({ amountCents: 120000, scope: 'future' }),
    )
  })
  it('ajusta uma receita extra sem falar em próximos meses', async () => {
    const post = await open(entry({ seriesId: null, seriesKind: null }))
    type('1300')
    expect(text()).toContain('Muda somente este lançamento.')
    expect(container.querySelector('.amount-next')).toBeNull()
    type('0')
    await submit()
    expect(post).not.toHaveBeenCalled()
    type('1000')
    await submit()
    expect(post.mock.calls[0][1]).not.toHaveProperty('amountCents')
  })
})
