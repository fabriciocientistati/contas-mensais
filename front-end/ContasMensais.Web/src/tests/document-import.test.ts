import { describe, expect, it } from 'vitest'
import { documentRequestId, identify, parseDocument, suggestCategory } from '../documents/parse'

describe('Sugestões de foto ou PDF', () => {
  it('extrai valor e vencimento do boleto sem confundir outras datas e valores', () => {
    const boleto =
      'Boleto\nBeneficiário: Energia elétrica\nEmissão: 02/12/2026\nVencimento: 15/01/2027\nValor do documento\nR$ 1.293,42\nMulta 2,00'
    expect(identify(boleto)).toBe('boleto')
    expect(parseDocument(boleto, 'boleto', '2026-12-15').rows).toEqual([
      { description: 'Energia elétrica', date: '2027-01-15', cents: 129342, first: 1, count: 1 },
    ])
  })

  it('usa a parcela exibida, não soma pagamento anterior e resolve dezembro na fatura de janeiro', () => {
    const invoice =
      'Fatura\nVencimento 15/01/2027\n21/12 Notebook 03/06 R$ 99,90\n02/01 Supermercado 200,10\n03/01 Pagamento da fatura -400,00\nBeneficiário: Banco fictício\nLinha digitável: exemplo'
    expect(identify(invoice)).toBe('card')
    const result = parseDocument(invoice, 'card', '2027-01-08')
    expect(result.due).toBe('2027-01-15')
    expect(result.skipped).toBe(1)
    expect(result.rows).toEqual([
      { description: 'Notebook', date: '2026-12-21', cents: 9990, first: 3, count: 6 },
      { description: 'Supermercado', date: '2027-01-02', cents: 20010, first: 1, count: 1 },
    ])
  })

  it('deduz o total quando o recibo explicita a quantidade e o valor da parcela', () => {
    const receipt =
      'Cartão de crédito\nEstabelecimento: Loja de móveis\nData da compra 10/12/2026\n3x de R$ 60,50'
    expect(identify(receipt)).toBe('card')
    expect(parseDocument(receipt, 'expense', '2026-12-15').rows[0]).toEqual({
      description: 'Loja de móveis',
      date: '2026-12-10',
      cents: 18150,
      count: 3,
      first: 1,
    })
  })

  it('deixa datas inválidas e categorias incertas para conferência', () => {
    expect(parseDocument('Boleto\nVencimento 31/02/2026', 'boleto', '2026-01-01').rows[0].date).toBe('')
    const categories = [{ id: 'a', name: 'Alimentação', color: '', version: 1 }]
    expect(suggestCategory('Supermercado do Bairro', categories)).toBe('a')
    expect(suggestCategory('Loja sem identificação', categories)).toBe('')
  })

  it('distingue vencimento de emissão em colunas e lê a descrição impressa', () => {
    const bill =
      'Fatura de energia elétrica\nDescrição do serviço: Energia da casa\nEmissão Vencimento Total a pagar\n20/12/2026 8 / 1 / 2027 R$ 179,40\nTambém aceitamos cartão de crédito'
    expect(identify(bill, true)).toBe('boleto')
    expect(parseDocument(bill, 'boleto', '2026-12-15').rows[0]).toMatchObject({
      description: 'Energia da casa',
      date: '2027-01-08',
    })
  })

  it('usa o beneficiário em outra linha e reconhece o rótulo Pague até', () => {
    const bill =
      'Boleto\nNome do beneficiário\nFornecedor de ensaio CNPJ 00.000.000/0000-00\nPague até: 2027-01-08'
    expect(parseDocument(bill, 'boleto', '2026-12-15').rows[0]).toMatchObject({
      description: 'Fornecedor de ensaio',
      date: '2027-01-08',
    })
  })

  it('deixa datas sem rótulo e vencimentos divergentes para revisão', () => {
    expect(
      parseDocument('Emissão: 20/12/2026\nAplica juros após o vencimento 12/01/2027', 'boleto', '2026-12-15')
        .due,
    ).toBe('')
    expect(parseDocument('Vencimento 08/01/2027\nVencimento 09/01/2027', 'boleto', '2026-12-15').due).toBe('')
  })

  it('gera a mesma chave por linha do arquivo e distingue destinos', async () => {
    const first = await documentRequestId('documento-ficticio', 0, 'a')
    expect(first).toMatch(/^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-a[a-f0-9]{3}-[a-f0-9]{12}$/)
    expect(await documentRequestId('documento-ficticio', 0, 'a')).toBe(first)
    expect(await documentRequestId('documento-ficticio', 1, 'a')).not.toBe(first)
    expect(await documentRequestId('documento-ficticio', 0, 'b')).not.toBe(first)
  })
})
