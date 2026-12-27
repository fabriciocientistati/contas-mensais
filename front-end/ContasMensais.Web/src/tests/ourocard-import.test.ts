import { describe, expect, it } from 'vitest'
import { parseOurocard, type PdfLine } from '../documents/ourocard'

const line = (y: number, ...parts: [number, string][]): PdfLine => ({
  y,
  parts: parts.map(([x, text]) => ({ x, text })),
})
const header = (y: number) => line(y, [48, 'Data'], [82, 'Descrição'], [416, 'País'], [529, 'Valor'])
const row = (y: number, date: string, description: string, amount: string) =>
  line(y, [48, date], [80, description], [419, 'BR'], [512, amount])
const cover = [
  line(750, [397, 'OUROCARD VISA GOLD']),
  line(723, [233, 'Vencimento']),
  line(700, [233, '03/02/2027'], [397, 'Saldo anterior']),
]

describe('Importação da fatura PDF do Ourocard', () => {
  it('lê só a tabela da fatura atual, incluindo a continuação e a data de compra no ano anterior', () => {
    const result = parseOurocard([
      cover,
      [
        line(460, [29, 'Fatura fechada em'], [163, '22/01/2027']),
        line(354, [48, 'Lançamentos nesta fatura']),
        row(320, '20/01', 'Linha fora da tabela', 'R$ 10,00'),
        header(255),
        line(224, [80, 'Pagamentos']),
        row(208, '08/01', 'PGTO FICHA', 'R$ 500,00-'),
        line(192, [80, 'Compras diversas']),
        row(176, '19/01', 'LIVRARIA EXEMPLO', 'R$ 87,50'),
      ],
      [
        header(779),
        row(764, '10/11', 'LOJA EXEMPLO PARC 03/05 CIDADE', 'R$ 1.005,00'),
        row(748, '14/01', 'CRÉDITO EXEMPLO', 'R$ 12,00-'),
        row(732, '16/01', 'VALOR SÓ EM MOEDA ESTRANGEIRA', 'US$ 7,15'),
        row(716, '31/11', 'DATA INEXISTENTE', 'R$ 5,00'),
        line(479, [80, 'Total'], [512, 'R$ 1.092,50']),
        line(447, [80, 'Parcelamentos Próxima Fatura']),
        row(432, '10/11', 'LOJA EXEMPLO PARC 04/05 CIDADE', 'R$ 1.005,00'),
      ],
    ])
    expect(result).toEqual({
      due: '2027-02-03',
      rows: [
        { date: '2027-01-19', description: 'LIVRARIA EXEMPLO', cents: 8750, first: 1, count: 1 },
        { date: '2026-11-10', description: 'LOJA EXEMPLO CIDADE', cents: 100500, first: 3, count: 5 },
      ],
      skipped: 2,
      future: 1,
      invalid: 2,
    })
  })

  it('não identifica outro emissor nem um documento que só menciona o Ourocard', () => {
    expect(
      parseOurocard([[line(750, [397, 'FATURA PICPAY'])], [line(354, [48, 'Lançamentos nesta fatura'])]]),
    ).toBeUndefined()
    expect(parseOurocard([cover])).toBeUndefined()
  })
})
