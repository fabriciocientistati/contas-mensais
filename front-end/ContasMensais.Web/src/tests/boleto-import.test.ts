import { describe, expect, it } from 'vitest'
import { findBoleto, parseBoleto } from '../documents/boleto'
import { boletoDraft, identify } from '../documents/parse'

const bankBars = '00191168500000179401234567890123456789012345'
const bankLine = '00191.23454 67890.123457 67890.123457 1 16850000017940'
const energyBars = '83820000001794012345678901234567890123456789'
const energyLine = '83820000001-0 79401234567-1 89012345678-5 90123456789-4'

describe('importação de boleto', () => {
  it('normaliza código bancário e linha digitável para a mesma referência', () => {
    const boleto = parseBoleto(bankLine)
    expect(boleto).toEqual({
      barcode: bankBars,
      line: bankLine.replace(/[. ]/g, ''),
      amountCents: 17940,
      dueFactor: 1685,
    })
    expect(parseBoleto(bankBars)).toEqual(boleto)
    expect(findBoleto('Linha digitável: ' + bankLine.replace(' 67890.', '\n67890.'))).toEqual(boleto)
  })

  it('confere os DVs de cada campo e o DV geral', () => {
    expect(parseBoleto(bankLine.replace('23454', '23455'))).toBeUndefined()
    expect(parseBoleto(bankLine.replace(' 1 1685', ' 9 1685'))).toBeUndefined()
    expect(parseBoleto(energyLine.replace('678-5', '678-6'))).toBeUndefined()
    expect(findBoleto('ID: 9' + bankBars)).toBeUndefined()
    expect(parseBoleto('0'.repeat(44))).toBeUndefined()
  })

  it('lê conta de energia com módulo 11 e preserva o vencimento ausente do código', () => {
    const boleto = parseBoleto(energyLine)!
    expect(boleto).toEqual({
      barcode: energyBars,
      line: energyLine.replace(/[- ]/g, ''),
      amountCents: 17940,
      electricity: true,
    })
    expect(parseBoleto(energyBars)).toEqual(boleto)
    expect(boletoDraft('', '2026-12-26', boleto).row).toMatchObject({
      description: 'Energia elétrica',
      date: '',
      cents: 17940,
    })
    expect(boletoDraft('Vencimento: 08/01/2027', '2026-12-26', boleto).row.date).toBe('2027-01-08')
  })

  it('lê arrecadação de módulo 10 e mantém referência fora do valor', () => {
    const bars = '82660000002150412345678901234567890123456789'
    expect(parseBoleto(bars)?.amountCents).toBe(21504)
    const referenceOnly = '82740000002150412345678901234567890123456789'
    expect(parseBoleto(referenceOnly)).toMatchObject({ amountCents: undefined, barcode: referenceOnly })
  })

  it('prefere vencimento impresso, aceita o ciclo anterior e sinaliza divergências', () => {
    const boleto = parseBoleto(bankBars)!
    const modern = boletoDraft('', '2026-12-26', boleto)
    expect(modern.row.date).toBe('2027-01-08')
    expect(modern.dateFromCode).toBe(true)
    const legacy = boletoDraft('', '2002-01-01', boleto).row.date
    expect(
      boletoDraft('Vencimento: ' + legacy.split('-').reverse().join('/'), '2026-12-26', boleto).differentDate,
    ).toBe(false)
    const printed = boletoDraft(
      'Beneficiário: Fornecedor\nVencimento: 09/01/2027\nTotal a pagar: R$ 120,00',
      '2026-12-26',
      boleto,
    )
    expect(printed.row).toMatchObject({ description: 'Fornecedor', date: '2027-01-09', cents: 17940 })
    expect(printed).toMatchObject({ differentDate: true, differentAmount: true })
    expect(identify('Fatura do cartão com boleto', true)).toBe('card')
  })
})
