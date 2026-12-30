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

  it('separa pagar tudo sem receitas do dia mais apertado', () => {
    const day = (date: string, incomeCents: number, expenseCents: number, balanceCents: number) => ({
      date: '2027-01-' + date, incomeCents, expenseCents, balanceCents,
    })
    const later: Forecast = {
      from: '2027-01-01', openingCents: 2310000, lowestCents: 1948193, lowestDate: '2027-01-12',
      negativeDate: null, lateIncomeCents: 0, lateExpenseCents: 0,
      days: [
        day('03', 0, 45867, 2264133), day('05', 0, 90000, 2174133), day('08', 0, 197940, 1976193),
        day('12', 0, 28000, 1948193), day('20', 520000, 0, 2468193), day('25', 0, 90000, 2378193),
      ],
    }
    render(later)
    act(() => container.querySelector('button')!.click())
    const [all, lowest] = [...container.querySelectorAll('.forecast-math section')].map((x) =>
      x.textContent!.replace(/\u00a0/g, ' '),
    )
    expect(all).toContain('Todas as contas, até 25/01− R$ 4.518,07Sobra sem contar receitasR$ 18.581,93')
    expect(all).toContain('Receitas previstas+ R$ 5.200,00Saldo no fim do mêsR$ 23.781,93')
    expect(lowest).toContain('Dia mais apertado: 12/01')
    expect(lowest).toContain('Contas até 12/01− R$ 3.618,07Menor saldoR$ 19.481,93')
    expect(lowest).toContain('Os outros R$ 900,00 em contas vencem depois')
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
    // Sem receitas, os dois cálculos seriam iguais.
    expect(container.querySelectorAll('.forecast-math section')).toHaveLength(1)
    expect(text()).toContain('FaltaR$ 10,00')
  })

  it('não convida a repetir um salário já recebido', () => {
    const paid = { ...forecast, days: forecast.days.slice(0, 2) }
    act(() => root.render(<DailyForecast forecast={paid} today="2027-01-05" hidden={false} received />))
    act(() => container.querySelector('button')!.click())
    expect(text()).toContain('já foram recebidas')
    expect(text()).not.toContain('Inclua o salário')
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
