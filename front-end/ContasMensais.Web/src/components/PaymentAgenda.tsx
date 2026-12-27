import { useEffect, useState } from 'react'
import { ChevronRight, Copy, CreditCard, Receipt } from 'lucide-react'
import { brl, dateLabel, errorMessage, months, type Entry, type Summary } from '../finance'
import api from '../services/api'
import { Loading } from '../ui'
import { notify } from '../utils/notify'
import './payment-agenda.css'

type Row = {
  id: string
  invoice: boolean
  description: string
  dueDate: string
  amountCents: number
  entry: Entry | null
  boleto: boolean
  pix: boolean
}
type Bucket = { count: number; amountCents: number; rows: Row[] }
const groups = [
  ['overdue', 'Vencidas'],
  ['dueToday', 'Hoje'],
  ['nextWeek', 'Próximos 7 dias'],
  ['selectedMonth', 'Mês selecionado'],
] as const
type Group = (typeof groups)[number][0]
type Agenda = Record<Group, Bucket> & { pageSize: number }
type PaymentType = 'todos' | 'avulsas' | 'faturas'

export default function PaymentAgenda({
  summary,
  year,
  month,
  readOnly,
  offline,
  inspect,
  viewInvoice,
  openAgenda,
}: {
  summary: Summary
  year: number
  month: number
  readOnly: boolean
  offline: boolean
  inspect: (entry: Entry, quick?: boolean) => void
  viewInvoice: (id: string, dueDate: string) => void
  openAgenda: () => void
}) {
  const [result, setResult] = useState<{ key: string; data: Agenda }>()
  const [selected, setSelected] = useState<Group>()
  const [paymentType, setPaymentType] = useState<PaymentType>('todos')
  const [page, setPage] = useState(1)
  const [loadError, setLoadError] = useState('')
  const [retry, setRetry] = useState(0)
  const [copying, setCopying] = useState(false)
  const [manual, setManual] = useState<{ id: string; code: string; label: string }>()
  const key = [year, month, paymentType, page].join('/')
  const data = result?.key === key ? result.data : undefined
  useEffect(() => {
    if (offline) return
    const controller = new AbortController()
    api
      .get<Agenda>('/financeiro/agenda-pagamentos', {
        params: { ano: year, mes: month, tipo: paymentType, pagina: page },
        signal: controller.signal,
      })
      .then(({ data }) => {
        if (!controller.signal.aborted) {
          const count = selected ? data[selected].count : 0
          const lastPage = Math.max(1, Math.ceil(count / data.pageSize))
          if (page > lastPage) setPage(lastPage)
          else setResult({ key, data })
          setLoadError('')
        }
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setLoadError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [summary, offline, retry, key, year, month, paymentType, page, selected])

  async function copy(row: Row, type: 'pix' | 'boleto') {
    setCopying(true)
    setManual(undefined)
    const label = type === 'pix' ? 'Código Pix' : 'Linha digitável do boleto'
    try {
      const { data } = await api.get<Partial<Record<'pix' | 'boleto', string>>>(
        '/lancamentos/' + row.id + '/codigos-pagamento',
      )
      const code = data[type]
      if (!code) {
        notify('Código indisponível. Confira os dados da conta.', 'error')
        setRetry((value) => value + 1)
        return
      }
      try {
        await navigator.clipboard.writeText(code)
        notify(type === 'pix' ? 'Pix copiado.' : 'Linha digitável copiada.')
      } catch {
        setManual({ id: row.id, code, label })
      }
    } catch (reason) {
      notify(errorMessage(reason), 'error')
    } finally {
      setCopying(false)
    }
  }
  const active =
    selected ??
    (data?.dueToday.count
      ? 'dueToday'
      : data?.overdue.count
        ? 'overdue'
        : data?.nextWeek.count
          ? 'nextWeek'
          : 'selectedMonth')
  const bucket = data?.[active]
  const totalPages = Math.max(1, Math.ceil((bucket?.count ?? 0) / (data?.pageSize ?? 5)))
  return (
    <section className="panel payment-agenda-panel">
      <div className="panel-head">
        <h2>Agenda de pagamentos</h2>
        <button className="link" onClick={openAgenda} disabled={offline}>
          Ver agenda completa <ChevronRight />
        </button>
      </div>
      <div className="panel-body payment-agenda">
        {!offline && (
          <label className="field payment-agenda-filter">
            Tipo de pagamento
            <select
              value={paymentType}
              onChange={(event) => {
                setPaymentType(event.target.value as PaymentType)
                setPage(1)
                setManual(undefined)
                setLoadError('')
              }}
            >
              <option value="todos">Todos os pagamentos</option>
              <option value="avulsas">Contas avulsas</option>
              <option value="faturas">Faturas de cartão</option>
            </select>
          </label>
        )}
        {offline ? (
          <p className="muted">Conecte-se para atualizar a agenda de pagamentos.</p>
        ) : loadError ? (
          <div role="alert">
            <p className="error-text">{loadError}</p>
            <button
              className="btn small"
              onClick={() => {
                setLoadError('')
                setRetry((value) => value + 1)
              }}
            >
              Tentar novamente
            </button>
          </div>
        ) : !data || !bucket ? (
          <Loading />
        ) : (
          <>
            <div className="agenda-tiles" role="group" aria-label="Período da agenda">
              {groups.map(([key, title]) => (
                <button
                  key={key}
                  className={key === 'overdue' ? 'overdue' : key === 'dueToday' ? 'today' : ''}
                  aria-pressed={active === key}
                  onClick={() => {
                    setSelected(key)
                    setPage(1)
                    setManual(undefined)
                  }}
                >
                  <span>{key === 'selectedMonth' ? `${months[month - 1]} de ${year}` : title}</span>
                  <strong>{brl(data[key].amountCents)}</strong>
                  <b>
                    {data[key].count} {data[key].count === 1 ? 'pagamento' : 'pagamentos'}
                  </b>
                </button>
              ))}
            </div>
            {!bucket.rows.length && <p className="empty">Nenhum pagamento em aberto neste período.</p>}
            {bucket.rows.map((row) => (
              <article className="payment-agenda-row" key={row.id + row.dueDate}>
                <div className="payment-agenda-info">
                  {row.invoice ? <CreditCard size={19} /> : <Receipt size={19} />}
                  <div>
                    <strong>
                      {row.invoice ? 'Fatura · ' : ''}
                      {row.description}
                    </strong>
                    <small>Vencimento em {dateLabel(row.dueDate)}</small>
                  </div>
                </div>
                <strong className="payment-agenda-amount">{brl(row.amountCents)}</strong>
                <div className="actions">
                  {row.invoice ? (
                    <button className="btn small" onClick={() => viewInvoice(row.id, row.dueDate)}>
                      Ver fatura
                    </button>
                  ) : (
                    <>
                      {!readOnly && row.pix && (
                        <button
                          className="btn small"
                          disabled={copying}
                          onClick={() => void copy(row, 'pix')}
                        >
                          <Copy /> Copiar Pix
                        </button>
                      )}
                      {!readOnly && row.boleto && (
                        <button
                          className="btn small"
                          disabled={copying}
                          onClick={() => void copy(row, 'boleto')}
                        >
                          <Copy /> Copiar boleto
                        </button>
                      )}
                      {row.entry && (
                        <button className="btn small" onClick={() => inspect(row.entry!, !readOnly)}>
                          {readOnly ? 'Ver detalhes' : 'Marcar como paga'}
                        </button>
                      )}
                    </>
                  )}
                </div>
                {manual?.id === row.id && (
                  <label className="field payment-agenda-code">
                    {manual.label}
                    <input readOnly value={manual.code} onFocus={(event) => event.currentTarget.select()} />
                  </label>
                )}
              </article>
            ))}
            {totalPages > 1 && (
              <nav className="payment-agenda-pagination" aria-label="Páginas da agenda">
                <button
                  className="btn small"
                  type="button"
                  disabled={page === 1}
                  onClick={() => {
                    setManual(undefined)
                    setPage(page - 1)
                  }}
                >
                  Anterior
                </button>
                <span>
                  Página {page} de {totalPages}
                </span>
                <button
                  className="btn small"
                  type="button"
                  disabled={page === totalPages}
                  onClick={() => {
                    setSelected(active)
                    setManual(undefined)
                    setPage(page + 1)
                  }}
                >
                  Próxima
                </button>
              </nav>
            )}
          </>
        )}
      </div>
    </section>
  )
}
