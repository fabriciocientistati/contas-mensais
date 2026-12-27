import { moneyToCents } from '../finance'
import type { DocumentRow } from './parse'

export type PdfLine = { y: number; parts: { x: number; text: string }[] }
export type OurocardInvoice = {
  due: string
  rows: DocumentRow[]
  skipped: number
  future: number
  invalid: number
}

const fold = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .trim()
    .toLowerCase()
    .replace(/\s+/g, ' ')
const lineText = (line: PdfLine) => line.parts.map(({ text }) => text.trim()).join(' ')
const fullDate = /\b(\d{2})\/(\d{2})\/(\d{4})\b/
const transactionDate = /^(\d{2})\/(\d{2})(?:\/(\d{4}))?$/
const installment = /\b(?:parc(?:ela)?\.?\s*)(\d{1,3})\s*\/\s*(\d{1,3})\b/i

function isoDate(day: string, month: string, year: number) {
  if (year < 1900 || year > 2190) return ''
  const date = new Date(Date.UTC(year, Number(month) - 1, Number(day)))
  return date.getUTCMonth() + 1 === Number(month) && date.getUTCDate() === Number(day)
    ? date.toISOString().slice(0, 10)
    : ''
}

function readFullDate(text: string) {
  const match = text.match(fullDate)
  return match ? isoDate(match[1], match[2], Number(match[3])) : ''
}

function readDue(cover: PdfLine[]) {
  for (const line of cover) {
    const label = line.parts.find((part) => /^(?:data (?:de|do) )?vencimento\b/.test(fold(part.text)))
    if (!label) continue
    const inline = readFullDate(label.text)
    if (inline) return inline
    const value = cover
      .filter((candidate) => candidate.y <= line.y && line.y - candidate.y <= 38)
      .flatMap((candidate) => candidate.parts)
      .find((part) => Math.abs(part.x - label.x) < 10 && fullDate.test(part.text))
    if (value) return readFullDate(value.text)
  }
  return ''
}

export function parseOurocard(pages: PdfLine[][]): OurocardInvoice | undefined {
  const cover = pages[0] ?? []
  if (!cover.some((line) => /\bourocard\b/.test(fold(lineText(line))))) return
  const sections = pages.flat().map(lineText)
  if (!sections.some((line) => /^lancamentos nesta fatura\b/.test(fold(line)))) return

  const due = readDue(cover)
  const closing = readFullDate(sections.find((line) => /^fatura fechada em\b/.test(fold(line))) ?? '') || due
  const cutoff = closing.slice(5)
  const year = Number(closing.slice(0, 4))
  const result: OurocardInvoice = { due, rows: [], skipped: 0, future: 0, invalid: 0 }
  let section = 'current'
  for (const page of pages) {
    let columns: { date: number; country: number; value: number } | undefined
    for (const line of page) {
      const parts = line.parts
      const labels = parts.map(({ text }) => fold(text))
      if (
        labels[0] === 'data' &&
        labels.includes('descricao') &&
        labels.includes('pais') &&
        labels.includes('valor')
      ) {
        columns = {
          date: parts[0].x,
          country: parts[labels.indexOf('pais')].x,
          value: parts[labels.indexOf('valor')].x,
        }
        continue
      }
      if (!columns) continue
      const heading = fold(lineText(line))
      if (/^(?:parcelamentos? (?:da )?proxima fatura|total parcelado para proxima fatura)\b/.test(heading)) {
        section = 'future'
        continue
      }
      if (/^(?:subtotal|total|pagina)\b/.test(heading)) continue
      if (/^(?:pagamentos?|creditos?|estornos?)$/.test(heading)) {
        section = 'credit'
        continue
      }
      if (/^(?:compras\b|debitos diversos\b|diversos$)/.test(heading)) {
        if (section !== 'future') section = 'current'
        continue
      }
      const match = parts[0]?.text.trim().match(transactionDate)
      if (!match || Math.abs(parts[0].x - columns.date) > 8) continue
      if (section === 'future') {
        result.future++
        continue
      }
      const country = columns.country
      const rawDescription = parts
        .slice(1)
        .filter(({ x }) => x < country - 8)
        .map(({ text }) => text.trim())
        .join(' ')
        .replace(/\s+/g, ' ')
      const price = parts
        .filter(({ x }) => x >= Math.max(country + 30, columns!.value - 60))
        .map(({ text }) => text.trim())
        .join(' ')
      if (
        section === 'credit' ||
        /[-−]/.test(price) ||
        /^(?:pagamento (?:da fatura|recebido|efetuado)|estorno)\b/.test(fold(rawDescription))
      ) {
        result.skipped++
        continue
      }
      const amount = price.match(/(?:^|\s)R\$\s*([\d.]+,\d{2})(?:\s|$)/i)?.[1]
      const cents = moneyToCents(amount ?? '')
      const parcel = rawDescription.match(installment)
      const first = parcel ? Number(parcel[1]) : 1
      const count = parcel ? Number(parcel[2]) : 1
      const [, day, month, explicitYear] = match
      const purchaseYear = explicitYear ? Number(explicitYear) : year - (month + '-' + day > cutoff ? 1 : 0)
      const date = isoDate(day, month, purchaseYear)
      const description = rawDescription.replace(installment, '').replace(/\s+/g, ' ').trim()
      if (
        !date ||
        !description ||
        !(cents > 0) ||
        first < 1 ||
        count < first ||
        count > 120 ||
        (!parcel && /\bparc\.?\s+\d/i.test(rawDescription))
      ) {
        result.invalid++
        continue
      }
      result.rows.push({ date, description: description.slice(0, 120), cents, first, count })
    }
  }
  return result
}
