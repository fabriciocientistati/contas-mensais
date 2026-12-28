export type StatementItem = { id: string | null; date: string; amountCents: number; description: string }
export const statementLimit = 500

const debitTypes = /^(DEBIT|FEE|PAYMENT|CHECK|ATM|POS|SRVCHG|DIRECTDEBIT|REPEATPMT)$/

/** O cabeçalho do OFX costuma errar a codificação. UTF-8 inválido indica o padrão antigo do Windows. */
export function decodeOfx(bytes: ArrayBuffer): string {
  try {
    return new TextDecoder('utf-8', { fatal: true }).decode(bytes)
  } catch {
    return new TextDecoder('windows-1252').decode(bytes)
  }
}

function entities(value: string) {
  const named: Record<string, string> = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ' }
  return value.replace(/&(#x?[\da-f]+|[a-z]+);/gi, (all, code: string) => {
    if (code[0] !== '#') return named[code.toLowerCase()] ?? all
    const point = /^#x/i.test(code) ? parseInt(code.slice(2), 16) : parseInt(code.slice(1), 10)
    return point > 31 && point <= 0x10ffff ? String.fromCodePoint(point) : ' '
  })
}

/** No OFX antigo, o campo termina na quebra de linha ou no próximo sinal de menor. */
function field(block: string, name: string) {
  const match = block.match(new RegExp('<' + name + '>([^<\\r\\n]*)', 'i'))
  return match
    ? entities(match[1])
        .replace(/[\p{C}\s]+/gu, ' ')
        .trim()
    : ''
}

export function ofxCents(raw: string): number {
  const value = raw.replace(/\s/g, '')
  const match = value.match(/^([+-]?)([\d.,]*?)(?:[.,](\d{1,2}))?$/)
  if (!match || !/\d/.test(value)) return NaN
  const whole = match[2]
  // Fora da parte decimal, ponto e vírgula só valem como separador de milhar.
  if (/[.,]/.test(whole) && !/^\d{1,3}([.,]\d{3})+$/.test(whole)) return NaN
  const cents = Number((whole.replace(/[.,]/g, '') || '0') + (match[3] ?? '').padEnd(2, '0'))
  return Number.isSafeInteger(cents) ? (match[1] === '-' ? -cents : cents) : NaN
}

export function parseOfx(text: string): StatementItem[] {
  if (!/<OFX>/i.test(text)) throw new Error('Este arquivo não é um extrato OFX.')
  if (/<CCSTMTRS>/i.test(text) && !/<STMTRS>/i.test(text))
    throw new Error(
      'Este OFX é de cartão de crédito. Use o extrato da conta, ou importe a fatura por foto ou PDF.',
    )
  // Cada importação vale para uma única conta financeira.
  if ((text.match(/<(CC)?STMTRS>/gi)?.length ?? 0) > 1)
    throw new Error('Este arquivo reúne mais de uma conta ou cartão. Exporte o extrato de uma conta por vez.')
  const blocks = text.split(/<STMTTRN>/i).slice(1)
  if (!blocks.length) throw new Error('O extrato não tem movimentações.')
  if (blocks.length > statementLimit)
    throw new Error('O extrato pode ter até ' + statementLimit + ' movimentações. Exporte um período menor.')
  const rows = blocks.map((raw) => {
    const block = raw.split(/<\/STMTTRN>|<\/BANKTRANLIST>/i)[0]
    const date = field(block, 'DTPOSTED').match(/^(\d{4})(\d{2})(\d{2})/)
    const iso = date ? date[1] + '-' + date[2] + '-' + date[3] : ''
    const cents = ofxCents(field(block, 'TRNAMT'))
    const parsed = new Date(iso + 'T00:00:00Z')
    if (!iso || Number.isNaN(parsed.getTime()) || parsed.toISOString().slice(0, 10) !== iso || Number.isNaN(cents))
      throw new Error('Não foi possível ler a data ou o valor de uma movimentação do extrato.')
    const name = field(block, 'NAME')
    const memo = field(block, 'MEMO')
    const description =
      !name || memo.toLowerCase().includes(name.toLowerCase())
        ? memo
        : !memo || name.toLowerCase().includes(memo.toLowerCase())
          ? name
          : name + ' ' + memo
    return {
      id: field(block, 'FITID').slice(0, 255) || null,
      date: iso,
      amountCents: cents,
      description: [...(description || 'Movimentação do extrato')].slice(0, 110).join('').slice(0, 120).trim(),
      debit: debitTypes.test(field(block, 'TRNTYPE').toUpperCase()),
    }
  })
  // Alguns bancos exportam débitos sem o sinal e indicam o sentido só pelo tipo.
  const unsigned = rows.every((row) => row.amountCents >= 0)
  const items = rows
    .filter((row) => row.amountCents !== 0)
    .map(({ debit, ...row }) => (unsigned && debit ? { ...row, amountCents: -row.amountCents } : row))
  if (!items.length) throw new Error('O extrato não tem movimentações.')
  return items
}
