import { moneyToCents } from '../finance'
import type { PdfLine } from './ourocard'
import type { PicPaySource } from './picpay'

export type PicPayPdfInvoice = Omit<PicPaySource, 'name' | 'fingerprint'> & { due: string }
const principal = 'principal'
const dayMonth = /^(\d{2})\/(\d{2})(?:\/(\d{4}))?$/
const brlValue = /^([+−-]?)\s*(?:R\$\s*)?([\d.]+,\d{2})\s*([-−]?)$/
const headerText = /^data estabelecimento valor\s*\(r\$\)$/i
const fold = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .trim()
    .toLowerCase()
    .replace(/\s+/g, ' ')
const lineText = (line: PdfLine) => line.parts.map(({ text }) => text.trim()).join(' ')

function isoDate(day: number, month: number, year: number) {
  const date = new Date(Date.UTC(year, month - 1, day))
  return year >= 1900 && year <= 2190 && date.getUTCMonth() === month - 1 && date.getUTCDate() === day
    ? date.toISOString().slice(0, 10)
    : ''
}

function statementDate(text: string, label: 'vencimento' | 'fechamento') {
  const match = text.match(new RegExp(label + String.raw`\s*:\s*(\d{2})/(\d{2})/(\d{4})`, 'i'))
  return match ? isoDate(Number(match[1]), Number(match[2]), Number(match[3])) : ''
}

function transactionDate(match: RegExpMatchArray, closing: string, first: number) {
  const [, dayText, monthText, explicitYear] = match
  const day = Number(dayText)
  const month = Number(monthText)
  if (explicitYear) return isoDate(day, month, Number(explicitYear))
  if (!closing) return ''
  const year = Number(closing.slice(0, 4))
  const expectedMonth = year * 12 + Number(closing.slice(5, 7)) - first + 1
  const estimatedYear = Math.round((expectedMonth - month) / 12)
  const closest = isoDate(day, month, estimatedYear)
  return closest > closing ? isoDate(day, month, estimatedYear - 1) : closest
}

export function parsePicPayPdf(pages: PdfLine[][]): PicPayPdfInvoice | undefined {
  const cover = (pages[0] ?? []).map(lineText).join('\n')
  if (!/\bpicpay\s+(?:mastercard|visa)\b/i.test(cover)) return

  // A coluna da direita começa na segunda ocorrência do cabeçalho dentro da largura da página.
  const dateColumns = [
    ...new Set(
      pages.flat().flatMap(({ parts }) =>
        parts.flatMap(({ x, text }, index) => {
          const following = parts
            .slice(index, index + 3)
            .map((part) => part.text.trim())
            .join(' ')
          return fold(text) === 'data' && headerText.test(fold(following)) ? [Math.round(x)] : []
        }),
      ),
    ),
  ].sort((a, b) => a - b)
  if (!dateColumns.length) return
  const leftEdge = dateColumns[0]
  const rightEdge = dateColumns.find((x) => x > leftEdge + 150)
  const split = rightEdge === undefined ? Infinity : rightEdge - 4
  const due = statementDate(cover, 'vencimento')
  const closing = statementDate(cover, 'fechamento') || due
  const invoice: PicPayPdfInvoice = { due, rows: [], skipped: 0, issues: [] }
  let ending = principal
  let inTable = false
  let lineNumber = 0

  for (const page of pages) {
    for (const edge of rightEdge === undefined ? [leftEdge] : [leftEdge, rightEdge]) {
      for (const row of page) {
        const parts = row.parts.filter(({ x }) => (edge === leftEdge ? x < split : x >= split))
        if (!parts.length) continue
        const text = fold(parts.map((part) => part.text).join(' '))
        const cardHeader = text.match(/^picpay card(?:\s+final\s+(\d{4}))?$/)
        if (cardHeader) {
          ending = cardHeader[1] ?? principal
          inTable = false
          continue
        }
        if (headerText.test(text)) {
          inTable = true
          continue
        }
        if (
          /^(?:subtotal dos lancamentos|total geral dos lancamentos|total parcelado|valor consolidado das parcelas futuras)\b/.test(
            text,
          )
        ) {
          inTable = false
          continue
        }
        if (!inTable || Math.abs(parts[0].x - edge) > 7) continue
        const dateMatch = parts[0].text.trim().match(dayMonth)
        if (!dateMatch) continue
        lineNumber++

        const valueIndex = parts.findIndex(
          ({ x }, index) =>
            index > 0 &&
            x >= edge + 190 &&
            brlValue.test(
              parts
                .slice(index)
                .map(({ text }) => text.trim())
                .join(' '),
            ),
        )
        const value =
          valueIndex >= 0
            ? parts
                .slice(valueIndex)
                .map(({ text }) => text.trim())
                .join(' ')
                .match(brlValue)
            : null
        const label = parts
          .slice(1, valueIndex < 0 ? parts.length : valueIndex)
          .map(({ text }) => text.trim())
          .join(' ')
          .replace(/\s+/g, ' ')
          .trim()
        if (
          value?.[1].match(/[-−]/) ||
          value?.[3] ||
          /^(?:pagamento\s+(?:(?:da\s+)?fatura|recebido|efetuado|debito)|estorno|credito recebido)\b/.test(
            fold(label),
          )
        ) {
          invoice.skipped++
          continue
        }
        // A exportação em PDF junta a indicação 02/05 ao fim do nome do estabelecimento.
        const parcel = label.match(/(\d{2})\s*\/\s*(\d{2})$/)
        const first = parcel ? Number(parcel[1]) : 1
        const count = parcel ? Number(parcel[2]) : 1
        const date = transactionDate(dateMatch, closing, first)
        const description = (parcel ? label.slice(0, parcel.index) : label).trim()
        const cents = moneyToCents(value?.[2] ?? '')
        if (!date || !description || !(cents > 0) || first < 1 || first > count) {
          invoice.issues.push({
            line: lineNumber,
            reason: 'Confira a data, o valor em reais e a indicação da parcela.',
          })
          continue
        }
        invoice.rows.push({
          description: description.slice(0, 120),
          date,
          cents,
          first,
          count,
          cardEnding: ending,
          bankCategory: '',
          line: lineNumber,
        })
      }
    }
  }
  return invoice
}
