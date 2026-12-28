// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import Dashboard from '../components/Dashboard'
import api from '../services/api'
import type { Summary } from '../finance'

const summary = (income: number, receivable: number, received = 0) =>
  ({
    today: '2026-12-28',
    balanceCents: 0,
    projectedCents: 0,
    receivedCents: received,
    receivableCents: receivable,
    payableCents: 0,
    paidCents: 0,
    wallets: [{ id: 'w', name: 'Banco' }],
    categories: [],
    byCategory: [],
    overdue: [],
    upcoming: [],
    future: [],
    annual: Array.from({ length: 12 }, (_, i) => ({ month: i + 1, incomeCents: i ? 0 : income, expenseCents: 0 })),
  }) as unknown as Summary

describe('Cartão de receitas', () => {
  let root: Root
  let container: HTMLDivElement
  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
    // O jsdom não tem matchMedia, usado pela agenda do painel.
    vi.stubGlobal('matchMedia', () => ({
      matches: false,
      addEventListener: () => {},
      removeEventListener: () => {},
    }))
    vi.spyOn(api, 'get').mockReturnValue(new Promise(() => {}))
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
  const card = (value: Summary) => {
    const none = () => {}
    act(() =>
      root.render(
        <Dashboard
          summary={value}
          year={2027}
          month={1}
          refresh={none}
          readOnly={false}
          offline={false}
          budgets={[]}
          openAgenda={none}
          viewInvoice={none}
          changeMonth={none}
          planning={none}
          inspect={none}
          newWallet={none}
        />,
      ),
    )
    return container.querySelector('.income')!.textContent!.replace(/\u00a0/g, ' ')
  }

  it('mantém o salário antecipado no mês dele e não convida a cadastrar de novo', () => {
    const text = card(summary(520000, 0))
    expect(text).toContain('Receitas previstasR$ 5.200,00Já recebido R$ 5.200,00')
    expect(text).toContain('Ver receitas')
    expect(text).not.toContain('Adicionar salário')
  })
  it('convida a cadastrar somente quando o mês não tem receitas', () => {
    expect(card(summary(0, 0))).toContain('Adicionar salário ou outra receita')
    expect(card(summary(520000, 520000))).toContain('Já recebido R$ 0,00')
  })
})
