// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import DailyForecast from '../components/DailyForecast'
import type { Forecast } from '../finance'

const forecast: Forecast = {
  from: '2027-01-05',
  openingCents: 100000,
  lowestCents: 32000,
  lowestDate: '2027-01-12',
  negativeDate: null,
  lateIncomeCents: 0,
  lateExpenseCents: 5000,
  days: [
    { date: '2027-01-05', incomeCents: 0, expenseCents: 5000, balanceCents: 95000 },
    { date: '2027-01-12', incomeCents: 0, expenseCents: 63000, balanceCents: 32000 },
    { date: '2027-01-20', incomeCents: 300000, expenseCents: 0, balanceCents: 332000 },
  ],
}

describe('Previsão do saldo dia a dia', () => {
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
    vi.unstubAllGlobals()
  })
  const render = (value: Forecast | null | undefined, hidden = false) =>
    act(() => root.render(<DailyForecast forecast={value} today="2027-01-05" hidden={hidden} />))
  const text = () => container.textContent!.replace(/\u00a0/g, ' ')

  it('resume o menor saldo e detalha cada dia', () => {
    render(forecast)
    expect(text()).toContain('Menor saldo R$ 320,00 em 12/01')
    act(() => container.querySelector('button')!.click())
    expect(container.querySelectorAll('tbody tr')).toHaveLength(3)
    expect(container.querySelector('tr.lowest')!.textContent).toContain('12/01')
    expect(text()).toContain('R$ 50,00 a pagar')
    expect(text()).not.toContain('Não há receitas previstas')
  })

  it('avisa quando ficará negativo e quando faltam receitas', () => {
    render({
      ...forecast,
      lowestCents: -1000,
      negativeDate: '2027-01-12',
      days: [{ date: '2027-01-12', incomeCents: 0, expenseCents: 101000, balanceCents: -1000 }],
    })
    expect(text()).toContain('Fica negativo em 12/01')
    act(() => container.querySelector('button')!.click())
    expect(text()).toContain('Não há receitas previstas')
  })

  it('respeita os valores ocultos também nos detalhes', () => {
    render(forecast, true)
    act(() => container.querySelector('button')!.click())
    expect(text()).not.toContain('R$')
  })

  it('não aparece sem movimentos ou com uma API anterior', () => {
    for (const value of [undefined, null, { ...forecast, days: [] }]) {
      render(value)
      expect(container.innerHTML).toBe('')
    }
  })
})
