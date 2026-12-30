import { useEffect, useState, type FormEvent } from 'react'
import { Plus } from 'lucide-react'
import {
  brl,
  dateLabel,
  defaultWallet,
  errorMessage,
  incomeCategory,
  moneyToCents,
  months,
  nextOccurrence,
  ym,
  type Entry,
  type ViewProps,
} from '../finance'
import { useSubmission } from '../planning/useSubmission'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import './expected-income.css'

type Props = Pick<ViewProps, 'summary' | 'year' | 'month' | 'refresh' | 'readOnly'> & {
  hidden?: boolean
  inspect: (entry: Entry, quick?: boolean) => void
  onClose: () => void
}

export default function ExpectedIncome({
  summary: s,
  year,
  month,
  refresh,
  readOnly,
  hidden,
  inspect,
  onClose,
}: Props) {
  const [items, setItems] = useState<Entry[]>()
  const [loadError, setLoadError] = useState('')
  const [adding, setAdding] = useState(false)
  const [amount, setAmount] = useState('')
  const [description, setDescription] = useState('Salário')
  const [day, setDay] = useState('5')
  const [monthly, setMonthly] = useState(true)
  const { save, pending, error, setError } = useSubmission(() => {
    refresh()
    onClose()
  })
  useEffect(() => {
    const controller = new AbortController()
    api
      .get<{ items: Entry[] }>('/lancamentos', {
        params: { ano: year, mes: month, kind: 'receita', includeCancelled: false, pageSize: 200 },
        signal: controller.signal,
      })
      .then(({ data }) => {
        if (!controller.signal.aborted) setItems(data.items)
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setLoadError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [year, month])

  const start = ym(year, month) + '-01'
  const dayNumber = Number(day)
  // Nunca começa no passado: uma receita vencida entraria na previsão como dinheiro de hoje.
  const first = nextOccurrence(start > s.today ? start : s.today, dayNumber)
  const cents = moneyToCents(amount)
  const category = incomeCategory(description, s.categories)
  const value = (n: number) => (hidden ? '••••••' : brl(n))
  const form = !readOnly && !!items && (adding || !items.length)

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending || readOnly) return
    if (!(cents > 0)) return setError('Informe o valor que cai na conta.')
    const data = new FormData(event.currentTarget)
    if (!description.trim()) return setError('Informe de onde vem a receita.')
    void save(
      '/lancamentos',
      {
        kind: 'receita',
        description: description.trim(),
        amountCents: cents,
        dueDate: first,
        walletId: String(data.get('wallet') ?? '') || null,
        categoryId: category?.id ?? null,
        ...(monthly ? { seriesKind: 'recorrente', anchorDay: dayNumber } : {}),
      },
      'Receita prevista adicionada.',
    )
  }

  return (
    <Modal
      title={form ? 'Adicionar receita prevista' : 'Receitas de ' + months[month - 1].toLowerCase()}
      subtitle={
        form
          ? 'Salário, aposentadoria, aluguel recebido e outras entradas. O saldo só muda quando você confirmar o recebimento.'
          : undefined
      }
      onClose={() => !pending && onClose()}
    >
      {loadError ? (
        <p className="error-text" role="alert">
          {loadError}
        </p>
      ) : !items ? (
        <Loading />
      ) : form ? (
        <form onSubmit={submit}>
          <div className="form-grid">
            <label className="field span2">
              De onde vem
              <input
                value={description}
                onChange={(event) => setDescription(event.target.value)}
                placeholder="Ex. Salário, Extra, Aluguel"
                maxLength={180}
                required
              />
            </label>
            <label className="field">
              Valor líquido (R$)
              <input
                inputMode="decimal"
                placeholder="0,00"
                required
                data-focus
                value={amount}
                onChange={(event) => setAmount(event.target.value)}
              />
            </label>
            <label className="field">
              Quando recebe
              <select value={day} onChange={(event) => setDay(event.target.value)}>
                <option value="31">Último dia do mês</option>
                {Array.from({ length: 30 }, (_, i) => (
                  <option key={i} value={i + 1}>
                    Dia {i + 1}
                  </option>
                ))}
              </select>
            </label>
            {s.wallets.length > 1 ? (
              <label className="field span2">
                Conta que recebe
                <select name="wallet" defaultValue={defaultWallet(s)?.id}>
                  {s.wallets.map((w) => (
                    <option key={w.id} value={w.id}>
                      {w.name}
                    </option>
                  ))}
                </select>
              </label>
            ) : (
              <input type="hidden" name="wallet" value={defaultWallet(s)?.id ?? ''} />
            )}
            <label className="check span2">
              <input
                type="checkbox"
                checked={monthly}
                onChange={(event) => setMonthly(event.target.checked)}
              />
              Repetir todo mês
            </label>
          </div>
          <p className="p-notice income-preview" role="status">
            {cents > 0 ? brl(cents) + ' em ' : 'Entra em '}
            {dateLabel(first)}
            {!monthly
              ? '.'
              : dayNumber === 31
                ? ' e depois no último dia de cada mês.'
                : ' e depois todo dia ' + dayNumber + '.'}
            {category && ' Categoria: ' + category.name + '.'}
          </p>
          {error && (
            <p className="error-text" role="alert">
              {error}
            </p>
          )}
          <div className="modal-footer">
            <button
              className="btn"
              type="button"
              disabled={pending}
              onClick={() => (items.length ? setAdding(false) : onClose())}
            >
              {items.length ? 'Voltar' : 'Cancelar'}
            </button>
            <button className="btn primary" disabled={pending}>
              {pending ? 'Salvando…' : 'Adicionar receita'}
            </button>
          </div>
        </form>
      ) : (
        <>
          {!items.length && <div className="empty">Nenhuma receita prevista neste mês.</div>}
          <ul className="income-list">
            {items.map((item) => (
              <li key={item.id}>
                <button type="button" className="income-open" onClick={() => inspect(item)}>
                  <b>{item.description}</b>
                  <small>
                    {item.paidDate
                      ? 'Recebida em ' + dateLabel(item.paidDate).slice(0, 5)
                      : (item.dueDate < s.today ? 'Não confirmada, prevista para ' : 'Prevista para ') +
                        dateLabel(item.dueDate).slice(0, 5)}
                    {item.seriesKind === 'recorrente' && ' · todo mês'}
                  </small>
                </button>
                <strong className="positive">{value(item.amountCents)}</strong>
                {!readOnly && !item.paidDate && (
                  // Também antes da data, porque o pagamento pode ser antecipado.
                  <button type="button" className="btn small" onClick={() => inspect(item, true)}>
                    Recebi
                  </button>
                )}
              </li>
            ))}
          </ul>
          {!readOnly && (
            <div className="modal-footer">
              <button className="btn" onClick={() => setAdding(true)}>
                <Plus /> Adicionar receita
              </button>
            </div>
          )}
        </>
      )}
    </Modal>
  )
}
