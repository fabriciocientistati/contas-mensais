import { moneyToCents, type Category } from '../finance'
import type { PixDetails } from './pix'
import { boletoDates, boletoSuggestedDate, type BoletoDetails } from './boleto'

export type DocumentKind = 'boleto' | 'card' | 'expense'
export type DocumentRow = {
  description: string
  date: string
  cents: number
  count: number
  first: number
}

const amount = String.raw`(?:R\$\s*)?(\d{1,3}(?:\.\d{3})+,\d{2}|\d+,\d{2})`
const dated = /^(\d{2}[/.-]\d{2}(?:[/.-]\d{4})?)\s+(.+)$/u
const normalize = (value: string) =>
  value
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .toLowerCase()

export type CategoryRule = { description: string; categoryId: string }

export function merchantKey(description: string) {
  return normalize(description)
    .trim()
    .replace(/^(?:(?:mp|mercadopago|pagseguro|sumup|stone)\s*[*:]\s*)+/, '')
    .replace(/[^a-z0-9]+/g, ' ')
    .trim()
}

function civilDate(value: string, year?: number) {
  const parts = value.split(/[/.-]/).map(Number)
  const [day, month, explicitYear] = /^\d{4}/.test(value) ? [parts[2], parts[1], parts[0]] : parts
  const y = explicitYear ?? year
  if (!y || y < 1900 || y > 2199 || !month || !day) return ''
  const date = new Date(Date.UTC(y, month - 1, day))
  return date.getUTCDate() === day && date.getUTCMonth() + 1 === month ? date.toISOString().slice(0, 10) : ''
}

const fullDate = String.raw`\b(?:\d{4}-\d{2}-\d{2}|\d{1,2}\s*[/.-]\s*\d{1,2}\s*[/.-]\s*\d{4})\b`
const dueLabel = String.raw`\b(?:(?:data\s+de\s+)?vencimento(?:\s+(?:da\s+(?:conta|fatura)|do\s+(?:boleto|documento)))?|vence(?:\s+em)?|venc\b\.?|(?:pague|pagar)\s+ate)`
const dateAfter = new RegExp(String.raw`${dueLabel}\s*[:–—-]?\s*(${fullDate})`, 'g')
const dateColumns = new RegExp(
  String.raw`${dueLabel}|\b(?:data\s+(?:de\s+(?:emissao|processamento|leitura)|do\s+documento)|emissao|leitura\s+(?:anterior|atual))\b`,
  'g',
)
const dueHeading = new RegExp(String.raw`^${dueLabel}$`)
const dueAndAmountHeading = new RegExp(String.raw`^${dueLabel}\s*(?:[:|–—-]\s*)?(?:valor|total)\b`)
const dateAtStart = new RegExp(String.raw`^${fullDate}`)
const dateAnywhere = new RegExp(fullDate)
const datesInRow = new RegExp(fullDate, 'g')
const beneficiaryLabel = /^(?:nome\s+d[oa]\s+)?(?:benefici[aá]ri[oa](?:\s+final)?|cedente|estabelecimento)\b/i
const descriptionLabel = /^descri[cç][aã]o(?:\s+(?:da\s+cobran[cç]a|do\s+servi[cç]o|do\s+documento))?\b/i

function printedDueDate(lines: string[]) {
  const candidates = new Set<string>()
  for (const [index, source] of lines.entries()) {
    const line = normalize(source)
    for (const match of line.matchAll(dateAfter)) {
      if (/\b(?:apos|ate|desde|nao)\s+(?:o\s+)?$/.test(line.slice(0, match.index))) continue
      const date = civilDate(match[1])
      if (date) candidates.add(date)
    }
    const next = lines[index + 1]
    if (!next || !dateAtStart.test(next)) continue
    const columns = line.match(dateColumns) ?? []
    const dueIndex = columns.findIndex((label) => dueHeading.test(label))
    if (dueIndex < 0 || dateAnywhere.test(line)) continue
    const values = next.match(datesInRow) ?? []
    if (
      values.length === columns.length &&
      (columns.length > 1 ||
        dueHeading.test(line.replace(/[:–—-]$/, '').trim()) ||
        dueAndAmountHeading.test(line))
    ) {
      const date = civilDate(values[dueIndex])
      if (date) candidates.add(date)
    }
  }
  return candidates.size === 1 ? [...candidates][0] : ''
}

