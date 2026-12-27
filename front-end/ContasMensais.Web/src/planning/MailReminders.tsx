import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { BadgeCheck, Clock3, Eye, Mail, RefreshCw, ShieldCheck } from 'lucide-react'
import { isAxiosError } from 'axios'
import api from '../services/api'
import { errorMessage, pad } from '../finance'
import { Modal } from '../ui'
import { notify } from '../utils/notify'
import './MailReminders.css'

type Delivery = {
  status: 'sent' | 'pending' | 'retry' | 'failed' | 'uncertain' | 'sending' | 'skipped'
  code: string
  at: string
}
type Schedule = {
  enabled: boolean
  hour: number
  daysBefore: number
  scheduledOffsets?: number[] | null
  includeLegacy: boolean
  version: number
}
type Settings = Schedule & {
  own: true
  available: boolean
  serverStatus: 'disabled' | 'incomplete' | 'ready'
  admin: boolean
  email: string
  timeZone: string
  verified: boolean
  pendingUntil: string | null
  canIncludeLegacy: boolean
  last: Delivery | null
}
type Status = Settings | { own: false }
type Probe = { success: boolean; code: string; detail: string }
type Activity = 'status' | 'verificar' | 'confirmar' | 'preferencias' | 'diagnostico'
const endpoint = '/avisos-email'
const demo = import.meta.env.VITE_DEMO === 'true' && location.hostname === '127.0.0.1'

const deliveryLabels = {
  sent: 'Resumo aceito pelo Gmail',
  pending: 'Resumo agendado',
  retry: 'Nova tentativa programada',
  failed: 'Falha no envio',
  uncertain: 'Envio sem confirmação. Para evitar duplicidade, o sistema não repetirá a tentativa.',
  sending: 'Envio em andamento',
  skipped: 'Envio dispensado',
}
const adminAdvice: Record<string, string> = {
  invalid_grant: 'Renove a autorização da conta Google no servidor.',
  invalid_client: 'Confira a configuração do cliente OAuth no servidor.',
  insufficient_scope: 'Autorize o envio de mensagens pela API do Gmail.',
  oauth_rejected: 'Revise a autorização da conta Google.',
  gmail_unauthorized: 'Renove o acesso à API do Gmail.',
  gmail_forbidden: 'Confira as permissões da conta remetente e se a API do Gmail está ativa.',
  gmail_rejected: 'Confira o remetente e as permissões da conta Google.',
  redirect_blocked: 'Confira a conexão do servidor com o Google.',
  oauth_unavailable: 'O serviço de autenticação do Google está indisponível.',
  rate_limited: 'O Google limitou as solicitações. Aguarde antes de testar novamente.',
  unavailable: 'Confira a configuração do envio no servidor.',
  timeout: 'O serviço demorou para responder.',
}

function stamp(date: string, timeZone: string) {
  return new Date(date).toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short', timeZone })
}

function mailError(reason: unknown) {
  // Estes erros do canal incluem a orientação para um código cujo envio ficou sem confirmação.
  if (isAxiosError(reason) && reason.response?.status === 503) {
    const detail = reason.response.data?.detail
    if (typeof detail === 'string' && detail.length > 0 && detail.length < 300 && !detail.includes('<'))
      return detail
  }
  return errorMessage(reason)
}

function LastDelivery({ last, timeZone, admin }: { last: Delivery; timeZone: string; admin: boolean }) {
  const reasons: Record<string, string> = {
    no_items: 'Nenhuma despesa pendente no período',
    digest_failed: 'Falha ao preparar o resumo. Confira as despesas e os dados do arquivo antigo.',
    preferences_changed: 'Envio cancelado após mudança nas preferências',
    day_ended: 'O dia terminou antes do envio',
  }
  const failed = last.status === 'failed' || last.status === 'uncertain'
  return (
    <div className="mail-last">
      <Clock3 aria-hidden="true" />
      <div>
        <small>
          Última atividade · <time dateTime={last.at}>{stamp(last.at, timeZone)}</time>
        </small>
        <p className={failed ? 'mail-failure' : ''}>{reasons[last.code] ?? deliveryLabels[last.status]}</p>
        {admin && adminAdvice[last.code] && <small>{adminAdvice[last.code]}</small>}
      </div>
    </div>
  )
}

