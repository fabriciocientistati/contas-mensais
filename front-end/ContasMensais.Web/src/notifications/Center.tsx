import { useEffect, useState, type FormEvent } from 'react'
import {
  Bell,
  CalendarDays,
  Check,
  CheckCheck,
  ChevronLeft,
  ChevronDown,
  ChevronRight,
  CircleCheck,
  CirclePlus,
  CircleX,
  FileUp,
  History,
  House,
  PencilLine,
  SlidersHorizontal,
  Undo2,
  Wallet,
} from 'lucide-react'
import { brl, dateLabel, errorMessage, type Entry, type ViewProps } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { DueRow } from './DueRow'
import DueAlertSettings from './DueAlertSettings'
import type { Activity, Inbox, Preferences } from './inbox'
import './center.css'

type Props = ViewProps & {
  stamp?: string
  revision: number
  otherUnread: number
  chooseSpace?: () => void
  name: string
  household: boolean
  offline: boolean
  zone: string
  inspect: (entry: Entry, quick?: boolean) => void
  onClose: () => void
}
const actions = {
  criação: [CirclePlus, 'adicionou', 'blue'],
  pagamento: [CircleCheck, 'pagou', 'green'],
  estorno: [Undo2, 'estornou o pagamento de', 'amber'],
  edição: [PencilLine, 'alterou', 'blue'],
  cancelamento: [CircleX, 'cancelou', 'red'],
  importação: [FileUp, 'importou', 'blue'],
} as const
const activityFilters = [
  ['all', 'Todas'],
  ['unread', 'Não lidas'],
  ['paid', 'Pagamentos'],
  ['created', 'Novas'],
  ['changes', 'Alterações'],
]
const options = [
  ['created', 'Novas despesas', 'Cadastros, séries e importações'],
  ['paid', 'Pagamentos', 'Despesas e faturas pagas'],
  ['changes', 'Alterações', 'Edições, estornos e cancelamentos'],
] as const
const pageSize = 20

function Settings({ value, close, saved }: { value: Preferences; close: () => void; saved: () => void }) {
  const [pending, setPending] = useState(false)
  const [error, setError] = useState('')
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    setPending(true)
    try {
      await api.put('/notificacoes/preferencias', {
        version: value.version,
        daysBefore: Number(data.get('daysBefore')),
        paid: data.has('paid'),
        created: data.has('created'),
        changes: data.has('changes'),
      })
      saved()
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setPending(false)
    }
  }
  return (
    <Modal title="Meus avisos" onClose={close} subtitle="Estas escolhas valem só para você neste espaço.">
      <form className="notice-prefs" onSubmit={save}>
        <label className="field">
          Antecedência do lembrete (dias)
          <input name="daysBefore" type="number" min={0} max={30} defaultValue={value.daysBefore} required />
          <small>De 0 a 30 dias. Use 0 para destacar somente as contas de hoje e as vencidas.</small>
        </label>
        <h3>Contar como não lidas</h3>
        {options.map(([key, label, description]) => (
          <label key={key}>
            <span>
              <strong>{label}</strong>
              <small>{description}</small>
            </span>
            <input type="checkbox" role="switch" name={key} defaultChecked={value[key]} />
          </label>
        ))}
        <p className="muted">
          Suas ações e os avisos silenciados continuam no histórico, sem aumentar o contador.
        </p>
        {error && (
          <p role="alert" className="error-text">
            {error}
          </p>
        )}
        <div className="modal-footer">
          <button className="btn" type="button" onClick={close}>
            Voltar
          </button>
          <button className="btn primary" disabled={pending}>
            Salvar preferências
          </button>
        </div>
      </form>
    </Modal>
  )
}
function ActivityRow({
  activity: a,
  zone,
  open,
  mark,
  busy,
}: {
  activity: Activity
  zone: string
  open: () => void
  mark: () => void
  busy: boolean
}) {
  const [Icon, verb, tone] = actions[a.action] ?? [History, a.action, 'blue']
  const time = new Intl.DateTimeFormat('pt-BR', {
    timeZone: zone,
    day: '2-digit',
    month: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    year: '2-digit',
  }).format(new Date(a.recordedAt))
  return (
    <div className={'event-row' + (a.read ? '' : ' unread')}>
      <button
        className="event-main"
        title={a.count > 1 ? 'Ver o primeiro lançamento do grupo' : 'Ver lançamento'}
        onClick={open}
        disabled={busy}
      >
        <span className={'event-icon ' + tone}>
          <Icon />
        </span>
        <span className="event-body">
          <span>
            {!a.read && <i aria-label="Não lida" />}
            <strong>{a.mine ? 'Você' : a.actorName || 'Participante'}</strong> {verb}
          </span>
          <b>{a.description}</b>
          <small>
            <time dateTime={a.recordedAt}>{time}</time>
            {a.count > 1 ? ' · ' + a.count + ' lançamentos' : ' · Venc. ' + dateLabel(a.dueDate)}
          </small>
        </span>
        <span className="event-value">
          <strong>{brl(a.amountCents)}</strong>
          {a.count > 1 && <small>Total</small>}
        </span>
      </button>
      {a.read ? (
        <ChevronRight aria-hidden />
      ) : (
        <button
          className="icon-btn"
          title="Marcar como lida"
          aria-label={'Marcar como lida · ' + a.description}
          onClick={mark}
          disabled={busy}
        >
          <Check />
        </button>
      )}
    </div>
  )
}

