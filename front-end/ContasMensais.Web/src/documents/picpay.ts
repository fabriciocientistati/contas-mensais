import { moneyToCents, type Category } from '../finance'
import { suggestCategory, type DocumentRow } from './parse'

export type PicPayRow = DocumentRow & { bankCategory: string; cardEnding: string; line: number }
export type PicPaySource = {
  name: string
  fingerprint: string
  rows: PicPayRow[]
  issues: { line: number; reason: string }[]
  skipped: number
}

const columns = ['data', 'descricao', 'valor', 'categoria', 'final do cartao']
const folded = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .trim()
    .toLowerCase()

export function isPicPayCsv(content: string) {
  const header = content
    .replace(/^\uFEFF/, '')
    .trimStart()
    .split(/\r?\n/, 1)[0]
  const names = header.split(';').map((name) => folded(name.trim().replace(/^"|"$/g, '')))
  return names.length === columns.length && names.every((name, index) => name === columns[index])
}

function csvRows(content: string) {
  const records: { fields: string[]; line: number }[] = []
  let fields: string[] = []
  let text = ''
  let quoted = false
  let line = 1
  let start = line
  const finishRecord = () => {
    fields.push(text)
    if (fields.some((field) => field.trim())) records.push({ fields, line: start })
    fields = []
    text = ''
  }
  const input = content.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n')
  for (let index = 0; index < input.length; index++) {
    const character = input[index]
    if (character === '"') {
      if (quoted && input[index + 1] === '"') {
        text += '"'
        index++
      } else if (quoted || !text.trim()) {
        quoted = !quoted
      } else {
        throw new Error('Aspas inválidas na linha ' + line + ' do CSV.')
      }
    } else if (character === ';' && !quoted) {
      fields.push(text)
      text = ''
    } else if (character === '\n') {
      line++
      if (quoted) text += ' '
      else {
        finishRecord()
        start = line
      }
    } else {
      text += character
    }
  }
  if (quoted) throw new Error('Aspas não fechadas na linha ' + start + ' do CSV.')
  finishRecord()
  return records
}

function validDate(value: string) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || value < '1900-01-01' || value > '2190-12-31') return false
  const parsed = new Date(value + 'T00:00:00Z')
  return Number.isFinite(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value
}

export async function readPicPayCsv(content: string, name: string): Promise<PicPaySource> {
  if (!isPicPayCsv(content)) throw new Error('Cabeçalho do CSV do PicPay não reconhecido.')
  const records = csvRows(content).slice(1)
  if (records.length > 250) throw new Error('Selecione um CSV do PicPay de até 250 linhas.')
  const rows: PicPayRow[] = []
  const issues: PicPaySource['issues'] = []
  let skipped = 0
  for (const { fields, line } of records) {
    if (fields.length !== columns.length) {
      issues.push({ line, reason: 'A linha precisa ter as cinco colunas do PicPay.' })
      continue
    }
    const [date, rawDescription, value, bankCategory, cardEnding] = fields.map((field) => field.trim())
    const cents = moneyToCents(value)
    if (
      /^(?:pagamentos?|estornos?|creditos?)\b/.test(folded(bankCategory)) ||
      /^(?:pagamento\s+(?:(?:da\s+)?fatura|recebido|efetuado|debito)|estorno\s+(?:de\s+)?compra)\b/.test(
        folded(rawDescription),
      ) ||
      cents < 0
    ) {
      skipped++
      continue
    }
    const installment =
      rawDescription.match(/(?:\s*(?:parcela|parc)\.?\s*|\s+|\*)(\d{1,3})\s*\/\s*(\d{1,3})\s*$/iu) ??
      (folded(bankCategory) === 'parcelamentos' ? rawDescription.match(/(?<!\d)(\d{2})\/(\d{2})\s*$/u) : null)
    const first = installment ? Number(installment[1]) : 1
    const count = installment ? Number(installment[2]) : 1
    const description = (installment ? rawDescription.slice(0, installment.index) : rawDescription).trim()
    if (
      !validDate(date) ||
      !description ||
      !(cents > 0) ||
      !/^\d{4}$/.test(cardEnding) ||
      first < 1 ||
      count < first ||
      count > 120
    ) {
      issues.push({ line, reason: 'Confira data, descrição, valor, final do cartão ou parcela.' })
      continue
    }
    rows.push({
      date,
      description: description.slice(0, 120),
      cents,
      first,
      count,
      bankCategory,
      cardEnding,
      line,
    })
  }
  if (!rows.length && !issues.length) throw new Error('O CSV do PicPay não contém compras para importar.')
  const digest = await crypto.subtle.digest(
    'SHA-256',
    new TextEncoder().encode(JSON.stringify(records.map((row) => row.fields))),
  )
  const fingerprint = Array.from(new Uint8Array(digest), (byte) => byte.toString(16).padStart(2, '0')).join(
    '',
  )
  return { name, fingerprint, rows, skipped, issues }
}

export function suggestPicPayCategory(row: PicPayRow, categories: Category[]) {
  const match = categories.find((category) => folded(category.name) === folded(row.bankCategory))
  return match?.id || suggestCategory(row.description, categories)
}

export function suggestPicPayCard(ending: string, cards: { id: string; name: string }[]) {
  const matches = cards.filter((card) => new RegExp('(?:^|\\D)' + ending + '(?!\\d)').test(card.name))
  return matches.length === 1 ? matches[0].id : ''
}