export function pixMessageDetails(message = '') {
  const due = printedDueDate([message])
  const otherContent = normalize(message)
    .replace(dateAfter, '')
    .replace(/(?:\bvalor(?:\s+total)?\s*:?\s*(?:r\$\s*)?|r\$\s*)\d[\d.]*,\d{2}\b/g, '')
  return { due, description: /[a-z0-9]/.test(otherContent) ? message : '' }
}

function utilityDescription(text: string) {
  const folded = normalize(text)
  if (/\b(?:energia eletrica|consumo\s+(?:de\s+|em\s+)?kwh|conta de luz)\b/.test(folded))
    return 'Energia elétrica'
  if (/\b(?:conta|fatura)\s+(?:de\s+|da\s+)?(?:agua|saneamento)\b/.test(folded)) return 'Conta de água'
  if (/\b(?:conta|fatura)\s+(?:de\s+|da\s+)?internet\b/.test(folded)) return 'Internet residencial'
  if (/\b(?:conta|fatura)\s+(?:de\s+|do\s+)?gas\b/.test(folded)) return 'Gás encanado'
  return ''
}

function labeledDescription(lines: string[], label: RegExp) {
  for (const [index, line] of lines.entries()) {
    const match = line.match(label)
    if (!match) continue
    const suffix = line.slice(match[0].length).replace(/^\s*[:–—-]?\s*/, '')
    const value = (suffix || lines[index + 1] || '')
      .split(/\s+(?:CPF|CNPJ|CPF\/CNPJ|Vencimento|Endere[cç]o)\b/i)[0]
      .trim()
    if (
      /^\p{L}/u.test(value) &&
      !/^(?:cpf|cnpj|vencimento|data|endereco|valor|pagador|agencia|codigo)\b/.test(normalize(value))
    )
      return value.slice(0, 120)
  }
  return ''
}
const totals =
  /(?:valor\s+(?:do\s+documento|a\s+pagar|total|cobrado)|total\s+(?:a\s+pagar|da\s+fatura|da\s+compra))\s*[:-]?\s*$/iu
const omit =
  /^(?:pagamento (?:da fatura|recebido|efetuado)|credito |estorno |saldo |total |valor |limite |vencimento |encargos totais)/i

export function identify(text: string, hasPaymentCode = false): DocumentKind {
  const folded = normalize(text)
  if (/fatura\s+(?:do|de)\s+cartao|limite (?:disponivel|do cartao)|compras no cartao/.test(folded))
    return 'card'
  if (
    /\bfatura\b/.test(folded) &&
    text.split(/\r?\n/).some((line) => {
      const row = normalize(line.trim().match(dated)?.[2] ?? '')
      return /^\p{L}/u.test(row) && !/^(?:r\$|valor|total|vencimento)/.test(row) && /\d,\d{2}$/.test(row)
    })
  )
    return 'card'
  if (utilityDescription(text)) return 'boleto'
  if (hasPaymentCode && !/cart[aã]o de cr[eé]dito|cr[eé]dito parcelado|melhor dia de compra/i.test(text))
    return 'boleto'
  if (/linha digitavel|codigo de barras|beneficiario|nosso numero|\bboleto\b/.test(folded)) return 'boleto'
  if (/fatura|cartao de credito|credito parcelado|\d{1,3}\s*\/\s*\d{1,3}\s+\d+,\d{2}/.test(folded))
    return 'card'
  return 'expense'
}

