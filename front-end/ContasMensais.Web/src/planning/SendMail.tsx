import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { isAxiosError } from 'axios'
import { Send } from 'lucide-react'
import api from '../services/api'
import { errorMessage } from '../finance'
import { Modal } from '../ui'
import { notify } from '../utils/notify'
import './MailReminders.css'

type Address = { id: string | null; email: string }
type Destinations = { available: boolean; addresses: Address[] }
const endpoint = '/avisos-email/envios'

function sendError(reason: unknown) {
  // As respostas deste envio explicam a espera ou a falha do serviço.
  if (isAxiosError(reason) && (reason.response?.status === 429 || reason.response?.status === 503)) {
    const detail = reason.response.data?.detail
    if (typeof detail === 'string' && detail.length > 0 && detail.length < 300 && !detail.includes('<'))
      return detail
  }
  return errorMessage(reason)
}

export default function SendMail({
  kind,
  title,
  subtitle,
  children,
  body = {},
  onClose,
}: {
  kind: 'resumo' | 'fatura'
  title: string
  subtitle?: string
  children: ReactNode
  body?: object
  onClose: () => void
}) {
  const [data, setData] = useState<Destinations>()
  const [error, setError] = useState('')
  const [sending, setSending] = useState(false)

  useEffect(() => {
    const request = new AbortController()
    api
      .get<Destinations>(endpoint, { signal: request.signal })
      .then((response) => setData(response.data))
      .catch((reason: unknown) => {
        if (!request.signal.aborted) setError(sendError(reason))
      })
    return () => request.abort()
  }, [])

  const ready = !!data?.available && data.addresses.length > 0

  async function send(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!ready || sending) return
    const address = data.addresses[Number(new FormData(event.currentTarget).get('address'))]
    setSending(true)
    setError('')
    try {
      await api.post(endpoint + '/' + kind, { ...body, destination: address.id })
      notify('E-mail enviado para ' + address.email + '.')
      onClose()
    } catch (reason) {
      setError(sendError(reason))
      setSending(false)
    }
  }

  return (
    <Modal title={title} subtitle={subtitle} onClose={() => !sending && onClose()}>
      <form className="mail-recipient-form" onSubmit={send}>
        <p className="muted">{children}</p>
        {!data && !error && (
          <p className="muted" role="status">
            Consultando seus e-mails…
          </p>
        )}
        {data && !data.available && (
          <p className="notice">O envio de e-mails está indisponível no momento.</p>
        )}
        {data?.available && !data.addresses.length && (
          <p className="notice">
            Você ainda não tem um e-mail confirmado. Confirme um endereço em Configurações → Avisos →
            Vencimentos por e-mail.
          </p>
        )}
        {ready && (
          <label className="field">
            Enviar para
            <select name="address" defaultValue="0">
              {data.addresses.map((address, index) => (
                <option key={address.email} value={index}>
                  {address.email}
                </option>
              ))}
            </select>
            <small>Só aparecem endereços que você confirmou.</small>
          </label>
        )}
        {error && (
          <p className="error-text" role="alert">
            {error}
          </p>
        )}
        <div className="modal-footer">
          <button type="button" className="btn" disabled={sending} onClick={onClose}>
            {ready ? 'Cancelar' : 'Fechar'}
          </button>
          {ready && (
            <button className="btn primary" disabled={sending}>
              <Send /> {sending ? 'Enviando…' : 'Enviar'}
            </button>
          )}
        </div>
      </form>
    </Modal>
  )
}
