import { describe, expect, it } from 'vitest'
import { merchantDisplay } from './merchantDisplay'

describe('merchantDisplay', () => {
  it('removes the location and separates a joined merchant name', () => {
    expect(merchantDisplay('KelluSComercioE .VARZEA GRA BRA')).toBe('KelluS Comércio')
  })

  it('preserves descriptions that do not carry a statement location', () => {
    expect(merchantDisplay('Loja.BR')).toBe('Loja.BR')
    expect(merchantDisplay('Pix BR')).toBe('Pix BR')
    expect(merchantDisplay('Conta de luz .jan 2027')).toBe('Conta de luz .jan 2027')
  })
})