export function parseDocument(text: string, kind: DocumentKind, today: string) {
  const lines = text
    .split(/\r?\n/)
    .map((line) => line.replace(/\s+/g, ' ').trim())
    .filter(Boolean)
  const due = printedDueDate(lines)
  const rows: DocumentRow[] = []
  let skipped = 0
  if (kind === 'card') {
    for (const line of lines) {
      const source = line.match(dated)
      if (!source) continue
      const captured = source[2].match(new RegExp(String.raw`^(.*?)\s+(-?\s*${amount})\s*$`, 'u'))
      if (!captured) continue
      const [, merchant, signed, value] = captured
      if (/^-/.test(signed.trim()) || omit.test(normalize(merchant))) {
        skipped++
        continue
      }
      const installment = merchant.match(/\s+(?:parc(?:ela)?\.?\s*)?(\d{1,3})\s*[/]\s*(\d{1,3})\s*$/iu)
      const first = installment ? Number(installment[1]) : 1
      const count = installment ? Number(installment[2]) : 1
      if (first < 1 || count < first || count > 120) {
        skipped++
        continue
      }
      const anchor = due || today
      const year = Number(anchor.slice(0, 4))
      let date = civilDate(source[1], year)
      if (source[1].length === 5 && date > anchor) date = civilDate(source[1], year - 1)
      rows.push({
        description: (installment ? merchant.slice(0, installment.index) : merchant).trim().slice(0, 120),
        date,
        cents: moneyToCents(value),
        first,
        count,
      })
    }
    return { due, rows, skipped }
  }

  let cents = 0
  for (const line of lines) {
    const monetary = line.match(new RegExp(String.raw`^(.*?)\s*${amount}\s*$`, 'u'))
    if (monetary && totals.test(monetary[1])) {
      cents = moneyToCents(monetary[2])
      break
    }
  }
  if (!cents) {
    for (let index = 0; index + 1 < lines.length; index++) {
      if (!totals.test(lines[index])) continue
      const nextValue = lines[index + 1].match(new RegExp(String.raw`^${amount}$`, 'u'))
      if (nextValue) {
        cents = moneyToCents(nextValue[1])
        break
      }
    }
  }
  const beneficiary = labeledDescription(lines, beneficiaryLabel)
  const utility = utilityDescription(text)
  const description =
    labeledDescription(lines, descriptionLabel) ||
    [utility, normalize(beneficiary) !== normalize(utility) && beneficiary]
      .filter(Boolean)
      .join(' · ')
      .slice(0, 120)
  const date =
    due ||
    (kind === 'expense'
      ? civilDate(
          lines.join(' ').match(/(?:data da compra|emiss[aã]o)\s*:?\s*(\d{2}[/.-]\d{2}[/.-]\d{4})/iu)?.[1] ??
            '',
        )
      : '')
  const installment = lines.join(' ').match(new RegExp(String.raw`\b([1-9]\d?)\s*x\s+de\s+${amount}`, 'iu'))
  const count = installment ? Number(installment[1]) : 1
  if (!cents && installment) cents = moneyToCents(installment[2]) * count
  rows.push({ description, date, cents, count, first: 1 })
  return { due, rows, skipped }
}

export function pixDraft(text: string, today: string, pix: PixDetails) {
  const {
    rows: [document],
    due,
  } = parseDocument(text, 'boleto', today)
  const utility = utilityDescription(text)
  const message = pixMessageDetails(pix.message)
  const row: DocumentRow = {
    description:
      message.description ||
      (document.description !== utility && document.description) ||
      [utility, pix.merchant].filter(Boolean).join(' · ').slice(0, 120),
    date: due || message.due,
    cents: pix.amountCents ?? document.cents,
    count: 1,
    first: 1,
  }
  const differentAmount =
    pix.amountCents !== undefined && document.cents > 0 && pix.amountCents !== document.cents
  return {
    row,
    differentAmount,
    differentDate: !!due && !!message.due && due !== message.due,
    dateFromPix: !due && !!message.due,
  }
}

