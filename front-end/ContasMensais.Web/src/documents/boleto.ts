export type BoletoDetails = {
  barcode: string
  line: string
  amountCents?: number
  dueFactor?: number
  electricity?: boolean
}

function mod10(digits: string) {
  let sum = 0
  for (let i = 0; i < digits.length; i++) {
    const product = Number(digits[digits.length - 1 - i]) * (2 - (i % 2))
    sum += product > 9 ? product - 9 : product
  }
  return (10 - (sum % 10)) % 10
}

function remainder11(digits: string) {
  let sum = 0
  for (let i = 0; i < digits.length; i++) {
    sum += Number(digits[digits.length - 1 - i]) * (2 + (i % 8))
  }
  return sum % 11
}

function collectionCheck(reference: string) {
  if (reference === '6' || reference === '7') return mod10
  if (reference !== '8' && reference !== '9') return undefined
  return (digits: string) => {
    const remainder = remainder11(digits)
    return remainder <= 1 ? 0 : 11 - remainder
  }
}

function checkedBlock(block: string, check: (digits: string) => number) {
  return check(block.slice(0, -1)) === Number(block.slice(-1))
}

function amount(digits: string) {
  const cents = Number(digits)
  return cents > 0 && cents <= 9_999_999_999 ? cents : undefined
}

function parseCollection(barcode: string): BoletoDetails | undefined {
  if (!/^8[1-79][6-9]/.test(barcode)) return undefined
  const check = collectionCheck(barcode[2])
  if (!check || check(barcode.slice(0, 3) + barcode.slice(4)) !== Number(barcode[3])) return undefined
  return {
    barcode,
    line: Array.from({ length: 4 }, (_, index) => {
      const block = barcode.slice(index * 11, (index + 1) * 11)
      return block + check(block)
    }).join(''),
    amountCents: /[68]/.test(barcode[2]) ? amount(barcode.slice(4, 15)) : undefined,
    electricity: barcode[1] === '3',
  }
}

function parseBank(barcode: string): BoletoDetails | undefined {
  if (barcode[3] !== '9' || barcode.startsWith('000')) return undefined
  const digit = 11 - remainder11(barcode.slice(0, 4) + barcode.slice(5))
  if ((digit > 9 ? 1 : digit) !== Number(barcode[4])) return undefined
  const blocks = [barcode.slice(0, 4) + barcode.slice(19, 24), barcode.slice(24, 34), barcode.slice(34)]
  const line = blocks.map((block) => block + mod10(block)).join('') + barcode.slice(4, 19)
  return { barcode, line, amountCents: amount(barcode.slice(9, 19)), dueFactor: Number(barcode.slice(5, 9)) }
}

export function parseBoleto(input: string): BoletoDetails | undefined {
  const digits = input.replace(/[.\s-]/g, '')
  if (!/^\d{44}(?:\d{3,4})?$/.test(digits)) return undefined

  if (digits.length === 44) return parseCollection(digits) ?? parseBank(digits)
  if (digits.length === 48) {
    const check = collectionCheck(digits[2])
    const blocks = digits.match(/\d{12}/g)!
    return check && blocks.every((block) => checkedBlock(block, check))
      ? parseCollection(blocks.map((block) => block.slice(0, -1)).join(''))
      : undefined
  }

  const blocks = [digits.slice(0, 10), digits.slice(10, 21), digits.slice(21, 32)]
  if (!blocks.every((block) => checkedBlock(block, mod10))) return undefined
  return parseBank(
    digits.slice(0, 4) +
      digits.slice(32) +
      blocks.map((block, i) => block.slice(i === 0 ? 4 : 0, -1)).join(''),
  )
}

/** Tipo de conta informado no próprio código de arrecadação. O boleto bancário não traz essa informação. */
export function boletoKind(boleto: BoletoDetails | undefined) {
  if (!boleto || boleto.dueFactor !== undefined) return ''
  const kinds: Record<string, string> = {
    '1': 'Prefeitura',
    '2': 'Água e esgoto',
    '3': 'Energia elétrica',
    '4': 'Telefone e internet',
    '7': 'Multa de trânsito',
  }
  return kinds[boleto.barcode[1]] ?? ''
}

export function findBoleto(text: string): BoletoDetails | undefined {
  // Preserva as quebras de linha entre campos impressos e evita cortar um número maior.
  const formatted =
    /(?<!\d)(?:\d{5}\.\d{5}\s+\d{5}\.\d{6}\s+\d{5}\.\d{6}\s+\d\s+\d{14}|(?:\d{11}[- ]\d\s+){3}\d{11}[- ]\d)(?!\d)/g
  for (const candidate of [...text.matchAll(formatted)]
    .map(([value]) => value)
    .concat(text.match(/\d(?:[. \t-]*\d)+/g) ?? [])) {
    const details = parseBoleto(candidate)
    if (details) return details
  }
}

export function boletoDates(factor: number | undefined) {
  if (factor === undefined || factor < 1000) return []
  const from = (base: number, days: number) => new Date(base + days * 86_400_000).toISOString().slice(0, 10)
  return [from(Date.UTC(2025, 1, 22), factor - 1000), from(Date.UTC(1997, 9, 7), factor)]
}

export function boletoSuggestedDate(factor: number | undefined, today: string) {
  const [current, previous] = boletoDates(factor)
  return (today >= '2025-02-22' ? current : previous) ?? ''
}
