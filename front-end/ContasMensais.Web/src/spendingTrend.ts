import type { Summary } from './finance'

export type Trend = { categoryId: string | null; averageCents: number; percent: number; diffCents: number }

export function spendingTrends(summary: Pick<Summary, 'byCategory' | 'spendingAverage'>): Trend[] {
  const average = summary.spendingAverage
  if (!average?.months) return []
  return average.categories
    .filter((row) => row.averageCents > 0)
    .map((row) => {
      const amount = summary.byCategory.find((c) => c.categoryId === row.categoryId)?.amountCents ?? 0
      const diffCents = amount - row.averageCents
      return { ...row, diffCents, percent: Math.round((diffCents * 100) / row.averageCents) }
    })
}

/** O maior aumento em reais que também seja relevante em proporção. */
export function mainIncrease(trends: Trend[]): Trend | undefined {
  return trends
    .filter((t) => t.categoryId && t.percent >= 10 && t.diffCents >= 1000)
    .sort((a, b) => b.diffCents - a.diffCents)[0]
}

export const averagePeriod = (months: number) =>
  months === 1 ? 'do mês anterior' : 'dos últimos ' + months + ' meses'
