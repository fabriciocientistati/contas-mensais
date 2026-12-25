import { brl, dateLabel, type Category, type Entry } from '../finance'
import { CategoryIcon } from '../components/CategoryIcon'
import { dueBadge } from './inbox'

export function DueRow({
  entry,
  categories,
  today,
  readOnly,
  inspect,
  busy,
}: {
  entry: Entry
  categories: Category[]
  today: string
  readOnly: boolean
  inspect: (entry: Entry, quick?: boolean) => void
  busy?: boolean
}) {
  const cat = categories.find((c) => c.id === entry.categoryId)
  const { tone, text } = dueBadge(entry.dueDate, today)
  const action = entry.cardId ? 'Fatura' : readOnly ? 'Ver' : 'Pagar'
  return (
    <div className="due-row">
      <button className="due-info" disabled={busy} onClick={() => inspect(entry)} title={entry.description}>
        <CategoryIcon category={cat} card={!!entry.cardId} />
        <span>
          <strong>{entry.description}</strong>
          <small>
            {cat?.name ?? 'Sem categoria'}
            {entry.installmentCount ? ' · ' + entry.installment + '/' + entry.installmentCount : ''}
          </small>
        </span>
      </button>
      <time
        dateTime={entry.dueDate}
        title={'Vencimento em ' + dateLabel(entry.dueDate)}
        className={'tag ' + tone}
      >
        {text}
      </time>
      <strong>{brl(entry.amountCents)}</strong>
      <button
        className="btn small"
        disabled={busy}
        aria-label={action + ' · ' + entry.description + ' · ' + dateLabel(entry.dueDate)}
        onClick={() => inspect(entry, !!entry.cardId || !readOnly)}
      >
        {action}
      </button>
    </div>
  )
}