export function boletoDraft(text: string, today: string, boleto: BoletoDetails, pix?: PixDetails) {
  const {
    rows: [document],
    due,
  } = parseDocument(text, 'boleto', today)
  const dates = boletoDates(boleto.dueFactor)
  const suggestedDate = due ? '' : boletoSuggestedDate(boleto.dueFactor, today)
  const message = pixMessageDetails(pix?.message)
  const pixRow = pix && pixDraft(text, today, pix).row
  const cents = boleto.amountCents ?? (document.cents || (pixRow ? pixRow.cents : 0))
  return {
    row: {
      description:
        message.description ||
        document.description ||
        (pixRow && pixRow.description) ||
        (boleto.electricity ? 'Energia elétrica' : ''),
      date: due || suggestedDate || message.due,
      cents,
      count: 1,
      first: 1,
    },
    differentAmount: [document.cents, boleto.amountCents, pix?.amountCents].some(
      (value) => !!value && value !== cents,
    ),
    differentDate:
      (!!due && dates.length > 0 && !dates.includes(due)) ||
      (!!message.due && (due ? due !== message.due : dates.length > 0 && !dates.includes(message.due))),
    dateFromCode: !due && !!suggestedDate,
    dateFromPix: !due && !suggestedDate && !!message.due,
  }
}

const categoryRules: [RegExp, RegExp][] = [
  [
    /\b(?:ifood|supermerc\w*|hipermerc\w*|atacadao|assai|padaria|panific\w*|acougue|hortifruti|frutaria|restaurante|pizzaria|lanchonete|hamburg\w*|sorveteria|cafeteria|burguer|burger king|mcdonald\w*|mc donald\w*|churrasc\w*|confeitaria|carrefour)\b/,
    /aliment|supermerc/,
  ],
  [
    /\b(?:farmacia|drogaria|hospital|clinica|laboratorio|odont\w*|dentista|fisioterapia|psicolog\w*|ultrassom|drogasil|drogaraia|pague menos)\b/,
    /saude|farmac/,
  ],
  [
    /\b(?:posto|combust\w*|uber|99 app|99 corrida|estacionamento|pedagio|gasolina|oficina|auto pecas|borracharia|sem parar|lavacar|lava jato|rodoviaria)\b/,
    /transport|combust/,
  ],
  [
    /\b(?:escola|faculdade|universidade|curso|livraria|colegio|mensalidade escolar|papelaria|udemy|alura)\b/,
    /educa/,
  ],
  [
    /\b(?:condominio|aluguel|energia eletr\w*|saneamento|internet residencial|gas encanado|materiais de construcao|casa e construcao)\b/,
    /moradia|casa/,
  ],
  [
    /\b(?:cinema|streaming|netflix|spotify|teatro|ingresso\w*|ticketmaster|prime video|disney plus|playstation|steam|xbox)\b/,
    /assinatur|lazer|entreten/,
  ],
  [/\b(?:pet shop|petshop|petz|cobasi|veterinari\w*|racao)\b/, /pets?|animais/],
  [/\b(?:vestuario|moda|calcados|roupas|renner|riachuelo|marisa|centauro|shein)\b/, /vestuario|moda|roupas/],
  [/\b(?:eletronicos|informatica|kabum|pichau|terabyte|notebook|computador)\b/, /tecnolog|eletron|informat/],
  [/\b(?:mercado livre|mercadolivre|shopee|amazon|magalu)\b/, /^compras(?: online)?$|marketplace/],
  [/\b(?:iof|anuidade|encargos bancarios|tarifa bancaria)\b/, /taxas|encargos|tarifas|financeir/],
]

export function suggestCategory(description: string, categories: Category[]) {
  const key = merchantKey(description)
  for (const [merchant, aliases] of categoryRules) {
    if (!merchant.test(key)) continue
    const category = categories.find((item) => aliases.test(normalize(item.name)))
    if (category) return category.id
  }
  return ''
}

export async function documentRequestId(fingerprint: string, row: number, destination: string) {
  const bytes = new Uint8Array(
    await crypto.subtle.digest(
      'SHA-256',
      new TextEncoder().encode(JSON.stringify([fingerprint, row, destination])),
    ),
  )
  const hex = Array.from(bytes.slice(0, 16), (byte) => byte.toString(16).padStart(2, '0')).join('')
  return [
    hex.slice(0, 8),
    hex.slice(8, 12),
    '4' + hex.slice(13, 16),
    'a' + hex.slice(17, 20),
    hex.slice(20),
  ].join('-')
}
