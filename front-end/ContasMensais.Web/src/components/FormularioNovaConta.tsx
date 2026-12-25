import { useEffect, useState, type FormEvent } from 'react'
import {
  ArrowUpRight,
  ArrowDownLeft,
  Check,
  Pencil,
  Ban,
  Undo2,
  CalendarDays,
  CreditCard,
} from 'lucide-react'
import api from '../services/api'
import {
  brl,
  dateLabel,
  errorMessage,
  moneyText,
  moneyToCents,
  statusLabel,
  ym,
  type Nature,
  type ViewProps,
  type Entry,
} from '../finance'
import { Modal, Loading } from '../ui'
import { notify } from '../utils/notify'
type Mode = 'new' | 'view' | 'edit' | 'pagar' | 'estornar' | 'cancelar'
type History = {
  actorName?: string
  action: string
  date: string
  description: string
  amountCents: number
  deltaCents: number
  version: number
  recordedAt: string
}
type Series = {
  remainingCents: number
  pendingCount: number
  paidCount: number
  futureCount: number
  lastDueDate: string
}
type Props = ViewProps & {
  entry?: Entry
  quick?: boolean
  onClose: () => void
  cards: () => void
  newWallet: () => void
}
export default function FormularioNovaConta({
  entry: e,
  quick,
  onClose,
  cards,
  newWallet,
  summary: s,
  year,
  month,
  readOnly,
  refresh,
}: Props) {
  const [mode, setMode] = useState<Mode>(e ? (quick ? 'pagar' : 'view') : 'new')
  const [kind, setKind] = useState<Nature>(e?.kind ?? 'despesa')
  const [series, setSeries] = useState<Series>()
  const [history, setHistory] = useState<History[]>()
  const [amount, setAmount] = useState(e ? moneyText(e.amountCents) : '')
  const [repeat, setRepeat] = useState('')
  const [paid, setPaid] = useState(false)
  const [count, setCount] = useState(2)
  const [scope, setScope] = useState('one')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const [conflict, setConflict] = useState(false)
  const period = ym(year, month)
  const [due, setDue] = useState(e?.dueDate ?? (s.today.startsWith(period) ? s.today : period + '-01'))
  useEffect(() => {
    if (!e) return
    let active = true
    Promise.all([
      api.get<History[]>('/lancamentos/' + e.id + '/historico'),
      api.get<Series>('/lancamentos/' + e.id + '/serie'),
    ])
      .then(([h, p]) => {
        if (active) {
          setHistory(h.data)
          setSeries(p.data)
        }
      })
      .catch((err) => {
        if (active) setError(errorMessage(err))
      })
    return () => {
      active = false
    }
  }, [e])
  const money = moneyToCents(amount)
  const income = kind === 'receita'
  const form = mode === 'new' || mode === 'edit'
  const pay = mode === 'pagar'
  const cancel = mode === 'cancelar'
  const split = repeat === 'parcelada'
  const title = {
    new: 'Novo lançamento',
    view: 'Detalhes do lançamento',
    edit: 'Editar lançamento',
    pagar: income ? 'Confirmar recebimento' : 'Confirmar pagamento',
    estornar: income ? 'Desfazer recebimento' : 'Desfazer pagamento',
    cancelar: 'Cancelar lançamento',
  }[mode]
  function go(next: Mode) {
    setError('')
    setScope('one')
    setMode(next)
    setRequestId(crypto.randomUUID())
  }
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || readOnly) return
    const data = new FormData(event.currentTarget)
    const base = { version: e?.version, scope, requestId }
    const walletId = data.get('wallet') || null
    if (form && (!Number.isFinite(money) || money < 1 || (split && money < count)))
      return setError('Confira o valor. Cada lançamento deve ter pelo menos um centavo.')
    setBusy(true)
    setError('')
    try {
      if (form) {
        const input = {
          ...base,
          description: data.get('description'),
          kind,
          amountCents: money,
          dueDate: due,
          competence: data.get('competence') || null,
          walletId,
          categoryId: data.get('category') || null,
          paidDate: paid ? data.get('date') : null,
          seriesKind: repeat || null,
          count: split ? count : null,
          endDate: data.get('end') || null,
        }
        if (e) await api.put('/lancamentos/' + e.id, input)
        else await api.post('/lancamentos', input)
      } else if (e)
        await api.post('/lancamentos/' + e.id + '/' + mode, {
          ...base,
          walletId,
          date: data.get('date') || null,
        })
      refresh()
      onClose()
      notify(
        {
          new: 'Lançamento criado.',
          view: '',
          edit: 'Lançamento atualizado.',
          pagar: income ? 'Recebimento registrado.' : 'Pagamento registrado.',
          estornar: 'Estorno registrado.',
          cancelar: 'Lançamento cancelado.',
        }[mode],
      )
    } catch (err) {
      setError(errorMessage(err))
      if ((err as { response?: { status: number } }).response?.status === 409) setConflict(true)
    } finally {
      setBusy(false)
    }
  }
  const wallet = (
    <label className="field">
      Conta financeira
      <select name="wallet" required={pay || paid} defaultValue={e?.walletId ?? s.wallets[0]?.id ?? ''}>
        <option value="">Sem conta definida</option>
        {s.wallets.map((w) => (
          <option key={w.id} value={w.id}>
            {w.name}
          </option>
        ))}
      </select>
    </label>
  )
  const paidDate = (
    <label className="field">
      Data do {income ? 'recebimento' : 'pagamento'}
      <input name="date" type="date" required max={s.today} defaultValue={s.today} />
    </label>
  )
  const noWallet = (
    <div className="notice span2">
      Você precisa de uma conta financeira para registrar a movimentação.{' '}
      <button type="button" className="link" onClick={newWallet}>
        Adicionar conta
      </button>
    </div>
  )
  const scopeControl = e?.seriesId && (cancel || mode === 'edit') && (
    <div className="span2 notice">
      <label className="field">
        Aplicar alteração a
        <select value={scope} onChange={(ev) => setScope(ev.target.value)}>
          <option value="one">Somente esta ocorrência</option>
          <option value="future">Esta e as próximas em aberto</option>
        </select>
      </label>
      {scope === 'future' && series && (
        <p>
          {series.futureCount}{' '}
          {series.futureCount === 1 ? 'ocorrência em aberto já gerada' : 'ocorrências em aberto já geradas'}
          {e.seriesKind === 'recorrente' ? ' e as repetições futuras' : ''}. Pagamentos e recebimentos
          anteriores ficam preservados.
        </p>
      )}
    </div>
  )
  return (
    <Modal
      title={title}
      onClose={() => {
        if (!busy) onClose()
      }}
    >
      {e && !form && (
        <div className="entry-summary">
          <div>
            <h3>{e.description}</h3>
            <span className="caption">
              {income ? 'Receita' : 'Despesa'} · {dateLabel(e.dueDate)} · {statusLabel(e, s.today)}
            </span>
          </div>
          <strong className={income ? 'positive' : ''}>{brl(e.amountCents)}</strong>
        </div>
      )}
      {mode === 'view' && e ? (
        <>
          <dl className="facts">
            <dt>Categoria</dt>
            <dd>{s.categories.find((c) => c.id === e.categoryId)?.name ?? 'Sem categoria'}</dd>
            <dt>Conta financeira</dt>
            <dd>{s.wallets.find((w) => w.id === (e.paidWalletId ?? e.walletId))?.name ?? 'Não definida'}</dd>
            {e.paidDate && (
              <>
                <dt>{income ? 'Recebida em' : 'Paga em'}</dt>
                <dd>{dateLabel(e.paidDate)}</dd>
              </>
            )}
            {e.competence && (
              <>
                <dt>Competência</dt>
                <dd>{dateLabel(e.competence)}</dd>
              </>
            )}
            {e.installmentCount && (
              <>
                <dt>Parcela</dt>
                <dd>
                  {e.installment} de {e.installmentCount}
                </dd>
              </>
            )}
            {e.contractCents && (
              <>
                <dt>Valor contratado</dt>
                <dd>{brl(e.contractCents)}</dd>
              </>
            )}
            {(e.seriesId || e.purchaseId) && series && (
              <>
                <dt>
                  {e.seriesKind === 'recorrente'
                    ? 'Recorrências geradas em aberto'
                    : 'Saldo pendente da compra'}
                </dt>
                <dd>{brl(series.remainingCents)}</dd>
                <dt>Último vencimento gerado</dt>
                <dd>{dateLabel(series.lastDueDate)}</dd>
              </>
            )}
          </dl>
          {error && <p className="error-text">{error}</p>}
          {history ? (
            <details>
              <summary>Histórico ({history.length})</summary>
              {history.map((h) => (
                <div key={h.version} className="row">
                  <span>
                    {dateLabel(h.date)} · {h.action}
                    <small>
                      {h.actorName && h.actorName + ' · '}
                      {h.description}
                    </small>
                  </span>
                  <b>{brl(h.amountCents)}</b>
                </div>
              ))}
            </details>
          ) : (
            !error && <Loading />
          )}
          <div className="modal-footer">
            {e.cardId ? (
              <button className="btn primary" onClick={cards}>
                <CreditCard />
                Ver cartões
              </button>
            ) : (
              !e.cancelled &&
              !readOnly &&
              (e.paidDate ? (
                <button className="btn" onClick={() => go('estornar')}>
                  <Undo2 />
                  Desfazer {income ? 'recebimento' : 'pagamento'}
                </button>
              ) : (
                <>
                  <button className="btn danger" onClick={() => go('cancelar')}>
                    <Ban />
                    Cancelar
                  </button>
                  <button className="btn" onClick={() => go('edit')}>
                    <Pencil />
                    Editar
                  </button>
                  <button className="btn primary" onClick={() => go('pagar')}>
                    <Check />
                    {income ? 'Receber' : 'Pagar'}
                  </button>
                </>
              ))
            )}
          </div>
        </>
      ) : (
        <form onSubmit={submit} onChange={() => setRequestId(crypto.randomUUID())}>
          <div className="form-grid">
            {form && (
              <>
                <div className="segmented span2">
                  {(['despesa', 'receita'] as const).map((t) => (
                    <button
                      type="button"
                      key={t}
                      disabled={!!e?.seriesId}
                      aria-pressed={kind === t}
                      onClick={() => setKind(t)}
                    >
                      {t === 'despesa' ? <ArrowUpRight /> : <ArrowDownLeft />}
                      {t === 'despesa' ? 'Despesa' : 'Receita'}
                    </button>
                  ))}
                </div>
                <label className="field span2">
                  Descrição
                  <input
                    required
                    maxLength={180}
                    pattern=".*\S.*"
                    name="description"
                    defaultValue={e?.description}
                    placeholder={income ? 'Ex. Salário' : 'Ex. Energia elétrica'}
                  />
                </label>
                <label className="field">
                  {split ? 'Valor total' : e?.installmentCount ? 'Valor da parcela' : 'Valor'} (R$)
                  <input
                    required
                    value={amount}
                    inputMode="decimal"
                    placeholder="0,00"
                    onChange={(event) => setAmount(event.target.value)}
                  />
                </label>
                <label className="field">
                  {income ? 'Data prevista' : 'Vencimento'}
                  <input
                    type="date"
                    required
                    min="1900-01-01"
                    max="2199-12-31"
                    value={due}
                    onChange={(event) => setDue(event.target.value)}
                  />
                </label>
                <label className="field">
                  Categoria
                  <select name="category" defaultValue={e?.categoryId ?? ''}>
                    <option value="">Sem categoria</option>
                    {s.categories.map((c) => (
                      <option value={c.id} key={c.id}>
                        {c.name}
                      </option>
                    ))}
                  </select>
                </label>
                {wallet}
                {!e && (
                  <>
                    <label className="field span2">
                      Repetição
                      <select value={repeat} onChange={(event) => setRepeat(event.target.value)}>
                        <option value="">Uma vez</option>
                        <option value="parcelada">Parcelar o valor total</option>
                        <option value="recorrente">Repetir o valor todo mês</option>
                      </select>
                    </label>
                    {split && (
                      <>
                        <label className="field">
                          Número de parcelas
                          <input
                            type="number"
                            required
                            min={2}
                            max={360}
                            value={count || ''}
                            onChange={(event) => setCount(Number(event.target.value))}
                          />
                        </label>
                        <div className="notice">
                          {money >= count && count >= 2 ? (
                            <>
                              {money % count === 0
                                ? count + ' parcelas de ' + brl(money / count) + '. '
                                : (money % count) +
                                  ' × ' +
                                  brl(Math.ceil(money / count)) +
                                  ' e ' +
                                  (count - (money % count)) +
                                  ' × ' +
                                  brl(Math.floor(money / count)) +
                                  '. '}
                              {money % count === 0
                                ? ''
                                : money % count === 1
                                  ? 'A primeira inclui o centavo restante.'
                                  : 'As primeiras ' + (money % count) + ' incluem um centavo a mais.'}
                            </>
                          ) : (
                            'Informe o total da compra.'
                          )}
                        </div>
                      </>
                    )}
                    {repeat === 'recorrente' && (
                      <label className="field span2">
                        Repetir até (opcional)
                        <input type="date" name="end" min={due} />
                        <small>Sem data final, geramos mais 12 meses. Amplie o período em Lançamentos.</small>
                      </label>
                    )}
                    <label className="check span2">
                      <input type="checkbox" checked={paid} onChange={(ev) => setPaid(ev.target.checked)} />
                      {repeat ? 'Primeira ocorrência já ' : 'Já '}
                      {income ? 'recebida' : 'paga'}
                    </label>
                    {paid && (s.wallets.length ? paidDate : noWallet)}
                  </>
                )}
                <details className="span2" open={!!e?.competence}>
                  <summary>
                    <CalendarDays />
                    Competência opcional
                  </summary>
                  <label className="field">
                    Data de referência
                    <input name="competence" type="date" defaultValue={e?.competence ?? ''} />
                  </label>
                </details>
              </>
            )}
            {pay &&
              (s.wallets.length ? (
                <>
                  {wallet}
                  {paidDate}
                </>
              ) : (
                noWallet
              ))}
            {mode === 'estornar' && e && (
              <>
                <p className="span2 muted">
                  O valor será revertido na conta de origem. O lançamento voltará a ficar em aberto e o
                  histórico será mantido.
                </p>
                <label className="field span2">
                  Data do estorno
                  <input
                    name="date"
                    type="date"
                    required
                    min={e.paidDate ?? undefined}
                    max={s.today}
                    defaultValue={s.today}
                  />
                </label>
              </>
            )}
            {cancel && (
              <p className="span2 muted">
                O lançamento ficará no histórico como cancelado e sairá das projeções. Essa ação é definitiva.
              </p>
            )}
            {scopeControl}
          </div>
          {error && (
            <p className="error-text" role="alert">
              {error}
            </p>
          )}
          <div className="modal-footer">
            <button
              type="button"
              disabled={busy}
              className="btn"
              onClick={() => (e && !quick && !conflict ? go('view') : onClose())}
            >
              Voltar
            </button>
            {conflict ? (
              <button
                type="button"
                className="btn"
                onClick={() => {
                  onClose()
                  refresh()
                }}
              >
                Atualizar dados
              </button>
            ) : (
              <button
                disabled={
                  busy || readOnly || ((pay || paid) && !s.wallets.length) || (scope === 'future' && !series)
                }
                className={'btn ' + (cancel ? 'danger' : 'primary')}
              >
                {busy ? 'Salvando…' : form ? 'Salvar lançamento' : title}
              </button>
            )}
          </div>
        </form>
      )}
    </Modal>
  )
}
