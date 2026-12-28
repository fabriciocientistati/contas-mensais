import { brl, dateLabel, type Category } from '../finance'
import { CategoryIcon } from '../components/CategoryIcon'
import { dueBadge, type AgendaPayment } from './inbox'

export function DueRow({
  payment,
  categories,
  today,
  readOnly,
  open,
  busy,
}: {
  payment: AgendaPayment
  categories: Category[]
  today: string
  readOnly: boolean
  open: (quick?: boolean) => void
  busy?: boolean
}) {
  const { entry, invoice, dueDate, amountCents } = payment
  const description = invoice ? 'Fatura · ' + payment.description : payment.description
  const cat = categories.find((c) => c.id === entry?.categoryId)
  const { tone, text } = dueBadge(dueDate, today)
  const action = invoice ? 'Ver fatura' : readOnly ? 'Ver' : 'Pagar'
  return (
    <div className="due-row">
      <button className="due-info" disabled={busy} onClick={() => open()} title={description}>
        <CategoryIcon category={cat} card={invoice} />
        <span>
          <strong>{description}</strong>
          <small>
            {invoice ? dateLabel(dueDate) : (cat?.name ?? 'Sem categoria')}
            {entry?.installmentCount ? ' · ' + entry.installment + '/' + entry.installmentCount : ''}
          </small>
        </span>
      </button>
      <time dateTime={dueDate} title={'Vencimento em ' + dateLabel(dueDate)} className={'tag ' + tone}>
        {text}
      </time>
      <strong>{brl(amountCents)}</strong>
      <button
        className="btn small"
        disabled={busy}
        aria-label={action + ' · ' + payment.description + ' · ' + dateLabel(dueDate)}
        onClick={() => open(!readOnly)}
      >
        {invoice ? 'Fatura' : action}
      </button>
    </div>
  )
}
