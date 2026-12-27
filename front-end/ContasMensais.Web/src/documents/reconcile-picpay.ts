export type PurchaseMatch = {
  description: string
  purchaseDate: string
  amountCents: number
  installment: number
  installmentCount: number
}

export type ImportedPurchase = PurchaseMatch & { id: number; cardId: string }
export type RecordedPurchase = PurchaseMatch & {
  id: string
  cardId: string
  dueDate: string
  reversedDate: string | null
}
export type Reconciliation = {
  id: number
  status: 'new' | 'registered' | 'review'
  candidates: RecordedPurchase[]
}

// O CSV acrescenta a localidade depois de um ponto precedido de espaços.
// O PDF mostra somente o nome do estabelecimento.
function merchant(purchase: PurchaseMatch) {
  const name = purchase.description.split(/\s+\.(?=\p{L})/u, 1)[0].trim()
  return name
    .normalize('NFD')
    .replace(/\p{Diacritic}/gu, '')
    .toLowerCase()
    .replace(/[^a-z0-9]/g, '')
}

function sameNumber(a: PurchaseMatch, b: PurchaseMatch) {
  return (
    a.amountCents === b.amountCents &&
    a.installment === b.installment &&
    a.installmentCount === b.installmentCount
  )
}

export function reconcilePicPay(
  incoming: ImportedPurchase[],
  recorded: RecordedPurchase[],
): Reconciliation[] {
  const active = recorded.filter((purchase) => !purchase.reversedDate)
  const possible = incoming.map((row) => {
    const name = merchant(row)
    const sameMerchant = (existing: RecordedPurchase) => {
      const other = merchant(existing)
      if (!name || !other) return false
      // O CSV pode colar PARC ao nome em compras parceladas.
      return (
        name === other ||
        (row.installmentCount > 1 &&
          existing.installmentCount > 1 &&
          (name + 'parc' === other || other + 'parc' === name))
      )
    }
    const candidates = active.filter(
      (existing) =>
        existing.cardId === row.cardId &&
        existing.purchaseDate === row.purchaseDate &&
        (sameNumber(row, existing) || (sameMerchant(existing) && row.installment === existing.installment)),
    )
    const exact = candidates.filter((existing) => sameNumber(row, existing) && sameMerchant(existing))
    return { row, candidates, exact }
  })
  const claims = new Map<string, number>()
  for (const { exact } of possible) {
    for (const candidate of exact) claims.set(candidate.id, (claims.get(candidate.id) ?? 0) + 1)
  }
  return possible.map(({ row, candidates, exact }) => {
    if (exact.length === 1 && claims.get(exact[0].id) === 1) {
      return { id: row.id, status: 'registered', candidates: exact }
    }
    return { id: row.id, status: candidates.length ? 'review' : 'new', candidates }
  })
}
