import { describe, expect, it } from 'vitest'
import { boletoDraft, identify, pixDraft } from '../documents/parse'
import { parseBoleto } from '../documents/boleto'
import { parsePix } from '../documents/pix'

const staticPix =
  '00020126390014BR.GOV.BCB.PIX0117teste@example.org53039865406179.405802BR5917ENERGIA DE ENSAIO6009SAO PAULO62070503***6304'
const dynamicPix =
  '00020101021226530014br.gov.bcb.pix2531pix.example.org/conta-de-ensaio53039865802BR5917ENERGIA DE ENSAIO6009SAO PAULO62070503***6304'

function withChecksum(code: string) {
  let crc = 0xffff
  for (const byte of new TextEncoder().encode(code)) {
    crc ^= byte << 8
    for (let i = 0; i < 8; i++) crc = ((crc << 1) ^ (crc & 0x8000 ? 0x1021 : 0)) & 0xffff
  }
  return code + crc.toString(16).padStart(4, '0').toUpperCase()
}

describe('sugestões de importação Pix', () => {
  it('usa a mensagem do Pix estático como descrição e conserva o vencimento da conta anexada', () => {
    const message = 'Conta de luz · dezembro'
    const length = new TextEncoder().encode(message).length
    const code = withChecksum(
      staticPix.replace(
        '26390014BR.GOV.BCB.PIX0117teste@example.org',
        `26${43 + length}0014BR.GOV.BCB.PIX0117teste@example.org02${length}${message}`,
      ),
    )
    const pix = parsePix(code)!
    expect(pix).toMatchObject({ message, code, amountCents: 17940 })
    const bill =
      'Fatura de energia elétrica\nData de emissão Vencimento Total\n20/12/2026 08/01/2027 R$ 179,40'
    expect(pixDraft(bill, '2026-12-14', pix).row).toMatchObject({ description: message, date: '2027-01-08' })
    const boleto = parseBoleto('83820000001794012345678901234567890123456789')!
    expect(boletoDraft(bill, '2026-12-14', boleto, pix).row).toMatchObject({
      description: message,
      date: '2027-01-08',
    })
  })

  it('lê o recebedor e o valor e usa apenas o vencimento encontrado no documento', () => {
    const pix = parsePix(withChecksum(staticPix))
    expect(pix).toEqual({ merchant: 'ENERGIA DE ENSAIO', amountCents: 17940, code: withChecksum(staticPix) })
    const bill = 'Fatura de energia elétrica\nVencimento: 08/01/2027\nTotal a pagar: R$ 180,40'
    expect(identify(bill, true)).toBe('boleto')
    expect(pixDraft(bill, '2026-12-14', pix!)).toEqual({
      row: {
        description: 'Energia elétrica · ENERGIA DE ENSAIO',
        date: '2027-01-08',
        cents: 17940,
        count: 1,
        first: 1,
      },
      differentAmount: true,
      differentDate: false,
      dateFromPix: false,
    })
    expect(pixDraft('', '2026-12-14', pix!).row.date).toBe('')
  })

  it('separa vencimento e valor de uma mensagem usada só para dados de cobrança', () => {
    const pix = {
      merchant: 'FORNECEDOR DE ENSAIO',
      amountCents: 14219,
      code: 'ensaio',
      message: 'Venc: 16.02.2027 R$ 142,19',
    }
    const text = 'Distribuição de energia elétrica\nLeitura anterior: 10/01/2027'
    expect(pixDraft(text, '2026-12-26', pix)).toMatchObject({
      row: { description: 'Energia elétrica · FORNECEDOR DE ENSAIO', date: '2027-02-16', cents: 14219 },
      dateFromPix: true,
    })
    expect(pixDraft(text + '\nVencimento: 17/02/2027', '2026-12-26', pix)).toMatchObject({
      row: { date: '2027-02-17' },
      differentDate: true,
      dateFromPix: false,
    })
  })

  it('mantém valor e vencimento em branco quando o Pix dinâmico não os informa', () => {
    const pix = parsePix(withChecksum(dynamicPix))
    expect(pix).toEqual({ merchant: 'ENERGIA DE ENSAIO', code: withChecksum(dynamicPix) })
    expect(pixDraft('', '2026-12-14', pix!).row).toMatchObject({ date: '', cents: 0 })
    expect(pixDraft('Valor a pagar: R$ 91,50', '2026-12-14', pix!).row.cents).toBe(9150)
  })

  it('rejeita código corrompido, QR sem Pix e campos truncados', () => {
    expect(parsePix(withChecksum(staticPix).replace('179.40', '178.40'))).toBeUndefined()
    expect(parsePix(withChecksum(staticPix.replace('BR.GOV.BCB.PIX', 'BR.GOV.BCB.ABC')))).toBeUndefined()
    expect(parsePix(withChecksum(staticPix.replace('2639', '2640')))).toBeUndefined()
  })

  it('preserva o tipo fatura quando há Pix para pagar um cartão', () => {
    expect(identify('Fatura do cartão\nPague via Pix', true)).toBe('card')
  })
})
