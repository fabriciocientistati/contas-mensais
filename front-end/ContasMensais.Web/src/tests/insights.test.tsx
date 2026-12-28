// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, type ReactNode } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import Receipts from '../components/Receipts'
import StatementImport from '../documents/StatementImport'
import { IncreaseAlert, RecurringPanel } from '../planning/RecurringCharges'
import type { RecurringCharge } from '../planning/recurring'
import api from '../services/api'
import { averagePeriod, mainIncrease, spendingTrends } from '../spendingTrend'
import type { Summary } from '../finance'

const summary = {
  today: '2027-01-15',
  categories: [{ id: 'c1', name: 'Lazer', color: '#106040', version: 1 }],
  wallets: [{ id: 'w1', name: 'Banco' }],
} as unknown as Summary
const charge: RecurringCharge = {
  description: 'Netflix',
  amountCents: 5590,
  categoryId: 'c1',
  onCard: true,
  lastDate: '2027-01-05',
  nextDate: null,
  months: 5,
  variable: false,
  increase: { previousCents: 4490, currentCents: 5590, date: '2027-01-05', variable: false },
}

describe('Média de gastos', () => {
  it('destaca o maior aumento relevante e ignora variações pequenas', () => {
    const trends = spendingTrends({
      byCategory: [
        { categoryId: 'mercado', amountCents: 128000 },
        { categoryId: 'cafe', amountCents: 900 },
        { categoryId: 'novo', amountCents: 99999 },
      ],
      spendingAverage: {
        months: 3,
        categories: [
          { categoryId: 'mercado', averageCents: 100000 },
          { categoryId: 'cafe', averageCents: 300 },
          { categoryId: 'casa', averageCents: 5000 },
        ],
      },
    })
    expect(mainIncrease(trends)).toMatchObject({ categoryId: 'mercado', percent: 28 })
    expect(trends.find((t) => t.categoryId === 'casa')?.percent).toBe(-100)
    expect(mainIncrease(trends.filter((t) => t.categoryId === 'cafe'))).toBeUndefined()
    expect(spendingTrends({ byCategory: [] })).toEqual([])
    expect(averagePeriod(3)).toBe('dos últimos 3 meses')
  })
})

