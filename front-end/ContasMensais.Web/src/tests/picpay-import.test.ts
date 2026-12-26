import { describe, expect, it } from 'vitest'
import { isPicPayCsv, readPicPayCsv, suggestPicPayCard, suggestPicPayCategory } from '../documents/picpay'

const header = 'Data;Descricao;Valor;Categoria;Final do cartao'

describe('Importação do CSV do PicPay', () => {
  it('distingue a fatura do modelo padrão e lê texto entre aspas', async () => {
    expect(isPicPayCsv('Data;Tipo;Descricao;Valor;Categoria')).toBe(false)
    const text =
      '\uFEFF"Data";"Descrição";"Valor";"Categoria";"Final do cartão"\r\n' +
      '2026-12-05;"Loja; Online ""Centro"" PARC03/06";"1.002,50";Parcelamentos;0042'
    expect(isPicPayCsv(text)).toBe(true)
    const file = await readPicPayCsv(text, 'fatura.csv')
    expect(file.rows).toEqual([
      {
        date: '2026-12-05',
        description: 'Loja; Online "Centro"',
        cents: 100250,
        first: 3,
        count: 6,
        bankCategory: 'Parcelamentos',
        cardEnding: '0042',
        line: 2,
      },
    ])
  })

  it('aceita uma fatura de 92 linhas e separa pagamentos positivos e créditos', async () => {
    const purchases = Array.from(
      { length: 90 },
      (_, index) => '2026-12-01;Mercado ' + index + ';55,10;Compras a vista;0001',
    )
    const file = await readPicPayCsv(
      [
        header,
        ...purchases,
        '2026-12-02;Pagamento em conta;500,00;Pagamentos;0001',
        '2026-12-03;Loja;-12,00;Compras a vista;0001',
      ].join('\n'),
      'fatura.csv',
    )
    expect(file.rows).toHaveLength(90)
    expect(file.rows[89].line).toBe(91)
    expect(file.skipped).toBe(2)
    expect(file.issues).toEqual([])
  })

  it('sinaliza datas inválidas e preserva o final com zero à esquerda', async () => {
    const file = await readPicPayCsv(
      [
        header,
        '2026-02-30;Loja;10,50;Compras;0020',
        '2026-12-02;Curso webPARC02/04;99,00;Parcelamentos;0020',
      ].join('\n'),
      'fatura.csv',
    )
    expect(file.issues.map((issue) => issue.line)).toEqual([2])
    expect(file.rows[0]).toMatchObject({ cardEnding: '0020', first: 2, count: 4, description: 'Curso web' })
  })

  it('sugere cartão só quando o final identifica um único cadastro e usa a descrição para sugerir categoria', async () => {
    const cards = [
      { id: 'a', name: 'PicPay • 0042' },
      { id: 'b', name: 'Banco 90042' },
    ]
    expect(suggestPicPayCard('0042', cards)).toBe('a')
    expect(suggestPicPayCard('0010', cards)).toBe('')
    expect(suggestPicPayCard('0042', [...cards, { id: 'c', name: 'Backup 0042' }])).toBe('')
    const file = await readPicPayCsv(
      header + '\n2026-12-03;Supermercado fictício;12,00;Compras a vista;0042',
      'teste.csv',
    )
    expect(
      suggestPicPayCategory(file.rows[0], [
        { id: 'alimentacao', name: 'Alimentação', color: '', version: 1 },
      ]),
    ).toBe('alimentacao')
  })
})
