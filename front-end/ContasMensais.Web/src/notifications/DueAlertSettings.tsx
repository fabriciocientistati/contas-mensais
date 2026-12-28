import { useEffect, useState, type FormEvent } from 'react'
import { errorMessage } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { currentPushDevice, disablePushDevice, pushSupported } from './push-device'

const options = [
  [7, '7 dias antes'],
  [3, '3 dias antes'],
  [0, 'No dia do vencimento'],
  [-1, '1 dia após o vencimento, se estiver em aberto'],
] as const
type Schedule = { offsets: number[]; inApp: boolean; version: number; pushPublicKey: string | null }

export default function DueAlertSettings({ close, saved }: { close: () => void; saved: () => void }) {
  const [schedule, setSchedule] = useState<Schedule>()
  const [busy, setBusy] = useState(false)
  const [enabled, setEnabled] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')
  useEffect(() => {
    const ctl = new AbortController()
    async function load() {
      const { data } = await api.get<Schedule>('/avisos-vencimento', { signal: ctl.signal })
      if (ctl.signal.aborted) return
      setSchedule(data)
      const subscription = await currentPushDevice()
      if (!subscription || ctl.signal.aborted) return
      const { data: device } = await api.post<{ enabled: boolean }>(
        '/avisos-vencimento/dispositivo/status',
        { endpoint: subscription.endpoint },
        { signal: ctl.signal },
      )
      if (!ctl.signal.aborted) setEnabled(device.enabled)
    }
    void load().catch((reason) => {
      if (!ctl.signal.aborted) setError(errorMessage(reason))
    })
    return () => ctl.abort()
  }, [])

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!schedule || busy) return
    const form = new FormData(event.currentTarget)
    setBusy(true)
    setError('')
    try {
      await api.put('/avisos-vencimento', {
        offsets: form.getAll('offset').map(Number),
        inApp: form.has('inApp'),
        version: schedule.version,
      })
      saved()
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setBusy(false)
    }
  }

  async function togglePush() {
    if (!schedule || busy) return
    setBusy(true)
    setError('')
    setMessage('')
    try {
      if (enabled) {
        await disablePushDevice()
        setEnabled(false)
        setMessage('Notificações desativadas neste aparelho.')
        return
      }
      const key = schedule.pushPublicKey
      if (!key) return
      const permission = await Notification.requestPermission()
      if (permission !== 'granted') throw new Error('Autorize as notificações nas permissões deste aparelho.')
      const worker = await navigator.serviceWorker.getRegistration()
      if (!worker?.active)
        throw new Error('A atualização do aplicativo ainda está concluindo. Recarregue a página.')
      const existing = await worker.pushManager.getSubscription()
      const subscription =
        existing ?? (await worker.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key }))
      try {
        await api.post('/avisos-vencimento/dispositivo', subscription.toJSON())
      } catch (reason) {
        await subscription.unsubscribe().catch(() => {})
        throw reason
      }
      setEnabled(true)
      setMessage('Notificações ativadas neste aparelho.')
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      title="Lembretes de vencimento"
      onClose={() => {
        if (!busy) close()
      }}
      subtitle="Os prazos valem para os espaços que você acessa."
    >
      {schedule ? (
        <form className="notice-prefs" onSubmit={save}>
          <h3>Quando avisar</h3>
          {options.map(([offset, label]) => (
            <label key={offset}>
              <span>{label}</span>
              <input
                type="checkbox"
                name="offset"
                value={offset}
                defaultChecked={schedule.offsets.includes(offset)}
                disabled={busy}
              />
            </label>
          ))}
          <label>
            <span>Mostrar alertas no aplicativo</span>
            <input type="checkbox" name="inApp" defaultChecked={schedule.inApp} disabled={busy} />
          </label>
          <p className="muted">
            Para receber por e-mail, confirme o endereço e ative o envio na seção Vencimentos por e-mail desta
            página.
          </p>
          <h3>Notificações neste aparelho</h3>
          <p className="muted">
            {!pushSupported()
              ? 'Para receber no iPhone, abra o aplicativo pela Tela de Início. Em outros aparelhos, use um navegador compatível.'
              : !schedule.pushPublicKey
                ? 'O envio para celular ainda está indisponível neste ambiente.'
                : 'O aparelho pede sua permissão antes de ativar. O aviso é enviado às 8h ou na primeira verificação após esse horário.'}
          </p>
          {pushSupported() && (schedule.pushPublicKey || enabled) && (
            <button type="button" className="btn" disabled={busy} onClick={() => void togglePush()}>
              {enabled ? 'Desativar neste aparelho' : 'Ativar neste aparelho'}
            </button>
          )}
          {message && <p role="status">{message}</p>}
          <div className="modal-footer">
            <button className="btn" type="button" onClick={close} disabled={busy}>
              Cancelar
            </button>
            <button className="btn primary" disabled={busy}>
              Salvar prazos
            </button>
          </div>
        </form>
      ) : (
        !error && <Loading />
      )}
      {error && (
        <p role="alert" className="error-text">
          {error}
        </p>
      )}
    </Modal>
  )
}