function VerifyAddress({
  until,
  disabled,
  activity,
  send,
  confirm,
}: {
  until: string | null
  disabled: boolean
  activity?: Activity
  send: () => void
  confirm: (code: string) => void
}) {
  const [now, setNow] = useState(Date.now)
  const expires = until ? Date.parse(until) : 0
  const remaining = Math.max(0, expires - now)
  const cooldown = Math.ceil((remaining - 9 * 60_000) / 1000)
  const valid = remaining > 0
  useEffect(() => {
    if (!valid) return
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [valid])
  return (
    <div className="mail-verify">
      <p className="muted">
        {valid
          ? 'Abra o e-mail de confirmação e informe o código. Depois, escolha o horário e ative o envio.'
          : 'Confirme seu endereço com um código válido por 10 minutos. Você poderá ativar os resumos em seguida.'}
      </p>
      {valid && (
        <form
          className="mail-code"
          onSubmit={(event) => {
            event.preventDefault()
            if (!disabled) confirm(String(new FormData(event.currentTarget).get('codigo')))
          }}
        >
          <label className="field">
            Código de 6 dígitos
            <input
              key={until}
              name="codigo"
              autoComplete="one-time-code"
              inputMode="numeric"
              maxLength={6}
              pattern="[0-9]{6}"
              placeholder="000000"
              required
              disabled={disabled}
            />
          </label>
          <button className="btn primary" disabled={disabled}>
            {activity === 'confirmar' ? 'Confirmando…' : 'Confirmar endereço'}
          </button>
        </form>
      )}
      <button className={valid ? 'link' : 'btn small'} disabled={disabled || cooldown > 0} onClick={send}>
        {activity === 'verificar'
          ? 'Enviando…'
          : cooldown > 0
            ? 'Reenviar em ' + cooldown + ' s'
            : valid
              ? 'Reenviar código'
              : 'Enviar código por e-mail'}
      </button>
    </div>
  )
}

export default function MailReminders({ readOnly }: { readOnly: boolean }) {
  const [data, setData] = useState<Status>()
  const [probe, setProbe] = useState<Probe>()
  const [error, setError] = useState('')
  const [editing, setEditing] = useState(false)
  const [preview, setPreview] = useState<string | null>()
  const [loadingPreview, setLoadingPreview] = useState(false)
  const [activity, setActivity] = useState<Activity>()
  const request = useRef<AbortController | null>(null)
  const busy = !!activity || loadingPreview
  const settings = data?.own ? data : undefined
  const available = settings?.available && !demo

  const load = useCallback(async () => {
    request.current?.abort()
    const controller = new AbortController()
    request.current = controller
    setActivity('status')
    setError('')
    setProbe(undefined)
    try {
      const response = await api.get<Status>(endpoint, { signal: controller.signal })
      if (!controller.signal.aborted) setData(response.data)
    } catch (reason) {
      if (!controller.signal.aborted) {
        setData(undefined)
        setError(mailError(reason))
      }
    } finally {
      if (!controller.signal.aborted) setActivity(undefined)
    }
  }, [])

  useEffect(() => {
    void load()
    return () => request.current?.abort()
  }, [load])

  async function showPreview() {
    if (busy || !settings || readOnly) return
    const controller = new AbortController()
    request.current = controller
    setLoadingPreview(true)
    setError('')
    try {
      const result = await api.get<{ html: string | null }>(endpoint + '/previa', {
        signal: controller.signal,
      })
      if (!controller.signal.aborted) setPreview(result.data.html)
    } catch (reason) {
      if (!controller.signal.aborted) setError(mailError(reason))
    } finally {
      if (!controller.signal.aborted) setLoadingPreview(false)
    }
  }

  async function act(action: Exclude<Activity, 'status'>, body: object = {}) {
    if (!settings || busy || readOnly || demo || (!available && action !== 'preferencias')) return
    const controller = new AbortController()
    request.current = controller
    const options = { signal: controller.signal }
    setActivity(action)
    setError('')
    setProbe(undefined)
    try {
      if (action === 'diagnostico') {
        const result = await api.post<Probe>(endpoint + '/diagnostico', {}, options)
        if (!controller.signal.aborted) setProbe(result.data)
        return
      }
      if (action === 'preferencias') await api.put(endpoint, body, options)
      else await api.post(endpoint + '/' + action, body, options)
      if (controller.signal.aborted) return
      setEditing(false)
      notify(
        {
          verificar: 'Código solicitado. Confira sua caixa de entrada.',
          confirmar: 'Endereço confirmado. Escolha o horário para ativar o envio.',
          preferencias: 'Preferências de e-mail salvas.',
        }[action],
      )
      await load()
    } catch (reason) {
      if (controller.signal.aborted) return
      if (isAxiosError(reason) && reason.response?.status === 409 && action === 'preferencias') {
        setEditing(false)
        notify('As preferências mudaram. Confira os dados atualizados antes de salvar novamente.', 'error')
        await load()
      } else {
        if (action === 'verificar' || action === 'confirmar') await load()
        setError(mailError(reason))
      }
    } finally {
      if (!controller.signal.aborted) setActivity(undefined)
    }
  }

  function schedule(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!settings?.verified || !available) return
    const values = new FormData(event.currentTarget)
    void act('preferencias', {
      enabled: true,
      daysBefore: values.has('days') ? Number(values.get('days')) : settings.daysBefore,
      hour: Number(values.get('hour')),
      includeLegacy: settings.canIncludeLegacy && values.has('legacy'),
      version: settings.version,
    })
  }
  function disable() {
    if (!settings?.enabled) return
    const { hour, daysBefore, includeLegacy, version } = settings
    void act('preferencias', {
      enabled: false,
      hour,
      daysBefore,
      includeLegacy: settings.canIncludeLegacy && includeLegacy,
      version,
    })
  }
  function close() {
    if (!busy) {
      setEditing(false)
      setError('')
    }
  }

  return (
    <section className="panel p-wide mail-card">
      <div className="panel-head">
        <h2 className="p-heading">
          <Mail /> Vencimentos por e-mail
        </h2>
        <div className="p-actions">
          {settings && !readOnly && (
            <button className="btn small" disabled={busy} onClick={showPreview}>
              <Eye /> {loadingPreview ? 'Preparando…' : 'Ver prévia'}
            </button>
          )}
          {settings &&
            (!available ? (
              <span className="tag amber">Envio indisponível</span>
            ) : settings.enabled && settings.verified ? (
              <span className="tag green">Ativado</span>
            ) : (
              <span className="tag">Desativado</span>
            ))}
          <button
            className="icon-btn"
            aria-label="Atualizar status do e-mail"
            title="Atualizar status do e-mail"
            disabled={busy}
            onClick={load}
          >
            <RefreshCw className={activity === 'status' ? 'spin' : ''} />
          </button>
        </div>
      </div>
      {settings && preview !== undefined && (
        <Modal
          title="Prévia do e-mail"
          subtitle="Resumo de hoje com as preferências salvas. Nenhum e-mail foi enviado."
          wide
          onClose={() => setPreview(undefined)}
        >
          {preview ? (
            <iframe className="mail-preview" title="Resumo de vencimentos" sandbox="" srcDoc={preview} />
          ) : (
            <p className="empty">Nenhuma despesa em aberto no intervalo. Hoje não haveria envio.</p>
          )}
        </Modal>
      )}
      <div className="panel-body">
        {!data && busy && (
          <p className="muted" role="status">
            Consultando preferências…
          </p>
        )}
        {data?.own === false && (
          <p className="muted">
            Volte ao seu espaço pessoal para configurar os avisos por e-mail das suas despesas.
          </p>
        )}
        {settings && (
          <>
            <div className="mail-overview">
              <div>
                <div className="mail-address">
                  <strong>{settings.email}</strong>
                  {settings.verified && (
                    <span className="positive">
                      <BadgeCheck /> Confirmado
                    </span>
                  )}
                </div>
                <p className="muted">
                  {settings.enabled && settings.verified
                    ? 'Resumo diário a partir das ' + pad(settings.hour) + ':00 (' + settings.timeZone + '). '
                    : 'Receba um resumo diário apenas quando houver despesas em aberto. '}
                  {settings.enabled &&
                    settings.verified &&
                    (settings.scheduledOffsets
                      ? 'Segue os prazos configurados em Notificações → Configurar prazos.'
                      : settings.daysBefore === 0
                        ? 'Inclui despesas vencidas e as que vencem hoje.'
                        : settings.daysBefore === 1
                          ? 'Inclui despesas vencidas, as de hoje e as de amanhã.'
                          : 'Inclui despesas vencidas, as de hoje e as dos próximos ' +
                            settings.daysBefore +
                            ' dias.')}
                  {settings.enabled && settings.includeLegacy && ' Inclui o histórico anterior.'}
                </p>
              </div>
              {!readOnly && !demo && (
                <div className="p-actions">
                  {settings.enabled && (
                    <button className="btn small" disabled={busy} onClick={disable}>
                      Desativar envio
                    </button>
                  )}
                  {settings.verified && available && (
                    <button
                      className={'btn small' + (settings.enabled ? '' : ' primary')}
                      disabled={busy}
                      onClick={() => {
                        setError('')
                        setEditing(true)
                      }}
                    >
                      {settings.enabled ? 'Editar horário e avisos' : 'Configurar envio'}
                    </button>
                  )}
                </div>
              )}
            </div>
            {!available && (
              <p className="mail-status muted">
                {demo
                  ? 'A prévia local usa dados fictícios e não envia e-mails.'
                  : !settings.admin
                    ? 'O serviço está indisponível. Consulte a administração do aplicativo.'
                    : settings.serverStatus === 'disabled'
                      ? 'O envio está desativado no servidor. Habilite o serviço de e-mail e atualize o status.'
                      : 'Confira o remetente e as credenciais do Gmail no servidor. Depois, atualize o status.'}
              </p>
            )}
            {available && !settings.verified && !readOnly && (
              <VerifyAddress
                key={settings.pendingUntil}
                until={settings.pendingUntil}
                disabled={busy}
                activity={activity}
                send={() => act('verificar')}
                confirm={(codigo) => act('confirmar', { codigo })}
              />
            )}
            {settings.last && (
              <LastDelivery last={settings.last} admin={settings.admin} timeZone={settings.timeZone} />
            )}
            {settings.admin && available && !readOnly && (
              <div className="mail-diagnostic">
                <div className="p-line">
                  <span className="muted">
                    <ShieldCheck /> Teste a autorização do Gmail sem enviar mensagens.
                  </span>
                  <button className="btn small" disabled={busy} onClick={() => act('diagnostico')}>
                    {activity === 'diagnostico' ? 'Verificando…' : 'Verificar conexão'}
                  </button>
                </div>
                {probe && (
                  <p role="status" className={probe.success ? 'notice' : 'error-text'}>
                    {probe.detail ||
                      (probe.success
                        ? 'Autorização válida.'
                        : (adminAdvice[probe.code] ?? 'Falha na autorização do Gmail.'))}
                  </p>
                )}
              </div>
            )}
          </>
        )}
        {error && !editing && (
          <p className="error-text" role="alert">
            {error}
          </p>
        )}
      </div>
      {editing && settings?.verified && available && !readOnly && (
        <Modal title="Resumo de vencimentos" onClose={close}>
          <form onSubmit={schedule}>
            <div className="form-grid">
              <p className="muted span2">Destinatário confirmado · {settings.email}</p>
              <label className="field">
                Enviar a partir das
                <select name="hour" defaultValue={settings.hour} required>
                  {Array.from({ length: 24 }, (_, hour) => (
                    <option key={hour} value={hour}>
                      {pad(hour)}:00
                    </option>
                  ))}
                </select>
                <small>Fuso de {settings.timeZone}</small>
              </label>
              {!settings.scheduledOffsets && (
                <label className="field">
                  Dias de antecedência
                  <input
                    name="days"
                    type="number"
                    min={0}
                    max={30}
                    defaultValue={settings.daysBefore}
                    required
                  />
                  <small>De 0 a 30 dias</small>
                </label>
              )}
              <p className="muted span2">
                {settings.scheduledOffsets
                  ? 'O resumo segue os prazos em Notificações → Configurar prazos.'
                  : 'Inclui despesas em aberto até o prazo escolhido, inclusive as vencidas e as de hoje.'}
              </p>
              <p className="notice span2">
                O e-mail inclui descrições, datas e valores. Quem tem acesso à caixa de envio do Gmail ou ao
                seu e-mail pode ler esses dados.
              </p>
              {settings.canIncludeLegacy && (
                <div className="mail-legacy span2">
                  <label className="p-check">
                    <input type="checkbox" name="legacy" defaultChecked={settings.includeLegacy} />
                    Incluir pendências do histórico anterior
                  </label>
                  <p className="caption">
                    O histórico é somente leitura. Não é possível marcar essas despesas como pagas na nova
                    interface.
                  </p>
                </div>
              )}
            </div>
            {error && (
              <p className="error-text" role="alert">
                {error}
              </p>
            )}
            <div className="modal-footer">
              <button type="button" className="btn" disabled={busy} onClick={close}>
                Cancelar
              </button>
              <button className="btn primary" disabled={busy}>
                {busy ? 'Salvando…' : settings.enabled ? 'Salvar alterações' : 'Ativar envio diário'}
              </button>
            </div>
          </form>
        </Modal>
      )}
    </section>
  )
}
