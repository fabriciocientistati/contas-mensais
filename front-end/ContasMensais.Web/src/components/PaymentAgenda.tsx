import { useEffect, useState } from 'react'
import { ChevronRight, Copy, CreditCard, Receipt } from 'lucide-react'
import { brl, dateLabel, errorMessage, type Entry, type Summary } from '../finance'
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
] as const
type Group = (typeof groups)[number][0]

export default function PaymentAgenda({
  summary,
  readOnly,
  offline,
  inspect,
  viewInvoice,
  openAgenda,
}: {
  summary: Summary
  readOnly: boolean
  offline: boolean
  inspect: (entry: Entry, quick?: boolean) => void
  viewInvoice: (id: string, dueDate: string) => void
  openAgenda: () => void
}) {
  const [data, setData] = useState<Record<Group, Bucket>>()
  const [selected, setSelected] = useState<Group>()
  const [loadError, setLoadError] = useState('')
  const [retry, setRetry] = useState(0)
  const [copying, setCopying] = useState(false)
  const [manual, setManual] = useState<{ id: string; code: string; label: string }>()
  useEffect(() => {
    if (offline) return
    const controller = new AbortController()
    api
      .get<Record<Group, Bucket>>('/financeiro/agenda-pagamentos', { signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) {
          setData(data)
          setLoadError('')
        }
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setLoadError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [summary, offline, retry])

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
    selected ?? (data?.dueToday.count ? 'dueToday' : data?.overdue.count ? 'overdue' : 'nextWeek')
  const bucket = data?.[active]
  return (
    <section className="panel">
      <div className="panel-head">
        <h2>Agenda de pagamentos</h2>
        <button className="link" onClick={openAgenda} disabled={offline}>
          Ver agenda completa <ChevronRight />
        </button>
      </div>
      <div className="panel-body payment-agenda">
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
                    setManual(undefined)
                  }}
                >
                  <span>{title}</span>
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
                  <strong>{brl(row.amountCents)}</strong>
                </div>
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
                  <label className="field">
                    {manual.label}
                    <input readOnly value={manual.code} onFocus={(event) => event.currentTarget.select()} />
                  </label>
                )}
              </article>
            ))}
            {bucket.count > bucket.rows.length && (
              <p className="muted">
                Mostrando {bucket.rows.length} de {bucket.count}. Consulte a agenda completa para ver os
                demais.
              </p>
            )}
          </>
        )}
      </div>
    </section>
  )
}
