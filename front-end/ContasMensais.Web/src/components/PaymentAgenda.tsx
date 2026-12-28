import { useEffect, useState } from 'react'
import { ChevronRight, CircleCheck, Copy, CreditCard, Receipt } from 'lucide-react'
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
const mobileAgenda = '(max-width: 640px)'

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
  const [desktopType, setPaymentType] = useState<PaymentType>('todos')
  const [mobile, setMobile] = useState(() => window.matchMedia(mobileAgenda).matches)
  const paymentType = mobile ? 'todos' : desktopType
  const [page, setPage] = useState(1)
  const [loadError, setLoadError] = useState('')
  const [retry, setRetry] = useState(0)
  const [copying, setCopying] = useState(false)
  const [manual, setManual] = useState<{ id: string; code: string; label: string }>()
  useEffect(() => {
    const media = window.matchMedia(mobileAgenda)
    function change(event: MediaQueryListEvent) {
      setMobile(event.matches)
      setPage(1)
      setManual(undefined)
    }
    media.addEventListener('change', change)
    return () => media.removeEventListener('change', change)
  }, [])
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
    (selected && data?.[selected].count ? selected : undefined) ??
    (data?.overdue.count
      ? 'overdue'
      : data?.dueToday.count
        ? 'dueToday'
        : data?.nextWeek.count
          ? 'nextWeek'
          : 'selectedMonth')
  const bucket = data?.[active]
  const periods = data ? groups.filter(([id]) => data[id].count > 0) : []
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
        {!offline && !mobile && (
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
            {periods.length > 0 && (
              <div className="payment-agenda-periods" role="group" aria-label="Período da agenda">
                {periods.map(([key, title]) => (
                  <button
                    key={key}
                    aria-pressed={active === key}
                    onClick={() => {
                      setSelected(key)
                      setPage(1)
                      setManual(undefined)
                    }}
                  >
                    <span>{key === 'selectedMonth' ? `${months[month - 1]} de ${year}` : title}</span>
                    <span
                      className="payment-period-count"
                      aria-label={data[key].count + (data[key].count === 1 ? ' pagamento' : ' pagamentos')}
                    >
                      {data[key].count}
                    </span>
                  </button>
                ))}
              </div>
            )}
            {bucket.count > 0 && (
              <p className="payment-period-total">
                {bucket.count} {bucket.count === 1 ? 'pagamento' : 'pagamentos'}
                <strong>{brl(bucket.amountCents)}</strong>
              </p>
            )}
            {!bucket.rows.length && <p className="empty">Nenhum pagamento em aberto neste período.</p>}
            {bucket.rows.map((row) => (
              <article className="payment-agenda-row" key={row.id + row.dueDate}>
                <div className="payment-agenda-info">
                  {row.invoice ? <CreditCard size={19} /> : <Receipt size={19} />}
                  <div>
                    <strong title={(row.invoice ? 'Fatura · ' : '') + row.description}>
                      {row.invoice ? 'Fatura · ' : ''}
                      {row.description}
                    </strong>
                    <time dateTime={row.dueDate} title={'Vencimento em ' + dateLabel(row.dueDate)}>
                      {dateLabel(row.dueDate)}
                    </time>
                  </div>
                </div>
                <strong className="payment-agenda-amount">{brl(row.amountCents)}</strong>
                <div className="payment-agenda-actions">
                  {row.invoice ? (
                    <button
                      className="btn small payment-agenda-primary"
                      onClick={() => viewInvoice(row.id, row.dueDate)}
                      aria-label={'Ver fatura · ' + row.description}
                      title="Ver fatura"
                    >
                      <ChevronRight aria-hidden="true" />
                      <span>Ver fatura</span>
                    </button>
                  ) : (
                    <>
                      {!readOnly && row.pix && (
                        <button
                          className="btn small payment-agenda-copy"
                          disabled={copying}
                          onClick={() => void copy(row, 'pix')}
                        >
                          <Copy /> Copiar Pix
                        </button>
                      )}
                      {!readOnly && row.boleto && (
                        <button
                          className="btn small payment-agenda-copy"
                          disabled={copying}
                          onClick={() => void copy(row, 'boleto')}
                        >
                          <Copy /> Copiar boleto
                        </button>
                      )}
                      {row.entry && (
                        <button
                          className="btn small payment-agenda-primary"
                          onClick={() => inspect(row.entry!, !readOnly)}
                          aria-label={
                            (readOnly ? 'Ver detalhes' : 'Marcar como paga') + ' · ' + row.description
                          }
                          title={readOnly ? 'Ver detalhes' : 'Marcar como paga'}
                        >
                          {readOnly ? (
                            <ChevronRight aria-hidden="true" />
                          ) : (
                            <CircleCheck aria-hidden="true" />
                          )}
                          <span>{readOnly ? 'Ver detalhes' : 'Marcar como paga'}</span>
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
