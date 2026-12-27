import { describe, expect, it } from 'vitest'
import { reconcilePicPay, type RecordedPurchase } from '../documents/reconcile-picpay'

const saved: RecordedPurchase = {
  id: 'existing',
  cardId: 'card-a',
  description: 'LOJA AÇÃO PARC      .CUIABA MT',
  purchaseDate: '2026-12-09',
  dueDate: '2027-01-03',
  amountCents: 2150,
  installment: 2,
  installmentCount: 4,
  reversedDate: null,
}
const file = { ...saved, id: 1, description: 'Loja Acao' }

describe('conferência da fatura PicPay', () => {
  it('reconhece a mesma parcela entre PDF e CSV e respeita o cartão e estorno', () => {
    expect(reconcilePicPay([file], [saved])[0].status).toBe('registered')
    expect(reconcilePicPay([file], [{ ...saved, cardId: 'card-b' }])[0].status).toBe('new')
    expect(reconcilePicPay([file], [{ ...saved, reversedDate: '2026-12-10' }])[0].status).toBe('new')
  })

  it('encaminha descrições divergentes e correspondências ambíguas à revisão', () => {
    expect(reconcilePicPay([{ ...file, description: 'Loja B' }], [saved])[0]).toEqual({
      id: 1,
      status: 'review',
      candidates: [saved],
    })
    expect(reconcilePicPay([{ ...file, amountCents: 2250 }], [saved])[0].status).toBe('review')
    expect(reconcilePicPay([file, { ...file, id: 2 }], [saved]).map((row) => row.status)).toEqual([
      'review',
      'review',
    ])
  })
})
