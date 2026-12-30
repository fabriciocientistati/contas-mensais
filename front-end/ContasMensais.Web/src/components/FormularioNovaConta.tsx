import { merchantDisplay } from '../merchantDisplay'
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
  Copy,
  X,
} from 'lucide-react'
import api from '../services/api'
import {
  brl,
  dateLabel,
  defaultWallet,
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
import Receipts from './Receipts'
import { notify } from '../utils/notify'
import { boletoDates, boletoKind, boletoSuggestedDate, findBoleto, parseBoleto } from '../documents/boleto'
import { parsePix } from '../documents/pix'
import { pixMessageDetails, suggestCategory } from '../documents/parse'
type Mode = 'new' | 'view' | 'edit' | 'pagar' | 'estornar' | 'cancelar' | 'classificar'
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
type PaymentCodes = { boleto: string | null; pix: string | null }
type Person = { id: string; name: string }
type Responsibility = { userId: string | null; name: string | null; unavailable: boolean }
type Props = ViewProps & {
  entry?: Entry
  quick?: boolean
  onClose: () => void
  cards: () => void
  newWallet: () => void
  household?: boolean
  timeZone?: string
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
  household,
  timeZone,
}: Props) {
  const [mode, setMode] = useState<Mode>(e ? (quick ? 'pagar' : 'view') : 'new')
  const [kind, setKind] = useState<Nature>(e?.kind ?? 'despesa')
  const [series, setSeries] = useState<Series>()
  const [history, setHistory] = useState<History[]>()
  const [people, setPeople] = useState<Person[]>()
  const [responsibility, setResponsibility] = useState<Responsibility>()
  const [assignee, setAssignee] = useState<string>()
  const [peopleError, setPeopleError] = useState(false)
  const [paymentCodes, setPaymentCodes] = useState<PaymentCodes>()
  const [codesError, setCodesError] = useState(false)
  const [manualCode, setManualCode] = useState<'boleto' | 'pix'>()
  const [typedAmount, setAmount] = useState<string>()
  const [typedDescription, setDescription] = useState<string>()
  const [selectedCategory, setCategory] = useState<string>()
  const [typedBoleto, setBoleto] = useState<string>()
  const [typedPix, setPix] = useState<string>()
  const [code, setCode] = useState('')
  const [typingCode, setTypingCode] = useState(false)
  const [repeat, setRepeat] = useState('')
  const [paid, setPaid] = useState(false)
  const [count, setCount] = useState(2)
  const [scope, setScope] = useState('one')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const [conflict, setConflict] = useState(false)
  const period = ym(year, month)
  const [selectedDue, setDue] = useState<string>()
  useEffect(() => {
    if (!household) return
    const controller = new AbortController()
    const config = { signal: controller.signal }
    Promise.all([
      api.get<Person[]>('/financeiro/responsaveis', config),
      e ? api.get<Responsibility>('/lancamentos/' + e.id + '/responsavel', config) : undefined,
    ])
      .then(([members, current]) => {
        if (!controller.signal.aborted) {
          setPeople(members.data)
          setResponsibility(current?.data)
        }
      })
      .catch(() => {
        if (!controller.signal.aborted) setPeopleError(true)
      })
    return () => controller.abort()
  }, [household, e])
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
  useEffect(() => {
    if (!e || e.kind !== 'despesa' || e.cardId || e.paidDate || e.cancelled) return
    const controller = new AbortController()
    api
      .get<PaymentCodes>('/lancamentos/' + e.id + '/codigos-pagamento', { signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) setPaymentCodes(data)
      })
      .catch(() => {
        if (!controller.signal.aborted) setCodesError(true)
      })
    return () => controller.abort()
  }, [e])
  const income = kind === 'receita'
  const registeredBy = history?.find((item) => item.action === 'criação' || item.action === 'importação')
  const paidBy =
    e?.paidDate &&
    history?.filter((item) => item.action === 'pagamento' || item.action === 'recebimento').slice(-1)[0]
  function authorAndTime(item: History) {
    return (
      (item.actorName ?? 'Pessoa não identificada') +
      ' · ' +
      new Intl.DateTimeFormat('pt-BR', { dateStyle: 'short', timeStyle: 'short', timeZone }).format(
        new Date(item.recordedAt),
      )
    )
  }
  const form = mode === 'new' || mode === 'edit'
  const pay = mode === 'pagar'
  const cancel = mode === 'cancelar'
  const split = repeat === 'parcelada'
  const boletoInput = typedBoleto ?? paymentCodes?.boleto ?? ''
  const pixInput = typedPix ?? paymentCodes?.pix ?? ''
  const boleto = !income && boletoInput ? parseBoleto(boletoInput) : undefined
  const pix = !income && pixInput ? parsePix(pixInput) : undefined
  const boletoAmount = boleto?.amountCents
  const pixAmount = pix?.amountCents
  const amountsDisagree = boletoAmount !== undefined && pixAmount !== undefined && boletoAmount !== pixAmount
  const suggestedAmount = split || amountsDisagree ? undefined : (boletoAmount ?? pixAmount)
  const boletoDue = boletoSuggestedDate(boleto?.dueFactor, s.today)
  const pixDetails = pixMessageDetails(pix?.message)
  const suggestedDue = boletoDue || pixDetails.due
  const codeName = boletoKind(boleto) || (pix?.merchant ?? '')
  // Um Pix sem data costuma ser à vista. Na cobrança com vencimento, a data fica só no banco.
  const pixCharge = /\/cobv\//i.test(pix?.code ?? '')
  const assumeToday = !!pix && !boleto && !suggestedDue && !pixCharge
  const description =
    typedDescription ??
    e?.description ??
    (pixDetails.description || codeName)
  const category =
    selectedCategory ??
    e?.categoryId ??
    (!e && (boleto || pix)
      ? suggestCategory(description, s.categories) ||
        suggestCategory(codeName, s.categories)
      : '')
  const amount =
    typedAmount ?? (e ? moneyText(e.amountCents) : suggestedAmount ? moneyText(suggestedAmount) : '')
  const due =
    selectedDue ??
    e?.dueDate ??
    (boleto || pix ? suggestedDue || (assumeToday ? s.today : '') : s.today.startsWith(period) ? s.today : period + '-01')
  const money = moneyToCents(amount)
  const amountChanged = !!e && mode === 'pagar' && money > 0 && money !== e.amountCents
  const dueMismatch =
    suggestedDue && due && due !== suggestedDue && !boletoDates(boleto?.dueFactor).includes(due)
  const title = {
    new: 'Novo lançamento',
    view: 'Detalhes do lançamento',
    edit: 'Editar lançamento',
    pagar: income ? 'Confirmar recebimento' : 'Marcar como paga',
    estornar: income ? 'Desfazer recebimento' : 'Desfazer pagamento',
    cancelar: 'Cancelar lançamento',
    classificar: 'Alterar categoria',
  }[mode]
  function go(next: Mode) {
    setError('')
    setScope('one')
    setAmount(undefined)
    setMode(next)
    setRequestId(crypto.randomUUID())
  }
  const codeError = 'Não reconhecemos este código. Copie de novo o código inteiro do boleto ou do Pix.'
  /** Um código válido sai do campo e vira um item reconhecido. */
  function recognize(text: string) {
    setTypingCode(false)
    if (!text.trim()) return
    const foundPix = parsePix(text)
    const found = foundPix ? undefined : (parseBoleto(text) ?? findBoleto(text))
    if (foundPix) setPix(foundPix.code)
    else if (found) setBoleto(found.line)
    else return
    setCode('')
    setRequestId(crypto.randomUUID())
  }
  function changeCode(text: string) {
    setCode(text)
    setTypingCode(true)
    // Digitando, um número incompleto pode passar na conferência. Só um código colado vale na hora.
    if (text.length - code.length > 20) recognize(text)
  }
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || readOnly) return
    const data = new FormData(event.currentTarget)
    const base = { version: e?.version, scope, requestId }
    const walletId = data.get('wallet') || null
    if (form && (!Number.isFinite(money) || money < 1 || (split && money < count)))
      return setError('Confira o valor. Cada lançamento deve ter pelo menos um centavo.')
    if (pay && !(money > 0)) return setError('Confira o valor. Ele deve ser maior que zero.')
    let codes: PaymentCodes | undefined
    if (form && !income && (!e || paymentCodes)) {
      const line = boleto?.line
      const pixCode = pix?.code
      if (code.trim()) return setError(codeError)
      if (line || pixCode || paymentCodes?.boleto || paymentCodes?.pix)
        codes = { boleto: line ?? null, pix: pixCode ?? null }
    }
    setBusy(true)
    setError('')
    try {
      if (mode === 'classificar' && e?.cardId && e.purchaseId) {
        await api.put('/cartoes/' + e.cardId + '/compras/' + e.purchaseId + '/categoria', {
          requestId,
          entryId: e.id,
          version: e.version,
          categoryId: data.get('category'),
        })
      } else if (form) {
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
          ...(codes ? { paymentCodes: codes } : {}),
          ...(household && !income && assignee !== undefined
            ? { responsibility: { userId: assignee || null } }
            : {}),
        }
        if (e) await api.put('/lancamentos/' + e.id, input)
        else await api.post('/lancamentos', input)
      } else if (e)
        await api.post('/lancamentos/' + e.id + '/' + mode, {
          ...base,
          walletId,
          date: data.get('date') || null,
          ...(pay ? { scope: amountChanged ? scope : 'one' } : {}),
          ...(amountChanged ? { amountCents: money } : {}),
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
          classificar: 'Categoria atualizada e lembrada para as próximas importações.',
        }[mode],
      )
    } catch (err) {
      setError(errorMessage(err))
      if ((err as { response?: { status: number } }).response?.status === 409) setConflict(true)
    } finally {
      setBusy(false)
    }
  }
  async function copyCode(type: 'boleto' | 'pix') {
    const code = paymentCodes?.[type]
    if (!code) return
    try {
      await navigator.clipboard.writeText(code)
      setManualCode(undefined)
      notify(type === 'pix' ? 'Pix copiado.' : 'Linha digitável copiada.')
    } catch {
      setManualCode(type)
    }
  }
  const paymentActions = !income && e && !e.cardId && !e.paidDate && !e.cancelled && (
    <>
      {codesError && <p className="muted span2">Os códigos de pagamento estão indisponíveis no momento.</p>}
      {(paymentCodes?.boleto || paymentCodes?.pix) && (
        <div className="notice span2 payment-actions">
          <p>Pague no app do banco. Depois, registre o pagamento aqui.</p>
          <div className="actions">
            {paymentCodes.boleto && (
              <button type="button" className="btn small" onClick={() => void copyCode('boleto')}>
                <Copy /> Copiar linha digitável
              </button>
            )}
            {paymentCodes.pix && (
              <button type="button" className="btn small" onClick={() => void copyCode('pix')}>
                <Copy /> Copiar Pix
              </button>
            )}
          </div>
          {manualCode && (
            <label className="field">
              Selecione e copie {manualCode === 'pix' ? 'o código Pix' : 'a linha digitável'}
              <textarea
                rows={2}
                readOnly
                value={paymentCodes[manualCode] ?? ''}
                onFocus={(event) => event.currentTarget.select()}
              />
            </label>
          )}
        </div>
      )}
    </>
  )
  const wallet = (
    <label className="field">
      Conta financeira
      <select name="wallet" required={pay || paid} defaultValue={e?.walletId ?? defaultWallet(s)?.id ?? ''}>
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
            <h3>{merchantDisplay(e.description)}</h3>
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
            {merchantDisplay(e.description) !== e.description && (
              <>
                <dt>Descrição original</dt>
                <dd>{e.description}</dd>
              </>
            )}
            <dt>Categoria</dt>
            <dd>{s.categories.find((c) => c.id === e.categoryId)?.name ?? 'Sem categoria'}</dd>
            <dt>Conta financeira</dt>
            <dd>{s.wallets.find((w) => w.id === (e.paidWalletId ?? e.walletId))?.name ?? 'Não definida'}</dd>
            {household && (
              <>
                {!income && !e.cardId && (
                  <>
                    <dt>Responsável</dt>
                    <dd>
                      {peopleError
                        ? 'Indisponível'
                        : !responsibility
                          ? 'Carregando…'
                          : (responsibility.name ??
                            (responsibility.unavailable ? 'Pessoa sem acesso ao espaço' : 'Sem responsável'))}
                    </dd>
                  </>
                )}
                {registeredBy && (
                  <>
                    <dt>Registrada por</dt>
                    <dd>{authorAndTime(registeredBy)}</dd>
                  </>
                )}
                {paidBy && (
                  <>
                    <dt>{income ? 'Recebimento registrado por' : 'Pagamento registrado por'}</dt>
                    <dd>{authorAndTime(paidBy)}</dd>
                  </>
                )}
              </>
            )}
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
          {paymentActions}
          <Receipts entryId={e.id} readOnly={readOnly} />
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
              <>
                {e.purchaseId && !e.cancelled && !readOnly && !!s.categories.length && (
                  <button className="btn" onClick={() => go('classificar')}>
                    <Pencil /> Alterar categoria
                  </button>
                )}
                <button className="btn primary" onClick={cards}>
                  <CreditCard />
                  Ver cartões
                </button>
              </>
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
                    {income ? 'Receber' : 'Marcar como paga'}
                  </button>
                </>
              ))
            )}
          </div>
        </>
      ) : (
        <form onSubmit={submit} onChange={() => setRequestId(crypto.randomUUID())}>
          <div className="form-grid">
            {mode === 'classificar' && e && (
              <>
                <label className="field span2">
                  Categoria
                  <select name="category" defaultValue={e.categoryId ?? ''} required>
                    <option value="">Selecione a categoria</option>
                    {s.categories.map((category) => (
                      <option key={category.id} value={category.id}>
                        {category.name}
                      </option>
                    ))}
                  </select>
                </label>
                <p className="muted span2">
                  A categoria passa a valer para todas as parcelas desta compra e será sugerida nas próximas
                  importações da mesma descrição neste espaço.
                </p>
              </>
            )}
            {form && (
              <>
                <div className="segmented span2" role="group" aria-label="Tipo de lançamento">
                  {(['despesa', 'receita'] as const).map((t) => (
                    <button
                      type="button"
                      key={t}
                      disabled={!!e?.seriesId}
                      aria-pressed={kind === t}
                      onClick={() => {
                        if (kind === t) return
                        setKind(t)
                        setRequestId(crypto.randomUUID())
                      }}
                    >
                      {t === 'despesa' ? <ArrowUpRight /> : <ArrowDownLeft />}
                      {t === 'despesa' ? 'Despesa' : 'Receita'}
                    </button>
                  ))}
                </div>
                {!income && (!e || paymentCodes) && (
                  <div className="span2 payment-code">
                    {!(boleto && pix) && (
                      <label className="field">
                        {boleto ? 'Pix da mesma conta (opcional)' : pix ? 'Boleto da mesma conta (opcional)' : 'Boleto ou Pix (opcional)'}
                        <input
                          name="code"
                          type="text"
                          autoComplete="off"
                          maxLength={1200}
                          placeholder="Cole o código aqui"
                          value={code}
                          onChange={(event) => changeCode(event.target.value)}
                          onBlur={() => recognize(code)}
                          onKeyDown={(event) => {
                            if (event.key !== 'Enter') return
                            event.preventDefault()
                            recognize(code)
                          }}
                        />
                      </label>
                    )}
                    {code.trim() && !typingCode && (
                      <p className="error-text" role="alert">
                        {codeError}
                      </p>
                    )}
                    {(['Boleto', 'Pix'] as const).map((label) => {
                      const cents = label === 'Boleto' ? boletoAmount : pixAmount
                      const date = label === 'Boleto' ? boletoDue : pixDetails.due
                      if (!(label === 'Boleto' ? boleto : pix)) return null
                      return (
                        <div className="code-chip" key={label} role="status">
                          <Check aria-hidden="true" />
                          <span>
                            <b>{label} reconhecido</b>
                            <small>
                              {[
                                label === 'Pix' && pix?.merchant,
                                label === 'Boleto' && boletoKind(boleto),
                                cents ? brl(cents) : 'sem valor',
                                date ? 'vence em ' + dateLabel(date) : 'sem vencimento',
                              ]
                                .filter(Boolean)
                                .join(' · ')}
                            </small>
                          </span>
                          <button
                            type="button"
                            className="icon-btn"
                            aria-label={'Remover ' + label}
                            onClick={() => {
                              if (label === 'Boleto') setBoleto('')
                              else setPix('')
                              setRequestId(crypto.randomUUID())
                            }}
                          >
                            <X />
                          </button>
                        </div>
                      )
                    })}
                    {(boleto || pix) && (repeat || e?.seriesId) && (
                      <p className="muted">
                        O código fica somente {e ? 'nesta ocorrência' : 'na primeira ocorrência'}.
                      </p>
                    )}
                  {amountsDisagree && (
                    <p className="muted" role="status">
                      O boleto e o Pix informam valores diferentes. Escolha o valor da cobrança que
                      você vai pagar.
                    </p>
                  )}
                  {((pixDetails.description && pixDetails.description !== description) ||
                    dueMismatch ||
                    (!split &&
                      ((boletoAmount && boletoAmount !== money) ||
                        (pixAmount && pixAmount !== money)))) && (
                    <div className="actions">
                      {pixDetails.description && pixDetails.description !== description && (
                        <button
                          className="btn small"
                          type="button"
                          onClick={() => {
                            setDescription(pixDetails.description)
                            setRequestId(crypto.randomUUID())
                          }}
                        >
                          Usar mensagem do Pix
                        </button>
                      )}
                      {(['Boleto', 'Pix'] as const).map((label) => {
                        const cents = label === 'Boleto' ? boletoAmount : pixAmount
                        if (split || !cents || cents === money) return null
                        return (
                          <button
                            key={label}
                            className="btn small"
                            type="button"
                            onClick={() => {
                              setAmount(moneyText(cents))
                              setRequestId(crypto.randomUUID())
                            }}
                          >
                            Usar {brl(cents)} do {label}
                          </button>
                        )
                      })}
                      {dueMismatch && (
                        <button
                          className="btn small"
                          type="button"
                          onClick={() => {
                            setDue(suggestedDue)
                            setRequestId(crypto.randomUUID())
                          }}
                        >
                          Usar vencimento {dateLabel(suggestedDue)} do {boletoDue ? 'boleto' : 'Pix'}
                        </button>
                      )}
                    </div>
                  )}
                  </div>
                )}
                <label className="field span2">
                  Descrição
                  <input
                    required
                    maxLength={180}
                    pattern=".*\S.*"
                    name="description"
                    value={description}
                    onChange={(event) => setDescription(event.target.value)}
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
                  {(boleto || pix) && !boletoAmount && !pixAmount && !money && (
                    <small>O código não traz o valor. Informe o valor da cobrança.</small>
                  )}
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
                  {!e && !selectedDue && (assumeToday || ((boleto || pix) && !suggestedDue)) && (
                    <small>
                      {assumeToday
                        ? 'O Pix não traz a data. Colocamos hoje; mude se precisar.'
                        : 'O código não traz a data. Informe o vencimento.'}
                    </small>
                  )}
                </label>
                <label className="field">
                  Categoria
                  <select
                    name="category"
                    value={category}
                    onChange={(event) => setCategory(event.target.value)}
                  >
                    <option value="">Sem categoria</option>
                    {s.categories.map((c) => (
                      <option value={c.id} key={c.id}>
                        {c.name}
                      </option>
                    ))}
                  </select>
                </label>
                <details
                  className="span2 entry-more-options"
                  open={e ? true : undefined}
                  onInvalidCapture={(event) => {
                    event.currentTarget.open = true
                  }}
                >
                  <summary>Mais opções</summary>
                  <div className="form-grid">
                    {wallet}
                    {household &&
                      !income &&
                      (peopleError ? (
                        <p className="muted span2">Não foi possível carregar os responsáveis.</p>
                      ) : (
                        <label className="field">
                          Responsável
                          <select
                            value={assignee ?? responsibility?.userId ?? ''}
                            disabled={!people || busy}
                            onChange={(event) => setAssignee(event.target.value)}
                          >
                            <option value="">
                              {responsibility?.unavailable && assignee === undefined
                                ? 'Pessoa sem acesso ao espaço'
                                : 'Sem responsável'}
                            </option>
                            {people?.map((person) => (
                              <option key={person.id} value={person.id}>
                                {person.name}
                              </option>
                            ))}
                          </select>
                        </label>
                      ))}
                    {form && codesError && (
                      <p className="muted span2">Os códigos de pagamento estão indisponíveis no momento.</p>
                    )}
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
                            <small>
                              Sem data final, geramos mais 12 meses. Amplie o período em Lançamentos.
                            </small>
                          </label>
                        )}
                        <label className="check span2">
                          <input
                            type="checkbox"
                            checked={paid}
                            onChange={(ev) => setPaid(ev.target.checked)}
                          />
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
                  </div>
                </details>
              </>
            )}
            {pay &&
              (s.wallets.length ? (
                <>
                  <label className="field span2">
                    Valor {income ? 'recebido' : 'pago'} (R$)
                    <input
                      required
                      inputMode="decimal"
                      value={amount}
                      onChange={(event) => setAmount(event.target.value)}
                    />
                  </label>
                  {amountChanged && e && (
                    <div className="notice span2" role="status">
                      {brl(Math.abs(money - e.amountCents))} a {money > e.amountCents ? 'mais' : 'menos'} que o
                      previsto.{' '}
                      {e.seriesKind === 'recorrente'
                        ? scope === 'future'
                          ? 'Os próximos meses também passam para ' + brl(money) + '.'
                          : 'Os próximos meses continuam em ' + brl(e.amountCents) + '.'
                        : 'Muda somente este lançamento.'}
                      {e.seriesKind === 'recorrente' && (
                        <label className="check amount-next">
                          <input
                            type="checkbox"
                            checked={scope === 'future'}
                            onChange={(event) => setScope(event.target.checked ? 'future' : 'one')}
                          />
                          Usar este valor também nos próximos meses
                        </label>
                      )}
                    </div>
                  )}
                  {wallet}
                  {paidDate}
                </>
              ) : (
                noWallet
              ))}
            {pay && paymentActions}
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
