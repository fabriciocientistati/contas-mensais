// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import Planning from '../planning/Planning'
import { goalPace, goalProgress, type Goal } from '../planning/goal-progress'
import api from '../services/api'
import type { Summary, Wallet } from '../finance'

const goal = (over: Partial<Goal> = {}): Goal => ({
  id: 'g',
  name: 'Viagem',
  kind: 'reserva',
  targetCents: 100000,
  currentCents: 10000,
  version: 1,
  dueDate: '2027-06-30',
  walletId: null,
  ...over,
})
const wallet = (id: string, name: string, balanceCents: number) => ({ id, name, balanceCents }) as Wallet
const wallets = [wallet('b', 'Banco', 5000), wallet('r', 'Reserva', 130000)]
const plain = (text: string | null) => text!.replace(/\u00a0/g, ' ')

describe('Progresso da meta', () => {
  it('usa o saldo da conta ligada e o valor informado nas demais', () => {
    expect(goalProgress(goal(), wallets).currentCents).toBe(10000)
    expect(goalProgress(goal({ walletId: 'b' }), wallets).currentCents).toBe(5000)
    expect(goalProgress(goal({ walletId: 'b' }), [wallet('b', 'Banco', -300)]).currentCents).toBe(0)
    expect(goalProgress(goal({ walletId: 'sumiu' }), wallets).currentCents).toBe(10000)
  })

  it('divide o que falta até o prazo', () => {
    const today = '2026-12-28'
    expect(plain(goalPace(goal(), 10000, today))).toBe('Guarde R$ 150,00 por mês, durante 6 meses.')
    expect(plain(goalPace(goal({ targetCents: 10001, kind: 'divida' }), 0, today))).toBe(
      'Pague R$ 16,67 por mês, durante 6 meses.',
    )
    expect(plain(goalPace(goal({ dueDate: '2026-12-31' }), 10000, today))).toBe('Guarde R$ 900,00 até o prazo.')
    expect(goalPace(goal({ dueDate: '2026-12-27' }), 0, today)).toContain('O prazo terminou')
    expect(goalPace(goal({ dueDate: null }), 0, today)).toBe('')
    expect(goalPace(goal(), 100000, today)).toBe('')
  })
})

describe('Metas no planejamento', () => {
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

  it('oferece só contas livres, troca para a conta e grava o vínculo', async () => {
    const goals = [goal(), goal({ id: 'o', name: 'Outra', walletId: 'b' })]
    vi.spyOn(api, 'get').mockImplementation(((path: string) =>
      Promise.resolve({ data: path === '/metas' ? goals : [] })) as typeof api.get)
    const put = vi.spyOn(api, 'put').mockResolvedValue({ data: {} })
    const summary = { categories: [], future: [], wallets, today: '2026-12-28' } as unknown as Summary
    await act(async () =>
      root.render(<Planning summary={summary} year={2026} month={12} refresh={() => {}} readOnly={false} />),
    )
    expect(plain(container.textContent)).toContain('Acompanha o saldo de Banco')
    act(() => container.querySelector<HTMLButtonElement>('[aria-label="Atualizar meta Viagem"]')!.click())
    const select = container.querySelector<HTMLSelectElement>('[name="wallet"]')!
    expect([...select.options].map((o) => o.value)).toEqual(['', 'r'])
    expect(container.querySelector('[name="current"]')).not.toBeNull()
    act(() => {
      select.value = 'r'
      select.dispatchEvent(new Event('change', { bubbles: true }))
    })
    expect(container.querySelector('[name="current"]')).toBeNull()
    await act(async () => {
      container.querySelector('dialog form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })
    // O saldo passa do objetivo. O progresso gravado fica no máximo permitido.
    expect(put).toHaveBeenCalledWith(
      '/metas/g',
      expect.objectContaining({ walletId: 'r', currentCents: 100000, targetCents: 100000 }),
    )
  })
})
