import { afterEach, describe, expect, it, vi } from 'vitest'
import { brl, dateLabel, isoToday, moneyText, moneyToCents, statusLabel, type Entry } from '../finance'

describe('Dinheiro em reais', () => {
  it.each([
    ['R$ 1.234,56', 123456],
    ['1.200', 120000],
    ['19,9', 1990],
    ['1.01', 101],
    ['-0,01', -1],
    ['-200', -20000],
    ['0', 0],
    ['99.999.999,99', 9999999999],
  ] as const)('converte %s e preserva os centavos ao editar', (input, expected) => {
    expect(moneyToCents(input)).toBe(expected)
    expect(moneyToCents(moneyText(expected))).toBe(expected)
  })

  it('exibe o valor com o agrupamento e as casas decimais do Brasil', () => {
    expect(brl(123456).replace(/\s/g, ' ')).toBe('R$ 1.234,56')
  })

  it.each(['', '1,001', 'R$ 2,', '1.23,04', '1e3', '90071992547409,92'])(
    'rejeita a entrada inválida ou imprecisa %s',
    (value) => {
      expect(moneyToCents(value)).toBeNaN()
    },
  )
})

describe('Datas civis', () => {
  afterEach(() => {
    vi.useRealTimers()
  })

  it('mantém o dia bissexto e a virada do ano na exibição brasileira', () => {
    expect(dateLabel('2028-02-29')).toBe('29/02/2028')
    expect(dateLabel('2027-01-01')).toBe('01/01/2027')
  })

  it('usa o dia do usuário mesmo quando o ano já mudou em UTC', () => {
    vi.useFakeTimers()
    vi.setSystemTime(new Date('2027-01-01T03:30:00Z'))
    expect(isoToday()).toBe('2026-12-31')
    expect(isoToday('America/Sao_Paulo')).toBe('2027-01-01')
  })

  it('só sinaliza atraso depois do vencimento e enquanto houver pendência', () => {
    const item: Entry = {
      id: 'a',
      description: 'Teste',
      amountCents: 100,
      dueDate: '2026-12-31',
      kind: 'despesa',
      cancelled: false,
      paidDate: null,
      version: 1,
      categoryId: null,
      walletId: null,
      seriesId: null,
      installment: null,
      installmentCount: null,
      contractCents: null,
      seriesKind: null,
      paidWalletId: null,
      purchaseId: null,
      cardId: null,
      competence: null,
    }
    expect(statusLabel(item, '2026-12-30')).toBe('Em aberto')
    expect(statusLabel(item, '2026-12-31')).toBe('Hoje')
    expect(statusLabel(item, '2027-01-01')).toBe('Vencida')
    expect(statusLabel({ ...item, cancelled: true }, '2027-01-01')).toBe('Cancelada')
    expect(statusLabel({ ...item, paidDate: item.dueDate }, '2027-01-01')).toBe('Paga')
    expect(statusLabel({ ...item, kind: 'receita', paidDate: item.dueDate }, '2027-01-01')).toBe('Recebida')
  })
})
