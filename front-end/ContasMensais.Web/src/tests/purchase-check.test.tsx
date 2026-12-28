// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import PurchaseCheck from '../planning/PurchaseCheck'
import DueAlertSettings from '../notifications/DueAlertSettings'
import type { Wallet } from '../finance'
import { purchaseVerdict, reserveTotal, type PurchaseResult } from '../planning/purchase-verdict'
import api from '../services/api'

const month = (number: number, before: number, after: number, hasIncome = true) => ({
  year: 2027,
  month: number,
  installmentCents: before - after,
  lowestBeforeCents: before,
  lowestCents: after,
  lowestDate: `2027-0${number}-10`,
  hasIncome,
  effect:
    before === after
      ? null
      : {
          date: `2027-0${number}-10`,
          cents: after,
          beforeCents: before,
          shortDate: after < 0 && before >= 0 ? `2027-0${number}-10` : null,
          worsens: before < 0,
        },
})
const result = (over: Partial<PurchaseResult> = {}): PurchaseResult => ({
  firstDate: '2027-01-10',
  lastDate: '2027-03-10',
  installmentCents: 10000,
  availableCents: null,
  months: [month(1, 50000, 40000), month(2, 50000, 30000), month(3, 50000, 20000, false)],
  budgets: [],
  ...over,
})
const plain = (text: string | null) => text!.replace(/\u00a0/g, ' ')

describe('Resposta da simulação', () => {
  it('diferencia caber, passar do orçamento e faltar saldo', () => {
    const ok = purchaseVerdict(result(), 30000)
    expect(ok.tone).toBe('ok')
    expect(plain(ok.reasons[0])).toBe('Com a compra, o menor saldo seria de R$ 200,00 em 10/03/2027.')

    const budgets = [
      { year: 2027, month: 1, limitCents: 20000, spentCents: 15000, afterCents: 25000 },
      { year: 2027, month: 2, limitCents: 20000, spentCents: 0, afterCents: 10000 },
    ]
    const warn = purchaseVerdict(result({ budgets }), 30000, 'Lazer')
    expect(warn.tone).toBe('warn')
    expect(plain(warn.reasons[0])).toBe('Passa do limite de Lazer em janeiro por R$ 50,00.')

    const bad = purchaseVerdict(result({ months: [month(1, 50000, 40000), month(2, 5000, -100)] }), 30000)
    expect(bad).toMatchObject({ tone: 'bad', reasons: ['O saldo ficaria negativo em 10/02/2027.'] })
  })

  it('percebe uma falta nova em outro dia de um mês que já começa negativo', () => {
    const hidden = {
      ...month(1, -10000, -10000),
      effect: { date: '2027-01-05', cents: -5000, beforeCents: 190000, shortDate: '2027-01-05', worsens: false },
    }
    const verdict = purchaseVerdict(result({ months: [hidden] }), 195000)
    expect(verdict.tone).toBe('bad')
    expect(verdict.reasons).toContain('O saldo ficaria negativo em 05/01/2027.')
  })

  it('não culpa a compra por um saldo que já ficaria negativo e confere o cartão', () => {
    const months = [month(1, -100, -10100), month(2, 5000, -100)]
    expect(purchaseVerdict(result({ months }), 30000).reasons[0]).toContain('A compra aumenta a falta')
    // Janeiro já está no vermelho, mas a primeira parcela só vence depois.
    const later = purchaseVerdict(result({ months: [month(1, -100, -100), month(2, 50000, 40000)] }), 30000)
    expect(later).toMatchObject({ tone: 'warn', title: 'A compra cabe, mas atenção a janeiro' })
    expect(plain(later.reasons.join(' '))).toBe(
      'Mesmo sem a compra, já falta saldo em janeiro. Com a compra, o menor saldo seria de R$ 400,00 em 10/02/2027.',
    )
    expect(purchaseVerdict(result({ availableCents: 29999 }), 30000).title).toBe('Não cabe no limite do cartão')
    expect(purchaseVerdict(result({ availableCents: 30000 }), 30000).tone).toBe('ok')
  })
})