export function Center({
  stamp,
  revision,
  name,
  household,
  chooseSpace,
  otherUnread,
  offline,
  zone,
  inspect,
  onClose,
  summary,
  readOnly,
  refresh,
}: Props) {
  const [tab, setTab] = useState<'agenda' | 'activity'>('agenda')
  const [filter, setFilter] = useState('all')
  const [page, setPage] = useState(1)
  const [result, setResult] = useState<{ key: string; data: Inbox }>()
  const [retry, setRetry] = useState(0)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  const [settings, setSettings] = useState<Preferences>()
  const [dueSettings, setDueSettings] = useState(false)
  const key = [tab, filter, page].join('-')
  const data = result?.key === key ? result.data : undefined
  const agenda = tab === 'agenda'
  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / pageSize))
  const unread = result?.data.unread ?? 0
  useEffect(() => {
    if (offline) return
    const ctl = new AbortController()
    api
      .get<Inbox>('/notificacoes', { params: { tab, filter, page, pageSize }, signal: ctl.signal })
      .then(({ data }) => {
        if (ctl.signal.aborted) return
        const last = Math.max(1, Math.ceil(data.total / pageSize))
        if (page > last) setPage(last)
        else {
          setResult({ key, data })
          setError('')
        }
      })
      .catch((err) => {
        if (!ctl.signal.aborted) setError(errorMessage(err))
      })
    return () => ctl.abort()
  }, [key, tab, filter, page, retry, revision, stamp, offline])
  useEffect(() => {
    const announce = (event: Event) => setMessage((event as CustomEvent).detail.text)
    window.addEventListener('toast', announce)
    return () => window.removeEventListener('toast', announce)
  }, [])
  useEffect(() => {
    if (!message) return
    const timer = window.setTimeout(() => setMessage(''), 4200)
    return () => clearTimeout(timer)
  }, [message])
  function select(value: string) {
    setFilter(value)
    setPage(1)
    setError('')
  }
  async function mark(a?: Activity) {
    if (!data || busy || offline) return
    setBusy(true)
    try {
      await api.post('/notificacoes/lidas', a ? { ids: [a.id] } : { all: true, through: data.asOf })
      if (!a) setMessage('Atividades marcadas como lidas.')
      refresh()
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }
  async function open(id: string, quick = false, activity?: Activity) {
    if (busy || offline) return
    setBusy(true)
    try {
      const { data: e } = await api.get<Entry>('/lancamentos/' + id)
      if (quick && (e.paidDate || e.cancelled)) {
        setMessage(
          e.cancelled
            ? 'Esta despesa já foi cancelada.'
            : 'Pagamento já registrado em ' + dateLabel(e.paidDate!) + '.',
        )
        refresh()
        return
      }
      if (activity && !activity.read) await mark(activity)
      inspect(e, quick)
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }
  const d = result?.data
  const days = d?.preferences.daysBefore ?? 7
  const disabled = busy || offline
  const tiles = d
    ? ([
        ['overdue', 'Vencidas', d.overdue, d.overdueCents],
        ['today', 'Hoje', d.dueToday, d.dueTodayCents],
        ['soon', days === 1 ? 'Amanhã' : 'Em até ' + days + ' dias', d.upcoming, d.upcomingCents],
      ] as const)
    : []
  const SpaceIcon = household ? House : Wallet
  return (
    <>
      <Modal
        className="inbox"
        title="Notificações"
        subtitle={
          <>
            {chooseSpace ? (
              <button
                className="inbox-space"
                onClick={chooseSpace}
                disabled={disabled}
                aria-label={'Trocar espaço · ' + name}
              >
                <SpaceIcon />
                <span>{name}</span>
                <ChevronDown />
              </button>
            ) : (
              <>
                <SpaceIcon />
                {name}
              </>
            )}
            {otherUnread > 0 && (
              <button className="link other-activity" onClick={chooseSpace} disabled={disabled}>
                {otherUnread} {otherUnread === 1 ? 'aviso' : 'avisos'} em outro espaço
              </button>
            )}
            {readOnly && ' · Somente leitura'}
          </>
        }
        onClose={onClose}
        tools={
          <button
            className="icon-btn prefs-trigger"
            title="Meus avisos"
            aria-label="Meus avisos"
            disabled={!d || disabled}
            onClick={() => setSettings(d?.preferences)}
          >
            <SlidersHorizontal />
          </button>
        }
      >
        <div className="inbox-nav" role="group" aria-label="Seção de notificações">
          <button
            aria-pressed={agenda}
            onClick={() => {
              setTab('agenda')
              select('all')
            }}
          >
            <CalendarDays />
            Vencimentos
          </button>
          <button
            aria-pressed={!agenda}
            onClick={() => {
              setTab('activity')
              select('all')
            }}
          >
            <History />
            Atividades{unread > 0 && <b className="count-pill">{unread}</b>}
          </button>
        </div>
        {offline ? (
          <p className="notice">Conecte-se para atualizar as notificações.</p>
        ) : error ? (
          <p className="error-text" role="alert">
            {error}{' '}
            <button
              className="link"
              onClick={() => {
                setError('')
                setRetry((n) => n + 1)
              }}
            >
              Tentar novamente
            </button>
          </p>
        ) : message ? (
          <p className="inbox-message" role="status">
            <CircleCheck />
            {message}
          </p>
        ) : null}
        {agenda ? (
          d && (
            <>
              <div className="inbox-subhead">
                <button
                  type="button"
                  className={'btn small' + (filter === 'scheduled' ? ' primary' : '')}
                  aria-pressed={filter === 'scheduled'}
                  onClick={() => select(filter === 'scheduled' ? 'all' : 'scheduled')}
                >
                  <Bell /> Alertas de hoje ({d.scheduled ?? 0})
                </button>
                <button
                  type="button"
                  className="link"
                  disabled={disabled}
                  onClick={() => setDueSettings(true)}
                >
                  Configurar prazos
                </button>
              </div>
              {household && (
                <div className="inbox-subhead">
                  <strong>Resumo de vencimentos da casa</strong>
                  <button
                    className="link"
                    onClick={() => {
                      setTab('activity')
                      select('paid')
                    }}
                  >
                    Ver pagamentos registrados
                  </button>
                </div>
              )}
              <div className="agenda-tiles" role="group" aria-label="Filtrar por vencimento">
                {tiles.map(
                  ([id, label, count, cents]) =>
                    (id !== 'soon' || days > 0) && (
                      <button
                        key={id}
                        className={id}
                        aria-pressed={filter === id}
                        onClick={() => select(filter === id ? 'all' : id)}
                      >
                        <span>
                          {label}
                          <b>{count}</b>
                        </span>
                        <strong>{brl(cents)}</strong>
                      </button>
                    ),
                )}
              </div>
              <div className="inbox-subhead">
                <strong>
                  {filter === 'all'
                    ? 'Todas em aberto'
                    : filter === 'scheduled'
                      ? 'Alertas de hoje'
                      : tiles.find((t) => t[0] === filter)?.[1]}
                  {data ? ' (' + data.total + ')' : ''}
                </strong>
                {filter === 'all' ? (
                  <small>Todos os meses</small>
                ) : (
                  <button className="link" onClick={() => select('all')}>
                    Ver todas
                  </button>
                )}
              </div>
            </>
          )
        ) : (
          <>
            <div className="activity-filters" role="group" aria-label="Filtrar atividades">
              {activityFilters.map(([id, label]) => (
                <button key={id} aria-pressed={filter === id} onClick={() => select(id)}>
                  {label}
                </button>
              ))}
            </div>
            <div className="inbox-subhead">
              <strong>{unread === 1 ? '1 não lida' : unread + ' não lidas'}</strong>
              {unread > 0 && (
                <button className="link" disabled={!data || disabled} onClick={() => mark()}>
                  <CheckCheck />
                  Marcar todas como lidas
                </button>
              )}
            </div>
          </>
        )}
        <div
          className="inbox-scroll"
          key={key}
          aria-label={agenda ? 'Despesas em aberto' : 'Histórico de atividades'}
        >
          {!data ? (
            !error && !offline && <Loading />
          ) : !data.total ? (
            <div className="empty">
              <Bell />
              {agenda
                ? filter === 'all'
                  ? 'Nenhuma despesa em aberto.'
                  : 'Nenhuma despesa neste prazo.'
                : filter === 'unread'
                  ? 'Você está em dia com as atividades.'
                  : 'Nenhuma atividade por aqui.'}
            </div>
          ) : agenda ? (
            data.agenda.map((e) => (
              <DueRow
                key={e.id}
                entry={e}
                categories={summary.categories}
                today={data.today}
                readOnly={readOnly}
                busy={disabled}
                inspect={(e, q) => open(e.id, q)}
              />
            ))
          ) : (
            data.activities.map((a) => (
              <ActivityRow
                key={a.id}
                activity={a}
                zone={zone}
                open={() => open(a.entryId, false, a)}
                mark={() => mark(a)}
                busy={disabled}
              />
            ))
          )}
        </div>
        {pages > 1 && (
          <div className="inbox-pages">
            <button
              className="icon-btn"
              aria-label="Página anterior"
              disabled={page <= 1 || disabled}
              onClick={() => setPage(page - 1)}
            >
              <ChevronLeft />
            </button>
            <small>
              Página {page} de {pages}
            </small>
            <button
              className="icon-btn"
              aria-label="Próxima página"
              disabled={page >= pages || disabled}
              onClick={() => setPage(page + 1)}
            >
              <ChevronRight />
            </button>
          </div>
        )}
      </Modal>
      {settings && (
        <Settings
          value={settings}
          close={() => setSettings(undefined)}
          saved={() => {
            setSettings(undefined)
            select('all')
            setMessage('Preferências atualizadas.')
            refresh()
          }}
        />
      )}
      {dueSettings && (
        <DueAlertSettings
          close={() => setDueSettings(false)}
          saved={() => {
            setDueSettings(false)
            refresh()
            setMessage('Prazos atualizados.')
          }}
        />
      )}
    </>
  )
}
