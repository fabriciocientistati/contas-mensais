import { describe, expect, it } from 'vitest'
import type { PdfLine } from '../documents/ourocard'
import { parsePicPayPdf } from '../documents/picpay-pdf'

function line(y: number, ...parts: [number, string][]): PdfLine {
  return { y, parts: parts.map(([x, text]) => ({ x, text })) }
}

const cover = [
  line(795, [382, 'Vencimento:'], [434, '01/01/2027'], [478, 'Fechamento:'], [532, '23/12/2026']),
  line(785, [464, 'PicPay Mastercard® BLACK']),
]

describe('Fatura PDF do PicPay', () => {
  it('lê em ordem de colunas e conserva o final nas continuações', () => {
    const result = parsePicPayPdf([
      cover,
      [
        line(731, [24, 'PicPay Card'], [301, 'PicPay Card final 4321']),
        line(
          682,
          [24, 'Data'],
          [64, 'Estabelecimento'],
          [244, 'Valor (R$)'],
          [301, 'Data'],
          [341, 'Estabelecimento'],
          [522, 'Valor (R$)'],
        ),
        line(
          662,
          [24, '25/11'],
          [64, 'PAGAMENTO RECEBIDO'],
          [260, '-1.000,00'],
          [301, '05/10'],
          [341, 'LOJA EXEMPLO03/05'],
          [548, '85,50'],
        ),
        line(
          642,
          [24, '20/12'],
          [64, 'Tarifa'],
          [270, '10,00'],
          [301, '06/11'],
          [341, 'CAFETERIA'],
          [550, '32,50'],
        ),
        line(600, [24, 'Subtotal dos lançamentos'], [250, '10,00']),
      ],
      [
        line(
          740,
          [24, '08/11'],
          [64, 'PADARIA'],
          [260, '20,00'],
          [301, '15/12'],
          [341, 'LOJA B01/03'],
          [553, '44,00'],
        ),
        line(
          720,
          [24, 'Subtotal dos lançamentos'],
          [250, '20,00'],
          [301, 'Subtotal dos lançamentos'],
          [523, '44,00'],
        ),
        line(705, [24, 'PicPay Card final 5678'], [301, '23/12'], [341, 'FORA DA TABELA'], [550, '15,00']),
        line(685, [24, 'Data'], [64, 'Estabelecimento'], [244, 'Valor (R$)']),
        line(665, [24, '24/10'], [64, 'LOJA C03/08'], [269, '70,00']),
        line(645, [24, '25/10'], [64, 'INDICAÇÃO INVÁLIDA04/02'], [269, '70,00']),
      ],
    ])

    expect(result?.due).toBe('2027-01-01')
    expect(result?.skipped).toBe(1)
    expect(result?.issues).toHaveLength(1)
    expect(
      result?.rows.map(({ description, date, first, count, cardEnding, cents }) => [
        description,
        date,
        first,
        count,
        cardEnding,
        cents,
      ]),
    ).toEqual([
      ['Tarifa', '2026-12-20', 1, 1, 'principal', 1000],
      ['LOJA EXEMPLO', '2026-10-05', 3, 5, '4321', 8550],
      ['CAFETERIA', '2026-11-06', 1, 1, '4321', 3250],
      ['PADARIA', '2026-11-08', 1, 1, '4321', 2000],
      ['LOJA C', '2026-10-24', 3, 8, '5678', 7000],
      ['LOJA B', '2026-12-15', 1, 3, '5678', 4400],
    ])
  })

  it('não assume que um aviso com a marca do banco seja uma fatura', () => {
    expect(parsePicPayPdf([cover])).toBeUndefined()
  })
})