describe('Novas telas', () => {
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
    localStorage.clear()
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
  const render = (node: ReactNode) => act(async () => root.render(node))
  const text = () => container.textContent!.replace(/\u00a0/g, ' ')
  const button = (label: string) =>
    [...container.querySelectorAll('button')].find(
      (b) => b.textContent!.includes(label) || b.getAttribute('aria-label')?.includes(label),
    )!

  it('avisa do aumento e não repete depois de dispensado', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ data: [charge] })
    await render(<IncreaseAlert summary={summary} offline={false} open={() => {}} />)
    expect(text()).toContain('Netflix subiu de R$ 44,90 para R$ 55,90.')
    act(() => button('Dispensar').click())
    expect(container.innerHTML).toBe('')
    expect(localStorage.getItem('cm:aumentos-vistos')).not.toContain('Netflix')
    await render(<IncreaseAlert key="de novo" summary={summary} offline={false} open={() => {}} />)
    expect(container.innerHTML).toBe('')
  })

  it('lista as cobranças mensais com o total', async () => {
    vi.spyOn(api, 'get').mockResolvedValue({ data: [charge, { ...charge, description: 'Luz', increase: null }] })
    await render(<RecurringPanel summary={summary} />)
    expect(text()).toContain('R$ 111,80 por mês')
    expect(text()).toContain('Lazer · No cartão · Última em 05/01')
    expect(text()).toContain('Antes: R$ 44,90')
  })

  it('separa o valor atual de um aumento já lançado para o próximo mês', async () => {
    const increase = { previousCents: 20666, currentCents: 28000, date: '2027-02-12', variable: true }
    vi.spyOn(api, 'get').mockResolvedValue({
      data: [{ ...charge, description: 'Energia', amountCents: 19000, variable: true, increase }],
    })
    await render(<RecurringPanel summary={summary} />)
    expect(text()).toContain('Próxima: R$ 280,00')
    expect(text()).not.toContain('Média:')
    await render(<IncreaseAlert summary={summary} offline={false} open={() => {}} />)
    expect(text()).toContain('Energia virá R$ 280,00 em 12/02, acima da média de R$ 206,66.')
  })

  it('exige confirmação para excluir um comprovante e esconde ações do leitor', async () => {
    const item = { id: 'r1', fileName: 'luz.pdf', contentType: 'application/pdf', size: 2048 }
    vi.spyOn(api, 'get').mockResolvedValue({ data: [item] })
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
    await render(<Receipts entryId="e1" readOnly={false} />)
    act(() => button('Excluir luz.pdf').click())
    expect(post).not.toHaveBeenCalled()
    await act(async () => button('Confirmar exclusão').click())
    expect(post).toHaveBeenCalledWith('/comprovantes/r1/excluir', expect.anything())
    expect(text()).not.toContain('luz.pdf')
    await render(<Receipts key="leitor" entryId="e2" readOnly />)
    expect(text()).toContain('luz.pdf')
    expect(button('Anexar')).toBeUndefined()
    expect(button('Excluir')).toBeUndefined()
  })

  it('confere o extrato e envia somente o que foi escolhido', async () => {
    const base = { date: '2027-01-10', categoryId: null, suggested: null, matches: [] }
    const match = { target: 'lancamento:1', description: 'Energia', dueDate: '2027-01-10', invoice: false }
    const post = vi.spyOn(api, 'post').mockResolvedValue({
      data: {
        id: 'previa',
        rows: [
          { ...base, index: 0, amountCents: -100, kind: 'despesa', description: 'PAGTO LUZ', status: 'novo', suggested: match.target, matches: [match] },
          { ...base, index: 1, amountCents: -200, kind: 'despesa', description: 'PADARIA', status: 'novo', categoryId: 'c1' },
          { ...base, index: 2, amountCents: -300, kind: 'despesa', description: 'ANTIGA', status: 'registrado' },
          { ...base, index: 3, amountCents: -100, kind: 'despesa', description: 'OUTRA', status: 'novo', matches: [match] },
        ],
      },
    })
    const done = vi.fn()
    await render(<StatementImport summary={summary} refresh={done} close={() => {}} />)
    const content = '<OFX><STMTRS><STMTTRN><DTPOSTED>20270110<TRNAMT>-1.00<MEMO>PAGTO LUZ</STMTTRN></STMTRS></OFX>'
    const file = new File([content], 'extrato.ofx')
    file.arrayBuffer = async () => new TextEncoder().encode(content).buffer as ArrayBuffer
    const read = FormData.prototype.get
    vi.spyOn(FormData.prototype, 'get').mockImplementation(function (this: FormData, name) {
      return name === 'file' ? file : read.call(this, name)
    })
    const submit = () =>
      act(async () => {
        container.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
        await new Promise((resolve) => setTimeout(resolve, 0))
      })
    await submit()
    expect(text()).toContain('3 para conferir · 1 já registrada')
    expect(text()).not.toContain('ANTIGA')
    const taken = container.querySelectorAll<HTMLOptionElement>('option[value="lancamento:1"]')
    expect([...taken].map((o) => o.disabled)).toEqual([false, true])
    act(() => button('Lançar todas como novas').click())
    expect(text()).toContain('Confirmar 1 baixa e 1 nova')
    const category = container.querySelector<HTMLSelectElement>('[aria-label="Categoria de PADARIA"]')!
    expect(category.value).toBe('c1')
    act(() => {
      category.value = ''
      category.dispatchEvent(new Event('change', { bubbles: true }))
    })
    await submit()
    expect(post).toHaveBeenLastCalledWith(
      '/importacao/extrato/confirmar',
      expect.objectContaining({
        walletId: 'w1',
        previewId: 'previa',
        choices: [
          { index: 0, action: 'baixa', target: 'lancamento:1' },
          { index: 1, action: 'novo', categoryId: null },
        ],
      }),
    )
    expect(done).toHaveBeenCalledOnce()
  })
})
