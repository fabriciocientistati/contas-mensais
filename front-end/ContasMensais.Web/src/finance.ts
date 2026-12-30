import axios from 'axios'

export type Wallet = {
  id: string
  name: string
  kind: 'banco' | 'carteira' | 'reserva' | 'investimento'
  openingDate: string
  openingCents: number
  balanceCents: number
  version: number
}
export type Category = { id: string; name: string; color: string; version: number }
export type Nature = 'receita' | 'despesa'
export type Entry = {
  id: string
  kind: Nature
  description: string
  amountCents: number
  dueDate: string
  categoryId: string | null
  walletId: string | null
  seriesId: string | null
  installment: number | null
  installmentCount: number | null
  contractCents: number | null
  seriesKind: 'recorrente' | 'parcelada' | null
  cancelled: boolean
  version: number
  paidDate: string | null
  paidWalletId: string | null
  cardId: string | null
  purchaseId: string | null
  competence: string | null
  remainingCents?: number
}
export type Forecast = {
  from: string
  openingCents: number
  lowestCents: number
  lowestDate: string
  negativeDate: string | null
  lateIncomeCents: number
  lateExpenseCents: number
  days: { date: string; incomeCents: number; expenseCents: number; balanceCents: number }[]
}
export type Summary = {
  forecast?: Forecast | null
  spendingAverage?: { months: number; categories: { categoryId: string | null; averageCents: number }[] }
  today: string
  balanceCents: number
  projectedCents: number
  receivedCents: number
  paidCents: number
  receivableCents: number
  payableCents: number
  overdueCents: number
  overdueCount: number
  wallets: Wallet[]
  mainWalletId?: string | null
  categories: Category[]
  byCategory: { categoryId: string | null; amountCents: number }[]
  annual: { month: number; incomeCents: number; expenseCents: number }[]
  overdue: Entry[]
  upcoming: Entry[]
  future: { year: number; month: number; amountCents: number }[]
}
/** Reserva e investimento guardam dinheiro. As demais pagam as contas do mês. */
export const isSaved = (wallet: Wallet) => wallet.kind === 'reserva' || wallet.kind === 'investimento'
export const mainWallet = (s: Summary) => s.wallets.find((w) => w.id === s.mainWalletId)
/** Conta sugerida em novos lançamentos. Prefere a principal e evita o dinheiro guardado. */
export const defaultWallet = (s: Summary) => mainWallet(s) ?? s.wallets.find((w) => !isSaved(w)) ?? s.wallets[0]
export type ViewProps = {
  summary: Summary
  year: number
  month: number
  refresh: () => void
  readOnly: boolean
}
export type Budget = { categoryId: string; limitCents: number; spentCents: number; version: number }
export type Profile = {
  id: string
  nome: string
  email: string
  expiresAt: string
  csrfToken: string
  podeGerenciarUsuarios: boolean
  podeAcessarFinanceiro: boolean
  podeAcessarLegado: boolean
  timeZone: string
}
export type Space = {
  isHousehold: boolean
  ownerId: string
  nome: string
  role: 'proprietario' | 'leitor' | 'editor'
}

const currency = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })
export const brl = (cents: number) => currency.format(cents / 100)
export const moneyText = (cents: number) => (cents / 100).toFixed(2).replace('.', ',')
export function moneyToCents(value: string): number {
  const raw = value
    .trim()
    .replace(/^R\$\s*/i, '')
    .replace(/\s/g, '')
  if (!/^[+-]?(?:\d+|\d{1,3}(?:\.\d{3})+)(?:,\d{1,2})?$/.test(raw) && !/^[+-]?\d+\.\d{1,2}$/.test(raw))
    return NaN
  const normalized = /^[+-]?\d+\.\d{1,2}$/.test(raw) ? raw : raw.replace(/\./g, '').replace(',', '.')
  const [integer, decimals = ''] = normalized.replace(/^[+-]/, '').split('.')
  const result = Number(integer + decimals.padEnd(2, '0'))
  return Number.isSafeInteger(result) ? (normalized.startsWith('-') ? -result : result) : NaN
}
export function isoToday(timeZone = 'America/Cuiaba') {
  return new Intl.DateTimeFormat('sv-SE', {
    timeZone,
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
  }).format(new Date())
}
export const months = [
  'Janeiro',
  'Fevereiro',
  'Março',
  'Abril',
  'Maio',
  'Junho',
  'Julho',
  'Agosto',
  'Setembro',
  'Outubro',
  'Novembro',
  'Dezembro',
]
export const shortMonth = (m: number) => months[m - 1].slice(0, 3)
export const pad = (n: number) => String(n).padStart(2, '0')
export const dateLabel = (iso: string) => iso.slice(0, 10).split('-').reverse().join('/')
export const ym = (year: number, month: number) => year + '-' + pad(month)
/** A próxima vez que esse dia acontece, a partir da data informada. */
export function nextOccurrence(from: string, day: number): string {
  const [year, month] = from.split('-').map(Number)
  const at = (offset: number) => {
    const first = new Date(Date.UTC(year, month - 1 + offset, 1))
    const last = new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth() + 1, 0)).getUTCDate()
    return ym(first.getUTCFullYear(), first.getUTCMonth() + 1) + '-' + pad(Math.min(day, last))
  }
  return at(0) >= from ? at(0) : at(1)
}
const plain = (text: string) =>
  text
    .normalize('NFD')
    .replace(/\p{M}/gu, '')
    .toLowerCase()
/** Usa a categoria citada no nome da receita. Sem correspondência, fica sem categoria. */
export function incomeCategory(description: string, categories: Category[]): Category | undefined {
  const words = ' ' + plain(description).replace(/[^\p{L}\d]+/gu, ' ').trim() + ' '
  const named = categories.find((c) => words.includes(' ' + plain(c.name).trim() + ' '))
  if (named) return named
  return / (salarios?|13|13o|decimo terceiro|adiantamento|ferias|proventos?) /.test(words)
    ? categories.find((c) => /^salarios?$/.test(plain(c.name).trim()))
    : undefined
}
export function statusLabel(item: Entry, today: string) {
  if (item.cancelled) return 'Cancelada'
  if (item.paidDate) return item.kind === 'despesa' ? 'Paga' : 'Recebida'
  return item.dueDate < today ? 'Vencida' : item.dueDate === today ? 'Hoje' : 'Em aberto'
}
export function errorMessage(error: unknown): string {
  if (axios.isAxiosError(error)) {
    const status = error.response?.status
    if (!status) return 'Sem resposta do servidor. Verifique a conexão e tente novamente.'
    if (status === 401) return 'Sessão inválida ou dados de acesso incorretos.'
    if (status === 403) return 'Acesso não permitido para este perfil.'
    if (status === 429) return 'Muitas tentativas. Aguarde um pouco antes de tentar novamente.'
    if (status >= 500) return 'Não foi possível concluir a operação no servidor.'
    const data = error.response?.data
    const message =
      data?.detail ||
      data?.message ||
      data?.mensagem ||
      (data?.errors && Object.values(data.errors).flat()[0]) ||
      (typeof data === 'string' ? data : '')
    if (typeof message === 'string' && message.length > 0 && message.length < 300 && !message.includes('<'))
      return message
    if (status === 409) return 'O registro mudou em outra sessão. Atualize os dados antes de continuar.'
  }
  return 'Não foi possível concluir. Confira os dados e tente novamente.'
}
