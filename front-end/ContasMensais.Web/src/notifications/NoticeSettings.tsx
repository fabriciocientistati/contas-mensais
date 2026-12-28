import { useEffect, useState, type FormEvent } from 'react'
import { Bell } from 'lucide-react'
import { brl, dateLabel, errorMessage, type ViewProps } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import ErrorBoundary from '../components/ErrorBoundary'
import { merchantDisplay } from '../merchantDisplay'
import { useSubmission } from '../planning/useSubmission'
import MailReminders from '../planning/MailReminders'
import { InboxPreferences } from './Center'
import DueAlertSettings from './DueAlertSettings'
import type { Digest } from './inbox'

type Pending = {
  enabled: boolean
  daysBefore: number
  version: number
  items: {
    id: string
    invoice?: boolean
    kind: string
    description: string
    dueDate: string
    amountCents: number
  }[]
}

function responseError(reason: unknown) {
  return reason instanceof Error && reason.message.startsWith('Resposta inválida')
    ? reason.message
    : errorMessage(reason)
}

function validPreferences(data: Digest | undefined) {
  const p = data?.preferences
  return (
    !!p &&
    typeof p.created === 'boolean' &&
    typeof p.paid === 'boolean' &&
    typeof p.changes === 'boolean' &&
    Number.isInteger(p.daysBefore) &&
    Number.isInteger(p.version)
  )
}

function validPending(data: Pending | undefined) {
  return (
    !!data &&
    typeof data.enabled === 'boolean' &&
    Number.isInteger(data.daysBefore) &&
    Number.isInteger(data.version) &&
    Array.isArray(data.items) &&
    data.items.every(
      (row) =>
        row &&
        typeof row.id === 'string' &&
        typeof row.description === 'string' &&
        typeof row.dueDate === 'string' &&
        Number.isSafeInteger(row.amountCents),
    )
  )
}

export default function NoticeSettings({ readOnly, summary, refresh }: ViewProps) {
  const [digest, setDigest] = useState<Digest>()
  const [pending, setPending] = useState<Pending>()
  const [editor, setEditor] = useState<'activity' | 'schedule' | 'pending'>()
  const [error, setError] = useState('')
  const [activityError, setActivityError] = useState('')
  const { save, pending: busy, error: formError, setError: setFormError } = useSubmission(saved)
  const [revision, setRevision] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    const options = { signal: controller.signal }
    api
      .get<Digest>('/notificacoes/resumo', options)
      .then(({ data }) => {
        if (controller.signal.aborted) return
        if (!validPreferences(data)) throw new Error('Resposta inválida das preferências de atividades.')
        setDigest(data)
        setActivityError('')
      })
      .catch((reason: unknown) => {
        if (controller.signal.aborted) return
        setDigest(undefined)
        setActivityError(responseError(reason))
      })
    api
      .get<Pending>('/lembretes', options)
      .then(({ data }) => {
        if (controller.signal.aborted) return
        if (!validPending(data)) throw new Error('Resposta inválida da lista de pendências.')
        setPending(data)
        setError('')
      })
      .catch((reason: unknown) => {
        if (controller.signal.aborted) return
        setPending(undefined)
        setError(responseError(reason))
      })
    return () => controller.abort()
  }, [revision, summary])

  function reload() {
    setRevision((value) => value + 1)
  }
  function saved() {
    setEditor(undefined)
    reload()
    refresh()
  }
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!pending || busy || readOnly) return
    const data = new FormData(event.currentTarget)
    await save(
      '/lembretes',
      {
        enabled: data.has('enabled'),
        daysBefore: Number(data.get('days')),
        version: pending.version,
      },
      'Suas pendências foram atualizadas.',
      'put',
    )
  }
  return (
    <div className="p-stack">
      <section className="panel">
        <div className="panel-head">
          <h2 className="p-heading">
            <Bell /> Avisos pessoais
          </h2>
        </div>
        <div className="panel-body">
          <div className="p-line p-item">
            <span>Prazos de vencimento, alertas no app e notificações no celular</span>
            <button className="btn small" onClick={() => setEditor('schedule')}>
              Configurar prazos e celular
            </button>
          </div>
          <div className="p-line p-item">
            <span>Atividades e janela de próximos vencimentos no sino</span>
            <button className="btn small" disabled={!digest} onClick={() => setEditor('activity')}>
              Configurar atividades
            </button>
          </div>
          {activityError && (
            <p role="alert" className="error-text">
              {activityError}{' '}
              <button className="link" onClick={reload}>
                Tentar novamente
              </button>
            </p>
          )}
        </div>
      </section>
      <ErrorBoundary>
        <MailReminders readOnly={readOnly} />
      </ErrorBoundary>
      <section className="panel">
        <div className="panel-head">
          <h2>Pendências do espaço</h2>
          {!readOnly && (
            <button
              className="btn small"
              disabled={!pending}
              onClick={() => {
                setFormError('')
                setEditor('pending')
              }}
            >
              Configurar pendências
            </button>
          )}
        </div>
        <div className="panel-body">
          {error ? (
            <p role="alert">
              {error}{' '}
              <button className="link" onClick={reload}>
                Tentar novamente
              </button>
            </p>
          ) : !pending ? (
            <Loading />
          ) : (
            <>
              <p className="muted">
                {pending.enabled
                  ? 'Sua lista inclui pendências vencidas, de hoje e dos próximos ' +
                    pending.daysBefore +
                    ' dias.'
                  : 'Sua lista de pendências está desativada neste espaço.'}
              </p>
              {pending.enabled && !pending.items.length && (
                <p className="empty">Nenhuma pendência nesse intervalo.</p>
              )}
              {pending.items.map((item) => (
                <div key={item.id + item.dueDate} className="p-line p-item">
                  <div>
                    <strong>
                      {item.invoice ? 'Fatura · ' + item.description : merchantDisplay(item.description)}
                    </strong>
                    <div className="muted">
                      {dateLabel(item.dueDate)} · {item.kind === 'despesa' ? 'A pagar' : 'A receber'}
                    </div>
                  </div>
                  {item.dueDate < summary.today && <span className="tag red">Em atraso</span>}
                  <strong>{brl(item.amountCents)}</strong>
                </div>
              ))}
            </>
          )}
        </div>
      </section>
      {editor === 'schedule' && <DueAlertSettings close={() => setEditor(undefined)} saved={saved} />}
      {editor === 'activity' && digest && (
        <InboxPreferences value={digest.preferences} close={() => setEditor(undefined)} saved={saved} />
      )}
      {editor === 'pending' && pending && (
        <Modal
          title="Pendências do espaço"
          subtitle="Sua configuração pessoal neste espaço."
          onClose={() => {
            if (!busy) setEditor(undefined)
          }}
        >
          <form onSubmit={submit}>
            <div className="form-grid">
              <label className="check span2">
                <input name="enabled" type="checkbox" defaultChecked={pending.enabled} /> Mostrar minhas
                pendências
              </label>
              <label className="field span2">
                Dias de antecedência
                <input
                  name="days"
                  type="number"
                  min="0"
                  max="30"
                  required
                  defaultValue={pending.daysBefore}
                />
              </label>
            </div>
            {formError && (
              <p role="alert" className="error-text">
                {formError}
              </p>
            )}
            <div className="modal-footer">
              <button className="btn primary" disabled={busy}>
                Salvar
              </button>
            </div>
          </form>
        </Modal>
      )}
    </div>
  )
}
