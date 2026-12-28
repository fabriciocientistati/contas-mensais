import { brl, type Wallet } from '../finance'

export type Goal = {
  id: string
  name: string
  kind: 'reserva' | 'divida'
  targetCents: number
  /** Último progresso informado. Com uma conta ligada, vale o saldo dela. */
  currentCents: number
  version: number
  dueDate: string | null
  walletId?: string | null
}

export function goalProgress(goal: Goal, wallets: Wallet[]) {
  const wallet = goal.walletId ? wallets.find((w) => w.id === goal.walletId) : undefined
  return { wallet, currentCents: wallet ? Math.max(0, wallet.balanceCents) : goal.currentCents }
}

/** Quanto falta por mês até o prazo, contando o mês atual quando a meta vence nele. */
export function goalPace(goal: Goal, currentCents: number, today: string): string {
  const missing = goal.targetCents - currentCents
  if (missing <= 0 || !goal.dueDate) return ''
  if (goal.dueDate < today) return 'O prazo terminou. Ajuste a data para refazer a conta.'
  const month = (iso: string) => Number(iso.slice(0, 4)) * 12 + Number(iso.slice(5, 7))
  const left = Math.max(1, month(goal.dueDate) - month(today))
  const verb = goal.kind === 'reserva' ? 'Guarde ' : 'Pague '
  return left === 1
    ? verb + brl(missing) + ' até o prazo.'
    : verb + brl(Math.ceil(missing / left)) + ' por mês, durante ' + left + ' meses.'
}