describe('Reserva na simulação', () => {
  const wallet = (id: string, kind: Wallet['kind'], balanceCents: number) => ({ id, kind, balanceCents }) as Wallet

  it('soma reservas e contas ligadas a metas, uma vez cada', () => {
    const wallets = [
      wallet('c', 'carteira', 9000),
      wallet('r', 'reserva', 5000),
      wallet('m', 'banco', 700),
      wallet('n', 'reserva', -400),
    ]
    expect(reserveTotal(wallets, [{ walletId: 'm' }, { walletId: 'r' }, { walletId: null }])).toBe(5700)
  })

  it('avisa quando a compra usaria a reserva e quanto', () => {
    // O menor saldo é R$ 200,00 com a compra e R$ 500,00 sem ela.
    const uses = purchaseVerdict(result(), 30000, undefined, 45000)
    expect(uses).toMatchObject({ tone: 'warn', title: 'Cabe, mas usaria sua reserva' })
    expect(plain(uses.reasons[0])).toBe('Usaria R$ 250,00 da sua reserva em 10/03/2027.')
    expect(plain(purchaseVerdict(result(), 30000, undefined, 60000).reasons[0])).toBe(
      'Sem a compra, as contas já usariam R$ 100,00 da reserva. Com ela, seriam R$ 400,00 em 10/03/2027.',
    )
    const free = purchaseVerdict(result(), 30000, undefined, 20000)
    expect(free.tone).toBe('ok')
    expect(plain(purchaseVerdict(result(), 30000, undefined, 15000).reasons[0])).toBe(
      'Sem mexer na reserva, ainda sobrariam R$ 50,00 em 10/03/2027.',
    )
    const negative = result({ months: [month(1, 5000, -100)] })
    expect(purchaseVerdict(negative, 30000, undefined, 4000).title).toBe('Vai faltar saldo')
  })
})

describe('Telas', () => {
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
  function type(name: string, value: string) {
    const input = container.querySelector<HTMLInputElement>(`[name="${name}"]`)!
    act(() => {
      Object.getOwnPropertyDescriptor(Object.getPrototypeOf(input), 'value')!.set!.call(input, value)
      input.dispatchEvent(new Event(input.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true }))
    })
  }
  const submit = () =>
    act(async () => {
      container.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })

  it('simula, avisa sobre meses sem receita e apaga a resposta antiga ao mudar os dados', async () => {
    const get = vi
      .spyOn(api, 'get')
      .mockImplementation(((path: string) =>
        Promise.resolve({ data: path === '/cartoes/opcoes' ? [{ id: 'k', name: 'Azul' }] : result() })) as typeof api.get)
    await act(async () => root.render(<PurchaseCheck categories={[]} onClose={() => {}} />))
    type('amount', '1.300,50')
    type('count', '3')
    type('card', 'k')
    await submit()
    expect(get).toHaveBeenLastCalledWith(
      '/planejamento/simular-compra',
      expect.objectContaining({ params: { valor: 130050, parcelas: 3, cartao: 'k', categoria: undefined } }),
    )
    expect(container.textContent).toContain('Cabe no saldo previsto')
    expect(container.textContent).toContain('Sem receitas previstas em março')
    type('amount', '9000')
    expect(container.textContent).not.toContain('Cabe no saldo previsto')
  })

  it('salva os avisos escolhidos e não os envia à API anterior', async () => {
    const data = { offsets: [7], inApp: true, version: 2, pushPublicKey: null }
    const get = vi
      .spyOn(api, 'get')
      .mockResolvedValue({ data: { ...data, alerts: ['limite', 'aumento', 'negativo'] } })
    const put = vi.spyOn(api, 'put').mockResolvedValue({ data: {} })
    const open = () =>
      act(async () => root.render(<DueAlertSettings key={get.mock.calls.length} close={() => {}} saved={() => {}} />))
    await open()
    act(() => container.querySelector<HTMLInputElement>('[value="aumento"]')!.click())
    await submit()
    expect(put).toHaveBeenLastCalledWith(
      '/avisos-vencimento',
      { offsets: [7], inApp: true, version: 2, alerts: ['limite', 'negativo'] },
    )
    get.mockResolvedValue({ data })
    await open()
    expect(container.textContent).not.toContain('ficou mais cara')
    await submit()
    expect(put).toHaveBeenLastCalledWith('/avisos-vencimento', { offsets: [7], inApp: true, version: 2 })
  })
})
