// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import ExpectedIncome from '../components/ExpectedIncome'
import api from '../services/api'
import { incomeCategory, nextOccurrence, type Category, type Entry, type Summary } from '../finance'

const summary = {
  today: '2026-12-28',
  wallets: [{ id: 'w1', name: 'Banco' }],
  categories: [
    { id: 'c1', name: 'Lazer' },
    { id: 'c2', name: 'Salário' },
  ],
} as unknown as Summary

describe('Receitas previstas', () => {
  let root: Root
  let container: HTMLDivElement
  const refresh = vi.fn()
  const inspect = vi.fn()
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
    refresh.mockReset()
    inspect.mockReset()
  })
  const render = (items: Partial<Entry>[], year = 2026, month = 12, readOnly = false, data = summary) => {
    vi.spyOn(api, 'get').mockResolvedValue({ data: { items } })
    return act(async () =>
      root.render(
        <ExpectedIncome
          {...{ summary: data, year, month, refresh, inspect, readOnly }}
          onClose={() => {}}
        />,
      ),
    )
  }
  const type = (input: HTMLInputElement, value: string) =>
    act(() => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(input, value)
      input.dispatchEvent(new Event('input', { bubbles: true }))
    })
  const text = () => container.textContent!.replace(/\u00a0/g, ' ')
  const button = (label: string) =>
    [...container.querySelectorAll('button')].find((b) => b.textContent!.includes(label))

  it('acha a próxima data sem voltar ao passado nem passar do fim do mês', () => {
    expect(nextOccurrence('2026-12-28', 5)).toBe('2027-01-05')
    expect(nextOccurrence('2026-12-28', 28)).toBe('2026-12-28')
    expect(nextOccurrence('2027-02-01', 31)).toBe('2027-02-28')
    expect(nextOccurrence('2027-01-31', 30)).toBe('2027-02-28')
  })

  it('escolhe a categoria pelo nome, sem tratar todo extra como salário', () => {
    const list = ['Salário', 'Lazer', 'Extra'].map((name) => ({ id: name, name }) as Category)
    const pick = (text: string) => incomeCategory(text, list)?.name
    expect(['salario prefeitura', '13º salário', 'Adiantamento'].map(pick)).toEqual(['Salário', 'Salário', 'Salário'])
    expect(pick('Extra de dezembro')).toBe('Extra')
    expect(pick('Aluguel da sala')).toBeUndefined()
    expect(pick('Extraordinário')).toBeUndefined()
  })

  it('envia o extra para a conta escolhida e sem a categoria Salário', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
    const two = { ...summary, wallets: [{ id: 'w1', name: 'Banco' }, { id: 'w2', name: 'Reserva' }] } as Summary
    await render([], 2027, 1, false, two)
    type(container.querySelector<HTMLInputElement>('input[placeholder^="Ex."]')!, 'Bico de fim de ano')
    type(container.querySelector<HTMLInputElement>('[data-focus]')!, '300')
    container.querySelector<HTMLSelectElement>('select[name=wallet]')!.value = 'w2'
    expect(text()).not.toContain('Categoria:')
    await act(async () => button('Adicionar receita')!.click())
    expect(post).toHaveBeenCalledWith(
      '/lancamentos',
      expect.objectContaining({ description: 'Bico de fim de ano', walletId: 'w2', categoryId: null }),
    )
  })

  it('cadastra o salário mensal a partir da próxima data', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
    await render([])
    type(container.querySelector<HTMLInputElement>('[data-focus]')!, '5.200,00')
    expect(text()).toContain('R$ 5.200,00 em 05/01/2027 e depois todo dia 5. Categoria: Salário.')
    await act(async () => button('Adicionar receita')!.click())
    expect(post).toHaveBeenCalledWith(
      '/lancamentos',
      expect.objectContaining({
        kind: 'receita',
        description: 'Salário',
        amountCents: 520000,
        dueDate: '2027-01-05',
        walletId: 'w1',
        categoryId: 'c2',
        seriesKind: 'recorrente',
        anchorDay: 5,
      }),
    )
    expect(refresh).toHaveBeenCalledOnce()
  })

  it('acompanha o último dia de cada mês', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
    await render([], 2027, 2)
    type(container.querySelector<HTMLInputElement>('[data-focus]')!, '5200')
    const select = [...container.querySelectorAll('select')].find((x) => x.value === '5')!
    act(() => {
      select.value = '31'
      select.dispatchEvent(new Event('change', { bubbles: true }))
    })
    expect(text()).toContain('em 28/02/2027 e depois no último dia de cada mês.')
    await act(async () => button('Adicionar receita')!.click())
    expect(post).toHaveBeenCalledWith(
      '/lancamentos',
      expect.objectContaining({ dueDate: '2027-02-28', anchorDay: 31, seriesKind: 'recorrente' }),
    )
  })

  it('lista as receitas e permite confirmar também uma antecipação', async () => {
    const base = { kind: 'receita' as const, paidDate: null, seriesKind: 'recorrente' as const }
    await render([
      { ...base, id: 'a', description: 'Salário', amountCents: 520000, dueDate: '2026-12-05' },
      { ...base, id: 'b', description: 'Aluguel', amountCents: 90000, dueDate: '2026-12-30' },
    ])
    expect(text()).toContain('Não confirmada, prevista para 05/12 · todo mês')
    expect([...container.querySelectorAll('button')].filter((b) => b.textContent === 'Recebi')).toHaveLength(2)
    act(() => button('Recebi')!.click())
    expect(inspect).toHaveBeenCalledWith(expect.objectContaining({ id: 'a' }), true)
  })

  it('não mostra o cadastro a leitores', async () => {
    await render([], 2027, 1, true)
    expect(container.querySelector('form')).toBeNull()
    expect(text()).toContain('Nenhuma receita prevista')
  })
})
