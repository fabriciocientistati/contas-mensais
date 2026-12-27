import { useEffect, useRef, useState } from 'react'
import { brl, dateLabel } from '../finance'
import type { ImportedPurchase, PurchaseMatch, Reconciliation } from './reconcile-picpay'

export type Decision = 'import' | 'skip'
export type ReviewPurchase = ImportedPurchase & { cardName: string }
const tabs = [
  ['new', 'Novas'],
  ['registered', 'Já registradas'],
  ['review', 'Precisam de revisão'],
] as const

function Purchase({ label, purchase }: { label: string; purchase: PurchaseMatch }) {
  return (
    <div className="reconcile-purchase">
      <span className="muted">{label}</span>
      <strong>{purchase.description}</strong>
      <div>
        {brl(purchase.amountCents)} · {dateLabel(purchase.purchaseDate)}
      </div>
      <span>
        {purchase.installmentCount === 1
          ? 'À vista'
          : 'Parcela ' + purchase.installment + '/' + purchase.installmentCount}
      </span>
    </div>
  )
}

export default function PicPayReconciliation({
  purchases,
  matches,
  decisions,
  decide,
  back,
  confirm,
  busy,
}: {
  purchases: ReviewPurchase[]
  matches: Reconciliation[]
  decisions: Record<number, Decision>
  decide: (id: number, decision: Decision) => void
  back: () => void
  confirm: () => void
  busy: boolean
}) {
  const [filter, setFilter] = useState<(typeof tabs)[number][0]>(() =>
    matches.some((item) => item.status === 'review')
      ? 'review'
      : matches.some((item) => item.status === 'new')
        ? 'new'
        : 'registered',
  )
  const [page, setPage] = useState(0)
  const heading = useRef<HTMLHeadingElement>(null)
  useEffect(() => {
    heading.current?.focus()
  }, [])
  const rows = matches.filter((item) => item.status === filter)
  const pageSize = 10
  const pages = Math.max(1, Math.ceil(rows.length / pageSize))
  const remaining = matches.filter((item) => item.status === 'review' && !decisions[item.id]).length
  const importing = matches.filter(
    (item) => item.status === 'new' || (item.status === 'review' && decisions[item.id] === 'import'),
  ).length
  const count = (status: Reconciliation['status']) => matches.filter((item) => item.status === status).length
  return (
    <section className="document-stack">
      <h3 tabIndex={-1} ref={heading}>
        Conferência de duplicidades
      </h3>
      <p className="muted">
        As compras já registradas ficam fora da importação. Compare os casos em revisão antes de decidir.
      </p>
      <div className="reconcile-tabs" role="group" aria-label="Resultado da comparação">
        {tabs.map(([key, title]) => (
          <button
            type="button"
            className={'btn small' + (filter === key ? ' primary' : '')}
            key={key}
            aria-pressed={filter === key}
            disabled={busy}
            onClick={() => {
              setFilter(key)
              setPage(0)
            }}
          >
            {title} ({count(key)})
          </button>
        ))}
      </div>
      {!rows.length && <p className="muted">Nenhuma compra neste grupo.</p>}
      {rows.slice(page * pageSize, (page + 1) * pageSize).map((match) => {
        const file = purchases.find((row) => row.id === match.id)!
        return (
          <article className="document-row" key={match.id}>
            <small>{file.cardName}</small>
            {match.status === 'review' ? (
              <>
                <div className="document-grid">
                  <Purchase label="Na fatura importada" purchase={file} />
                  <div className="reconcile-candidates">
                    {match.candidates.map((candidate) => (
                      <Purchase key={candidate.id} label="Já no cartão" purchase={candidate} />
                    ))}
                  </div>
                </div>
                <label className="field">
                  Decisão para {file.description}
                  <select
                    value={decisions[match.id] ?? ''}
                    disabled={busy}
                    onChange={(event) => {
                      const value = event.target.value
                      if (value === 'import' || value === 'skip') decide(match.id, value)
                    }}
                  >
                    <option value="" disabled>
                      Selecione
                    </option>
                    <option value="skip">Não importar esta compra</option>
                    <option value="import">Importar como compra distinta</option>
                  </select>
                </label>
              </>
            ) : (
              <Purchase
                label={match.status === 'new' ? 'Na fatura importada' : 'Já no cartão'}
                purchase={file}
              />
            )}
          </article>
        )
      })}
      {pages > 1 && (
        <nav className="document-pages" aria-label="Páginas da comparação">
          <button
            type="button"
            className="btn small"
            disabled={busy || page === 0}
            onClick={() => setPage(page - 1)}
          >
            Anterior
          </button>
          <span>
            Página {page + 1} de {pages}
          </span>
          <button
            type="button"
            className="btn small"
            disabled={busy || page + 1 === pages}
            onClick={() => setPage(page + 1)}
          >
            Próxima
          </button>
        </nav>
      )}
      <p className="muted" aria-live="polite">
        {remaining
          ? `${remaining} compra(s) aguardando decisão.`
          : importing
            ? `${importing} compra(s) prontas para registrar.`
            : 'Nenhuma compra selecionada para registrar.'}
      </p>
      <div className="modal-footer">
        <button type="button" className="btn" onClick={back} disabled={busy}>
          Voltar à fatura
        </button>
        <button
          type="button"
          className="btn primary"
          disabled={busy || !!remaining || !importing}
          onClick={confirm}
        >
          Registrar {importing === 1 ? '1 compra' : importing + ' compras'}
        </button>
      </div>
    </section>
  )
}
