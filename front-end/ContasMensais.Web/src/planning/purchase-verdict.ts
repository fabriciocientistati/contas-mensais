import { brl, dateLabel, isSaved, months, type Wallet } from '../finance'

export type PurchaseResult = {
  firstDate: string
  lastDate: string
  installmentCents: number
  /** Limite livre antes da compra. Nulo fora do cartão. */
  availableCents: number | null
  months: {
    year: number
    month: number
    installmentCents: number
    lowestBeforeCents: number
    lowestCents: number
    lowestDate: string
    hasIncome: boolean
    /** A partir da primeira parcela. Nulo nos meses que a compra não alcança. */
    effect: {
      date: string
      cents: number
      beforeCents: number
      shortDate: string | null
      worsens: boolean
    } | null
  }[]
  budgets: { year: number; month: number; limitCents: number; spentCents: number; afterCents: number }[]
}
export type Verdict = { tone: 'ok' | 'warn' | 'bad'; title: string; reasons: string[] }

/** Dinheiro guardado: reserva, investimentos e as contas que acompanham uma meta. */
export function reserveTotal(wallets: Wallet[], goals: { walletId?: string | null }[]) {
  return wallets
    .filter((w) => isSaved(w) || goals.some((g) => g.walletId === w.id))
    .reduce((total, w) => total + Math.max(0, w.balanceCents), 0)
}

/** Resume a simulação em uma resposta. Os motivos mais graves vêm primeiro. */
export function purchaseVerdict(
  result: PurchaseResult,
  amountCents: number,
  category = 'categoria',
  reserveCents = 0,
): Verdict {
  const reasons: string[] = []
  const cardShort = result.availableCents !== null && amountCents > result.availableCents
  if (cardShort) reasons.push('O cartão tem ' + brl(Math.max(0, result.availableCents!)) + ' de limite livre.')

  // Só é efeito da compra se o mês estava positivo sem ela, ou se a falta aumenta.
  const name = (m: { month: number }) => months[m.month - 1].toLowerCase()
  const short = result.months.find((m) => m.lowestBeforeCents < 0)
  const worse = result.months.find((m) => m.effect?.worsens)
  const caused = result.months.find((m) => m.effect?.shortDate)
  if (worse) reasons.push('Mesmo sem a compra, já falta saldo em ' + name(worse) + '. A compra aumenta a falta.')
  else if (short) reasons.push('Mesmo sem a compra, já falta saldo em ' + name(short) + '.')
  if (caused) reasons.push('O saldo ficaria negativo em ' + dateLabel(caused.effect!.shortDate!) + '.')

  const over = result.budgets.filter((b) => b.afterCents > b.limitCents)
  if (over.length)
    reasons.push(
      'Passa do limite de ' +
        category +
        ' em ' +
        name(over[0]) +
        ' por ' +
        brl(over[0].afterCents - over[0].limitCents) +
        (over.length > 1 ? ', e em mais ' + (over.length - 1) + (over.length > 2 ? ' meses' : ' mês') : '') +
        '.',
    )

  if (cardShort) return { tone: 'bad', title: 'Não cabe no limite do cartão', reasons }
  if (caused || worse) return { tone: 'bad', title: 'Vai faltar saldo', reasons }
  // Meses que a compra não alcança não dizem nada sobre ela.
  const affected = result.months.flatMap((m) => m.effect ?? [])
  const lowest = affected.length
    ? affected.reduce((x, y) => (y.cents < x.cents ? y : x))
    : { date: result.firstDate, cents: 0, beforeCents: 0 }
  // O saldo previsto soma todas as contas. Abaixo do valor guardado, a reserva teria que cobrir.
  const usesReserve = affected.length > 0 && lowest.cents < reserveCents
  if (usesReserve) {
    const already = reserveCents - lowest.beforeCents
    reasons.unshift(
      (already > 0
        ? 'Sem a compra, as contas já usariam ' + brl(already) + ' da reserva. Com ela, seriam '
        : 'Usaria ') +
        brl(reserveCents - lowest.cents) +
        (already > 0 ? '' : ' da sua reserva') +
        ' em ' +
        dateLabel(lowest.date) +
        '.',
    )
    return {
      tone: 'warn',
      title: over.length ? 'Usaria a reserva e passa do orçamento' : 'Cabe, mas usaria sua reserva',
      reasons,
    }
  }
  if (reserveCents > 0 && lowest.cents >= reserveCents)
    reasons.push(
      'Sem mexer na reserva, ainda sobrariam ' +
        brl(lowest.cents - reserveCents) +
        ' em ' +
        dateLabel(lowest.date) +
        '.',
    )
  else reasons.push(
    'Com a compra, o menor saldo seria de ' + brl(lowest.cents) + ' em ' + dateLabel(lowest.date) + '.',
  )
  if (over.length) return { tone: 'warn', title: 'Cabe no saldo, mas passa do orçamento', reasons }
  return short
    ? { tone: 'warn', title: 'A compra cabe, mas atenção a ' + name(short), reasons }
    : { tone: 'ok', title: 'Cabe no saldo previsto', reasons }
}
