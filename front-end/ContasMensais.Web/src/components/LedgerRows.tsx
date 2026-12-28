import { useEffect, useState } from 'react'
import { ChevronRight, CreditCard } from 'lucide-react'
import { brl, dateLabel, errorMessage, statusLabel, type Entry, type Summary } from '../finance'
import { merchantDisplay } from '../merchantDisplay'
import api from '../services/api'
import { Loading } from '../ui'
import { CategoryIcon } from './CategoryIcon'

export type LedgerRow = {
  id: string
  dueDate: string
  amountCents: number
} & (
  | { invoice: false; entry: Entry }
  | { invoice: true; cardName: string; count: number; open: number; paid: number }
)
type Invoice = Extract<LedgerRow, { invoice: true }>
type RowProps = {
  summary: Summary
  inspect: (entry: Entry, quick?: boolean) => void
  readOnly: boolean
}

function Status({ label }: { label: string }) {
  if (label === 'Em aberto' || !label) return null
  const tone =
    label === 'Hoje'
      ? 'amber'
      : label === 'Vencida'
        ? 'red'
        : ['Paga', 'Recebida'].includes(label)
          ? 'green'
          : ''
  return <span className={'tag ' + tone}>{label}</span>
}

export function LedgerEntry({
  entry,
  summary,
  inspect,
  readOnly,
  insideInvoice = false,
}: RowProps & {
  entry: Entry
  insideInvoice?: boolean
}) {
  const category = summary.categories.find((c) => c.id === entry.categoryId)
  const wallet = summary.wallets.find((w) => w.id === (entry.paidWalletId ?? entry.walletId))
  const income = entry.kind === 'receita'
  const name = merchantDisplay(entry.description)
  const quick = !entry.paidDate && !entry.cancelled && !readOnly && !entry.cardId
  const meta = [
    category?.name,
    wallet?.name && wallet.name.toLocaleLowerCase('pt-BR') !== 'carteira' ? wallet.name : '',
    (entry.installmentCount ?? 0) > 1
      ? entry.installment + '/' + entry.installmentCount
      : entry.seriesKind === 'recorrente'
        ? 'Recorrente'
        : '',
  ]
    .filter(Boolean)
    .join(' · ')
  return (
    <div className={'compact-ledger-row' + (entry.cancelled ? ' cancelled' : '')}>
      <div className="compact-ledger-info">
        <button className="due-info" onClick={() => inspect(entry)}>
          <CategoryIcon category={category} income={income} card={!!entry.cardId} />
          <span>
            <strong>{name}</strong>
            {meta && <small>{meta}</small>}
          </span>
        </button>
        <div className="compact-ledger-meta">
          {!insideInvoice && <time dateTime={entry.dueDate}>{dateLabel(entry.dueDate)}</time>}
          {(!insideInvoice || entry.paidDate || entry.cancelled) && (
            <Status label={statusLabel(entry, summary.today)} />
          )}
          <strong className={'compact-ledger-amount' + (income ? ' positive' : '')}>
            {income ? '+ ' : '− '}
            {brl(entry.amountCents)}
          </strong>
        </div>
      </div>
      {quick ? (
        <button className="btn small" onClick={() => inspect(entry, true)}>
          {income ? 'Receber' : 'Pagar'}
        </button>
      ) : (
        <button className="icon-btn" aria-label={'Detalhes de ' + name} onClick={() => inspect(entry)}>
          <ChevronRight />
        </button>
      )}
    </div>
  )
}

export function LedgerInvoice({
  invoice,
  filters,
  offline,
  ...props
}: RowProps & {
  invoice: Invoice
  filters: Record<string, string>
  offline: boolean
}) {
  const [expanded, setExpanded] = useState(false)
  const partial = !!(
    filters.q ||
    filters.status ||
    filters.paymentMode ||
    filters.categoryId ||
    filters.walletId
  )
  const status = invoice.open
    ? invoice.dueDate < props.summary.today
      ? 'Vencida'
      : invoice.dueDate === props.summary.today
        ? 'Hoje'
        : ''
    : invoice.paid
      ? 'Paga'
      : 'Cancelada'

  return (
    <details
      className="ledger-invoice"
      open={expanded}
      onToggle={(event) => setExpanded(event.currentTarget.open)}
    >
      <summary className="compact-ledger-row">
        <div className="compact-ledger-info">
          <div className="due-info">
            <span className="category-icon">
              <CreditCard size={19} />
            </span>
            <span>
              <strong>Fatura · {invoice.cardName}</strong>
              <small>
                {invoice.count} {invoice.count === 1 ? 'compra' : 'compras'}
                {partial && (invoice.count === 1 ? ' encontrada' : ' encontradas')}
              </small>
            </span>
          </div>
          <div className="compact-ledger-meta">
            <time dateTime={invoice.dueDate}>{dateLabel(invoice.dueDate)}</time>
            {!partial && <Status label={status} />}
            <span className="compact-ledger-amount">
              {partial && <small>Subtotal filtrado</small>}
              <strong>{brl(invoice.amountCents)}</strong>
            </span>
          </div>
        </div>
        <ChevronRight className="ledger-invoice-chevron" aria-hidden="true" />
      </summary>
      {expanded && <InvoiceEntries invoice={invoice} filters={filters} offline={offline} {...props} />}
    </details>
  )
}

function InvoiceEntries({
  invoice,
  filters,
  offline,
  ...props
}: RowProps & {
  invoice: Invoice
  filters: Record<string, string>
  offline: boolean
}) {
  const [items, setItems] = useState<Entry[]>()
  const [error, setError] = useState('')
  const [page, setPage] = useState(1)
  const [total, setTotal] = useState(invoice.count)
  const [retry, setRetry] = useState(0)
  const pageSize = 20

  useEffect(() => {
    if (offline) return
    const controller = new AbortController()
    api
      .get<{ items: Entry[]; total: number }>('/lancamentos', {
        signal: controller.signal,
        params: { ...filters, cardId: invoice.id, dueDate: invoice.dueDate, page, pageSize },
      })
      .then(({ data }) => {
        if (controller.signal.aborted) return
        setItems(data.items)
        setTotal(data.total)
      })
      .catch((reason: unknown) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [filters, invoice.id, invoice.dueDate, page, retry, offline, props.summary])

  function turn(next: number) {
    setError('')
    setItems(undefined)
    setPage(next)
  }
  return (
    <div className="ledger-invoice-entries">
      {offline ? (
        <p className="muted">Conecte-se para consultar as compras.</p>
      ) : error ? (
        <p role="alert">
          {error}{' '}
          <button
            className="link"
            onClick={() => {
              setError('')
              setRetry(retry + 1)
            }}
          >
            Tentar novamente
          </button>
        </p>
      ) : !items ? (
        <Loading />
      ) : (
        <>
          {items.map((entry) => (
            <LedgerEntry key={entry.id} entry={entry} insideInvoice {...props} />
          ))}
          {!items.length && <p className="muted">Nenhuma compra nesta página.</p>}
          {total > pageSize && (
            <nav className="ledger-invoice-pagination" aria-label={'Compras de ' + invoice.cardName}>
              <button className="btn small" disabled={page === 1} onClick={() => turn(page - 1)}>
                Anterior
              </button>
              <span>
                {page} de {Math.ceil(total / pageSize)}
              </span>
              <button
                className="btn small"
                disabled={page * pageSize >= total}
                onClick={() => turn(page + 1)}
              >
                Próxima
              </button>
            </nav>
          )}
        </>
      )}
    </div>
  )
}
