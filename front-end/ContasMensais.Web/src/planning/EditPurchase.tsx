import { useEffect, useRef, useState, type FormEvent } from 'react'
import { brl, dateLabel, errorMessage, moneyText, moneyToCents } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { useSubmission } from './useSubmission'

type Draft = { version: number; description: string; amountCents: number; count: number }
type Purchase = Draft & {
  firstInstallment: number
  minCount: number
  paidCount: number
  paidCents: number
  priorCents: number
}
type Revision = Omit<Draft, 'version'> & {
  installments: {
    number: number
    dueDate: string
    previousCents: number | null
    amountCents: number | null
    paidDate: string | null
  }[]
}

export default function EditPurchase({
  path,
  cardName,
  onClose,
  onSaved,
}: {
  path: string
  cardName: string
  onClose: () => void
  onSaved: () => void
}) {
  const [purchase, setPurchase] = useState<Purchase>()
  const [revision, setRevision] = useState<Revision>()
  const [draft, setDraft] = useState({ description: '', amount: '', count: '' })
  const [loading, setLoading] = useState(true)
  const [checking, setChecking] = useState(false)
  const [reload, setReload] = useState(0)
  const reviewHeading = useRef<HTMLHeadingElement>(null)
  const { save, pending, error, setError } = useSubmission(onSaved)
  useEffect(() => {
    const controller = new AbortController()
    api
      .get<Purchase>(path, { signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return
        setPurchase(data)
        setDraft({
          description: data.description,
          amount: moneyText(data.amountCents),
          count: String(data.count),
        })
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false)
      })
    return () => controller.abort()
  }, [path, reload, setError])

  useEffect(() => {
    if (revision) reviewHeading.current?.focus()
  }, [revision])

  async function review(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!purchase || checking) return
    const amountCents = moneyToCents(draft.amount)
    if (!(amountCents > 0)) return setError('Informe um valor positivo em reais.')
    const edits = {
      version: purchase.version,
      description: draft.description.trim(),
      amountCents,
      count: Number(draft.count),
    }
    setChecking(true)
    setError('')
    try {
      const { data } = await api.post<Revision>(path + '/previa', edits)
      setRevision(data)
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setChecking(false)
    }
  }

  function reloadPurchase() {
    setError('')
    setRevision(undefined)
    setPurchase(undefined)
    setLoading(true)
    setReload((value) => value + 1)
  }

  const canChangeAmounts =
    purchase && (purchase.count > purchase.paidCount + purchase.firstInstallment - 1 || purchase.count < 120)
  return (
    <Modal
      title="Editar compra"
      subtitle={cardName}
      wide={!!revision}
      onClose={() => !pending && !checking && onClose()}
    >
      {loading && <Loading label="Carregando compra…" />}
      {purchase && !revision && (
        <form onSubmit={review}>
          <div className="form-grid">
            <label className="field span2">
              Descrição
              <input
                required
                maxLength={120}
                value={draft.description}
                disabled={checking}
                onChange={(event) => setDraft({ ...draft, description: event.target.value })}
              />
            </label>
            <label className="field">
              Total da compra (R$)
              <input
                required
                inputMode="decimal"
                value={draft.amount}
                disabled={checking || !canChangeAmounts}
                onChange={(event) => setDraft({ ...draft, amount: event.target.value })}
              />
            </label>
            <label className="field">
              Quantidade de parcelas
              <input
                required
                type="number"
                min={purchase.minCount}
                max={120}
                value={draft.count}
                disabled={checking || !canChangeAmounts}
                onChange={(event) => setDraft({ ...draft, count: event.target.value })}
              />
            </label>
            {purchase.paidCount > 0 && (
              <p className="span2 p-notice">
                Total já pago de {brl(purchase.paidCents)}. Os valores, vencimentos e pagamentos dessas
                parcelas serão preservados.
              </p>
            )}
            {purchase.firstInstallment > 1 && (
              <p className="span2 muted">
                A importação começou na parcela {purchase.firstInstallment}. O total inclui{' '}
                {brl(purchase.priorCents)} de parcelas anteriores à importação.
              </p>
            )}
          </div>
          <div className="modal-footer">
            <button type="button" className="btn" disabled={checking} onClick={onClose}>
              Cancelar
            </button>
            <button className="btn primary" disabled={checking}>
              {checking ? 'Preparando revisão…' : 'Revisar alterações'}
            </button>
          </div>
        </form>
      )}
      {purchase && revision && (
        <>
          <h3 tabIndex={-1} ref={reviewHeading}>
            Revisão das parcelas
          </h3>
          <div className="p-stack">
            <div className="p-notice">
              <strong>{revision.description}</strong>
              {revision.description !== purchase.description && (
                <div className="muted">Descrição anterior · {purchase.description}</div>
              )}
              <div>
                Total · {brl(revision.amountCents)} em {revision.count}{' '}
                {revision.count === 1 ? 'parcela' : 'parcelas'}
              </div>
              {(revision.amountCents !== purchase.amountCents || revision.count !== purchase.count) && (
                <div className="muted">
                  Antes · {brl(purchase.amountCents)} em {purchase.count}{' '}
                  {purchase.count === 1 ? 'parcela' : 'parcelas'}
                </div>
              )}
            </div>
            <ul className="p-purchase-revision" aria-label="Alterações por parcela">
              {revision.installments.map((item) => (
                <li key={item.number} className="p-item p-line">
                  <div>
                    <strong>Parcela {item.number}</strong>
                    <div className="muted">Vence em {dateLabel(item.dueDate)}</div>
                  </div>
                  <div className="p-actions">
                    {item.previousCents !== null && item.previousCents !== item.amountCents && (
                      <del>{brl(item.previousCents)}</del>
                    )}
                    {item.amountCents !== null && <strong>{brl(item.amountCents)}</strong>}
                    {item.paidDate && <span className="tag green">Paga em {dateLabel(item.paidDate)}</span>}
                    {item.previousCents === null && <span className="tag green">Nova</span>}
                    {item.amountCents === null && <span className="tag amber">Remover da fatura</span>}
                  </div>
                </li>
              ))}
            </ul>
          </div>
          <div className="modal-footer">
            <button
              type="button"
              className="btn"
              disabled={pending}
              onClick={() => {
                setError('')
                setRevision(undefined)
              }}
            >
              Voltar à edição
            </button>
            <button
              type="button"
              className="btn primary"
              disabled={pending}
              onClick={() => {
                const { description, amountCents, count } = revision
                void save(
                  path,
                  { version: purchase.version, description, amountCents, count },
                  'Compra atualizada.',
                  'put',
                )
              }}
            >
              {pending ? 'Salvando…' : 'Salvar alterações'}
            </button>
          </div>
        </>
      )}
      {error && (
        <div className="p-line">
          <p className="error-text" role="alert">
            {error}
          </p>
          <button type="button" className="btn small" disabled={checking || pending} onClick={reloadPurchase}>
            Recarregar compra
          </button>
        </div>
      )}
    </Modal>
  )
}
