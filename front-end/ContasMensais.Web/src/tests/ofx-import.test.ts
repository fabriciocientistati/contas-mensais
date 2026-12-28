import { describe, expect, it } from 'vitest'
import { decodeOfx, ofxCents, parseOfx } from '../documents/ofx'

const row = (fields: Record<string, string>) =>
  '<STMTTRN>\n' +
  Object.entries(fields)
    .map(([tag, value]) => '<' + tag + '>' + value)
    .join('\n') +
  '\n</STMTTRN>\n'
const file = (rows: string, wrapper = 'STMTRS') =>
  'OFXHEADER:100\nDATA:OFXSGML\nCHARSET:1252\n\n<OFX><' +
  wrapper +
  '><BANKTRANLIST>\n' +
  rows +
  '</BANKTRANLIST><LEDGERBAL><BALAMT>10.00</LEDGERBAL></' +
  wrapper +
  '></OFX>'

describe('Extrato OFX', () => {
  it('lê o formato antigo, sem fechamento de campos, e junta nome e detalhe', () => {
    const items = parseOfx(
      file(
        row({ TRNTYPE: 'DEBIT', DTPOSTED: '20270110120000[-3:BRT]', TRNAMT: '-150.75', FITID: 'A1', NAME: 'PIX', MEMO: 'Energia &amp; Luz' }) +
          row({ TRNTYPE: 'CREDIT', DTPOSTED: '20270111', TRNAMT: '2500.00', FITID: 'A2', MEMO: 'SALARIO' }) +
          row({ TRNTYPE: 'OTHER', DTPOSTED: '20270111', TRNAMT: '0.00', MEMO: 'SALDO' }),
      ),
    )
    expect(items).toEqual([
      { id: 'A1', date: '2027-01-10', amountCents: -15075, description: 'PIX Energia & Luz' },
      { id: 'A2', date: '2027-01-11', amountCents: 250000, description: 'SALARIO' },
    ])
  })
  it('lê o formato XML em uma linha só', () => {
    const xml =
      '<?xml version="1.0"?><OFX><STMTRS><STMTTRN><DTPOSTED>20270105</DTPOSTED><TRNAMT>-10,5</TRNAMT><MEMO>Tarifa</MEMO></STMTTRN></STMTRS></OFX>'
    expect(parseOfx(xml)).toEqual([{ id: null, date: '2027-01-05', amountCents: -1050, description: 'Tarifa' }])
  })
  it('usa o tipo quando o banco não informa o sinal', () => {
    const items = parseOfx(
      file(
        row({ TRNTYPE: 'DEBIT', DTPOSTED: '20270105', TRNAMT: '10.00', MEMO: 'Conta' }) +
          row({ TRNTYPE: 'CREDIT', DTPOSTED: '20270105', TRNAMT: '20.00', MEMO: 'Pix' }),
      ),
    )
    expect(items.map((x) => x.amountCents)).toEqual([-1000, 2000])
  })
  it('entende os formatos de valor usados pelos bancos', () => {
    expect(['-1234.56', '-1.234,56', '1,234.56', '+7', '1.234', '-0,5', '.75'].map(ofxCents)).toEqual([
      -123456, -123456, 123456, 700, 123400, -50, 75,
    ])
    for (const bad of ['', '-', 'abc', '1.23.45', '12,34,56']) expect(ofxCents(bad)).toBeNaN()
  })
  it('recusa cartão de crédito, datas impossíveis e outros arquivos', () => {
    const purchase = row({ DTPOSTED: '20270105', TRNAMT: '-10.00', MEMO: 'Loja' })
    expect(() => parseOfx(file(purchase, 'CCSTMTRS'))).toThrow('cartão de crédito')
    expect(() => parseOfx(file(row({ DTPOSTED: '20270231', TRNAMT: '1.00' })))).toThrow('data ou o valor')
    expect(() => parseOfx(file(purchase) + file(purchase, 'CCSTMTRS'))).toThrow('mais de uma conta')
    expect(() => parseOfx(file(purchase) + file(purchase))).toThrow('mais de uma conta')
    expect(() => parseOfx('data;tipo')).toThrow('não é um extrato')
    expect(() => parseOfx(file(''))).toThrow('não tem movimentações')
  })
  it('recupera acentos do padrão antigo do Windows', () => {
    expect(decodeOfx(new Uint8Array([0x50, 0xc3, 0x4f]).buffer)).toBe('PÃO')
    expect(decodeOfx(new TextEncoder().encode('Pão').buffer as ArrayBuffer)).toBe('Pão')
  })
})
