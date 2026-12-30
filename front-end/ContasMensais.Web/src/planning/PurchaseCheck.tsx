import { useEffect, useRef, useState, type FormEvent } from 'react'
import { CircleCheck, TriangleAlert } from 'lucide-react'
import { brl, dateLabel, errorMessage, moneyToCents, months, shortMonth, type Category } from '../finance'
import api from '../services/api'
import { Modal } from '../ui'
import { purchaseVerdict, type PurchaseResult } from './purchase-verdict'
import '../components/daily-forecast.css'
import './purchase-check.css'

type Asked = { amountCents: number; count: number; category?: string }

export default function PurchaseCheck({
  categories,
  reserveCents = 0,
  onClose,
}: {
  categories: Category[]
  reserveCents?: number
  onClose: () => void
}) {
  const [cards, setCards] = useState<{ id: string; name: string }[]>([])
  const [answer, setAnswer] = useState<{ asked: Asked; result: PurchaseResult }>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const request = useRef<AbortController>(undefined)
  useEffect(() => {
    const controller = new AbortController()
    api
      .get<{ id: string; name: string }[]>('/cartoes/opcoes', { signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) setCards(data)
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
    return () => {
      controller.abort()
      request.current?.abort()
    }
  }, [])

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const form = new FormData(event.currentTarget)
    const field = (name: string) => String(form.get(name) ?? '').trim()
    const amountCents = moneyToCents(field('amount'))
    const count = Number(field('count'))
    setAnswer(undefined)
    if (!(amountCents > 0)) return setError('Informe o valor total da compra em reais.')
    const controller = (request.current = new AbortController())
    setBusy(true)
    setError('')
    try {
      const { data } = await api.get<PurchaseResult>('/planejamento/simular-compra', {
        signal: controller.signal,
        params: {
          valor: amountCents,
          parcelas: count,
          cartao: field('card') || undefined,
          categoria: field('category') || undefined,
        },
      })
      if (controller.signal.aborted) return
      const category = categories.find((c) => c.id === field('category'))?.name
      setAnswer({ asked: { amountCents, count, category }, result: data })
    } catch (reason) {
      if (!controller.signal.aborted) setError(errorMessage(reason))
    } finally {
      if (!controller.signal.aborted) setBusy(false)
    }
  }

  return (
    <Modal title="Posso comprar?" subtitle="É só uma simulação. Nada é lançado." onClose={onClose}>
      <form onSubmit={submit} onChange={() => setAnswer(undefined)}>
        <div className="form-grid">
          <label className="field">
            Valor total (R$)
            <input name="amount" inputMode="decimal" placeholder="0,00" required disabled={busy} />
          </label>
          <label className="field">
            Parcelas
            <input name="count" type="number" min="1" max="120" defaultValue="1" required disabled={busy} />
          </label>
          <label className="field">
            Como vai pagar
            <select name="card" disabled={busy}>
              <option value="">Pix, débito ou boleto</option>
              {cards.length > 0 && (
                <optgroup label="Cartão de crédito">
                  {cards.map((card) => (
                    <option key={card.id} value={card.id}>
                      {card.name}
                    </option>
                  ))}
                </optgroup>
              )}
            </select>
          </label>
          <label className="field">
            Categoria (opcional)
            <select name="category" disabled={busy}>
              <option value="">Não comparar com limite</option>
              {categories.map((category) => (
                <option key={category.id} value={category.id}>
                  {category.name}
                </option>
              ))}
            </select>
          </label>
        </div>
        {error && (
          <p role="alert" className="error-text">
            {error}
          </p>
        )}
        <div className="modal-footer">
          <button className="btn primary" disabled={busy}>
            {busy ? 'Calculando…' : 'Simular'}
          </button>
        </div>
      </form>
      {answer && <Answer {...answer} reserveCents={reserveCents} />}
    </Modal>
  )
}

function Answer({
  asked,
  result,
  reserveCents,
}: {
  asked: Asked
  result: PurchaseResult
  reserveCents: number
}) {
  const verdict = purchaseVerdict(result, asked.amountCents, asked.category, reserveCents)
  const withoutIncome = result.months.filter((m) => !m.hasIncome).map((m) => months[m.month - 1].toLowerCase())
  const ends = result.months[result.months.length - 1]
  const beyond = result.lastDate.slice(0, 7) > ends.year + '-' + String(ends.month).padStart(2, '0')
  return (
    <div className="purchase-answer" role="status">
      <div className={'purchase-verdict ' + verdict.tone}>
        {verdict.tone === 'ok' ? <CircleCheck aria-hidden="true" /> : <TriangleAlert aria-hidden="true" />}
        <div>
          <strong>{verdict.title}</strong>
          {verdict.reasons.map((reason) => (
            <p key={reason}>{reason}</p>
          ))}
        </div>
      </div>
      <p className="muted">
        {asked.count === 1
          ? brl(asked.amountCents) + ' em ' + dateLabel(result.firstDate)
          : asked.count + ' vezes de ' + brl(result.installmentCents) + ', a partir de ' + dateLabel(result.firstDate)}
        .
      </p>
      <table className="forecast-days">
        <thead>
          <tr>
            <th scope="col">Mês</th>
            <th scope="col">Parcela</th>
            <th scope="col">Menor saldo</th>
          </tr>
        </thead>
        <tbody>
          {result.months.map((m) => (
            <tr key={m.year + '-' + m.month}>
              <th scope="row">
                {shortMonth(m.month)} {m.year}
              </th>
              <td>{m.installmentCents ? brl(m.installmentCents) : '—'}</td>
              <td className={m.lowestCents < 0 ? 'negative' : ''}>
                {brl(m.lowestCents)}
                {m.lowestCents !== m.lowestBeforeCents && (
                  <small className="purchase-before">antes {brl(m.lowestBeforeCents)}</small>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {reserveCents > 0 && (
        <p className="muted">O menor saldo inclui os {brl(reserveCents)} guardados hoje em reserva, investimentos e metas.</p>
      )}
      {withoutIncome.length > 0 && (
        <p className="notice">
          Sem receitas previstas em {withoutIncome.join(', ').replace(/, ([^,]*)$/, ' e $1')}. Cadastre o salário na
          Visão geral para a simulação ficar completa.
        </p>
      )}
      {beyond && (
        <p className="muted">A tabela mostra 12 meses. A última parcela vence em {dateLabel(result.lastDate)}.</p>
      )}
    </div>
  )
}
