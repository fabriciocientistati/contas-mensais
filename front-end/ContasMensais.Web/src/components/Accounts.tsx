import { useState, useEffect, type FormEvent } from 'react'
import { ArrowRightLeft, Wallet as WalletIcon, Landmark, PiggyBank, Pencil, Plus, Star, Trash2, TrendingUp } from 'lucide-react'
import {
  brl,
  dateLabel,
  defaultWallet,
  errorMessage,
  isSaved,
  mainWallet,
  moneyText,
  moneyToCents,
  type Wallet,
  type Category,
  type ViewProps,
} from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { notify } from '../utils/notify'
import { CategoryIcon } from './CategoryIcon'
import BatchCategories from './BatchCategories'
type Editor =
  | { type: 'carteiras'; wallet?: Wallet }
  | { type: 'categorias'; category?: Category }
  | { type: 'transferencias' }
type Transfer = { id: string; amountCents: number; date: string; fromWalletId: string; toWalletId: string }
const names = { banco: 'Banco', carteira: 'Carteira', reserva: 'Reserva', investimento: 'Investimento' }
const icons = { banco: Landmark, carteira: WalletIcon, reserva: PiggyBank, investimento: TrendingUp }
export function AccountDialog({
  edit,
  onClose,
  summary: s,
  refresh,
  readOnly,
}: ViewProps & { edit: Editor; onClose: () => void }) {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const w = edit.type === 'carteiras' ? edit.wallet : undefined
  const category = edit.type === 'categorias' ? edit.category : undefined
  const current = w ?? category
  const transfer = edit.type === 'transferencias'
  const main = mainWallet(s)
  const [kind, setKind] = useState<Wallet['kind']>(w?.kind ?? 'banco')
  const saved = kind === 'reserva' || kind === 'investimento'
  const isMain = !!w && w.id === main?.id
  // A primeira conta do dia a dia já é a principal, sem precisar marcar.
  const onlyEveryday = !s.wallets.some((x) => !isSaved(x) && x.id !== w?.id)
  const origin = defaultWallet(s)?.id
  const title = transfer
    ? 'Transferir entre contas'
    : (current ? 'Editar ' : 'Nova ') + (edit.type === 'categorias' ? 'categoria' : 'conta financeira')
  async function remove(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!w || busy || readOnly) return
    setError('')
    setBusy(true)
    try {
      await api.post('/carteiras/' + w.id + '/excluir', { requestId, version: w.version })
      refresh()
      onClose()
      notify('Conta financeira excluída.')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || readOnly) return
    const data = Object.fromEntries(new FormData(event.currentTarget))
    const amount = moneyToCents(String(data.amount))
    if (edit.type !== 'categorias' && (!Number.isSafeInteger(amount) || (transfer && amount <= 0)))
      return setError('Confira o valor em reais.')
    if (transfer && data.fromWalletId === data.toWalletId) return setError('Selecione contas diferentes.')
    const input = {
      ...data,
      requestId,
      version: current?.version,
      amount: undefined,
      main: edit.type === 'carteiras' ? data.main === 'on' : undefined,
      openingCents: edit.type === 'carteiras' ? amount : undefined,
      amountCents: transfer ? amount : undefined,
    }
    setError('')
    setBusy(true)
    try {
      if (current) await api.put('/' + edit.type + '/' + current.id, input)
      else await api.post('/' + edit.type, input)
      refresh()
      onClose()
      notify(transfer ? 'Transferência concluída.' : 'Dados salvos.')
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }
  if (confirmDelete && w)
    return (
      <Modal title="Excluir conta financeira" subtitle={w.name} onClose={() => !busy && onClose()}>
        <form onSubmit={remove}>
          <p className="muted">
            Só é possível excluir contas sem lançamentos, transferências ou cartões vinculados.
          </p>
          {w.openingCents !== 0 && (
            <p className="muted">O saldo inicial de {brl(w.openingCents)} sairá do total das contas.</p>
          )}
          {error && (
            <p className="error-text" role="alert">
              {error}
            </p>
          )}
          <div className="modal-footer">
            <button
              type="button"
              className="btn"
              disabled={busy}
              onClick={() => {
                setConfirmDelete(false)
                setError('')
              }}
            >
              Voltar
            </button>
            <button className="btn danger" disabled={readOnly || busy}>
              {busy ? 'Excluindo…' : 'Confirmar exclusão'}
            </button>
          </div>
        </form>
      </Modal>
    )
  return (
    <Modal
      title={title}
      onClose={() => {
        if (!busy) onClose()
      }}
    >
      <form onSubmit={save} onChange={() => setRequestId(crypto.randomUUID())}>
        <div className="form-grid">
          {transfer ? (
            <>
              {['Origem', 'Destino'].map((label, i) => (
                <label key={label} className="field">
                  {label}
                  <select name={i ? 'toWalletId' : 'fromWalletId'} required defaultValue={i ? s.wallets.find((x) => x.id !== origin)?.id : origin}>
                    {s.wallets.map((w) => (
                      <option key={w.id} value={w.id}>
                        {w.name}
                      </option>
                    ))}
                  </select>
                </label>
              ))}
              <label className="field">
                Valor (R$)
                <input name="amount" inputMode="decimal" placeholder="0,00" required />
              </label>
              <label className="field">
                Data
                <input name="date" type="date" max={s.today} defaultValue={s.today} required />
              </label>
              <p className="muted span2">
                Transferir não muda o total das suas contas e fica fora das receitas e despesas.
              </p>
            </>
          ) : (
            <>
              <label className="field">
                Nome
                <input name="name" defaultValue={current?.name} maxLength={80} required />
              </label>
              {edit.type === 'categorias' ? (
                <label className="field">
                  Cor
                  <input name="color" type="color" defaultValue={category?.color ?? '#07866a'} />
                </label>
              ) : (
                <>
                  <label className="field">
                    Tipo
                    <select name="kind" value={kind} onChange={(event) => setKind(event.target.value as Wallet['kind'])}>
                      {Object.entries(names).map(([key, label]) => (
                        <option key={key} value={key}>
                          {label}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="field">
                    Saldo inicial (R$)
                    <input
                      name="amount"
                      inputMode="decimal"
                      required
                      defaultValue={moneyText(w?.openingCents ?? 0)}
                    />
                  </label>
                  <label className="field">
                    Data de abertura
                    <input
                      name="openingDate"
                      type="date"
                      required
                      max={s.today}
                      defaultValue={w?.openingDate ?? s.today}
                    />
                  </label>
                  {saved ? (
                    <p className="notice span2">
                      Fica em <b>Dinheiro guardado</b>.{' '}
                      {isMain && 'Deixa de ser a conta principal. '}O valor não entra no Saldo atual da Visão geral,
                      mas continua no Saldo previsto.
                    </p>
                  ) : isMain || onlyEveryday ? (
                    <p className="notice span2">
                      É a sua <b>conta principal</b>: aparece como Saldo atual na Visão geral.
                      {!onlyEveryday && ' Para trocar, use a opção Conta principal em Contas financeiras.'}
                    </p>
                  ) : (
                    <label className="check span2">
                      <input type="checkbox" name="main" />
                      <span>
                        Usar como conta principal
                        <small>Aparece como Saldo atual na Visão geral e já vem escolhida nos lançamentos.</small>
                      </span>
                    </label>
                  )}
                  <p className="muted span2">
                    Use o saldo anterior à primeira movimentação. Depois que houver movimentações, o saldo
                    inicial e a data ficarão bloqueados.
                  </p>
                </>
              )}
            </>
          )}
        </div>
        {error && (
          <p className="error-text" role="alert">
            {error}
          </p>
        )}
        <div className="modal-footer">
          {w && !readOnly && (
            <button
              type="button"
              className="btn danger"
              disabled={busy}
              onClick={() => {
                setError('')
                setConfirmDelete(true)
              }}
            >
              <Trash2 /> Excluir conta
            </button>
          )}
          <button type="button" className="btn" disabled={busy} onClick={onClose}>
            Voltar
          </button>
          <button className="btn primary" disabled={readOnly || busy}>
            {busy ? 'Salvando…' : transfer ? 'Confirmar transferência' : 'Salvar'}
          </button>
        </div>
      </form>
    </Modal>
  )
}
export default function Accounts(props: ViewProps) {
  const { summary: s, year, month, readOnly } = props
  const [edit, setEdit] = useState<Editor>()
  const [moves, setMoves] = useState<Transfer[]>()
  const [error, setError] = useState('')
  const [choosing, setChoosing] = useState(false)
  const main = mainWallet(s)
  const everyday = s.wallets.filter((w) => !isSaved(w)).sort((x, y) => Number(y === main) - Number(x === main))
  const saved = s.wallets.filter(isSaved)
  const sum = (list: Wallet[]) => list.reduce((total, w) => total + w.balanceCents, 0)
  async function choose(wallet: Wallet) {
    if (choosing || readOnly) return
    setChoosing(true)
    try {
      const { id, name, kind, openingCents, openingDate, version } = wallet
      await api.put('/carteiras/' + id, {
        name, kind, openingCents, openingDate, version, main: true, requestId: crypto.randomUUID(),
      })
      props.refresh()
      notify(name + ' agora é a conta principal.')
    } catch (err) {
      notify(errorMessage(err), 'error')
    } finally {
      setChoosing(false)
    }
  }
  useEffect(() => {
    let active = true
    api
      .get<Transfer[]>('/transferencias', { params: { ano: year, mes: month } })
      .then((r) => {
        if (active) {
          setMoves(r.data)
          setError('')
        }
      })
      .catch((e) => {
        if (active) setError(errorMessage(e))
      })
    return () => {
      active = false
    }
  }, [year, month, s])
  return (
    <div className="stack">
      <section className="panel">
        <div className="panel-head">
          <div>
            <h2>Seu dinheiro hoje</h2>
            <p className="caption">
              Total de <b>{brl(s.balanceCents)}</b> somando todas as contas
            </p>
          </div>
          {!readOnly && (
            <div className="actions">
              {s.wallets.length > 1 && (
                <button className="btn" onClick={() => setEdit({ type: 'transferencias' })}>
                  <ArrowRightLeft />
                  Transferir
                </button>
              )}
              <button className="btn" onClick={() => setEdit({ type: 'carteiras' })}>
                <Plus />
                Nova conta
              </button>
            </div>
          )}
        </div>
        <div className="panel-body wallet-groups">
          {s.wallets.length > 1 && everyday.length > 0 && (
            <div className="main-choice">
              <Star aria-hidden="true" />
              <div>
                <b id="main-wallet">Conta principal</b>
                <small>
                  {everyday.length > 1
                    ? 'É o Saldo atual da Visão geral e já vem escolhida nos lançamentos.'
                    : 'É a sua única conta do dia a dia, por isso já é o Saldo atual da Visão geral.'}
                </small>
              </div>
              {everyday.length > 1 && !readOnly ? (
                <select
                  aria-labelledby="main-wallet"
                  value={main?.id ?? ''}
                  disabled={choosing}
                  onChange={(event) => {
                    const chosen = everyday.find((w) => w.id === event.target.value)
                    if (chosen) void choose(chosen)
                  }}
                >
                  {!main && <option value="">Escolha a conta</option>}
                  {everyday.map((w) => (
                    <option key={w.id} value={w.id}>
                      {w.name}
                    </option>
                  ))}
                </select>
              ) : (
                <strong>{main?.name ?? 'Não definida'}</strong>
              )}
            </div>
          )}
          {[
            { title: 'Dia a dia', hint: 'Recebe e paga as contas', list: everyday },
            { title: 'Dinheiro guardado', hint: 'Reserva e investimentos', list: saved },
          ].map(
            ({ title, hint, list }) =>
              list.length > 0 && (
                <section key={title} aria-label={title}>
                  <div className="wallet-group">
                    <div>
                      <h3>{title}</h3>
                      <p className="caption">{hint}</p>
                    </div>
                    {list.length > 1 && <strong>{brl(sum(list))}</strong>}
                  </div>
                  <div className="wallet-set">
                    {list.map((wallet) => {
                      const Icon = icons[wallet.kind]
                      return (
                        <div key={wallet.id} className={wallet === main ? 'main-wallet' : undefined}>
                          <div>
                            <Icon />
                            <strong>{wallet.name}</strong>
                            {!readOnly && (
                              <button
                                className="icon-btn"
                                aria-label={'Editar ' + wallet.name}
                                onClick={() => setEdit({ type: 'carteiras', wallet })}
                              >
                                <Pencil />
                              </button>
                            )}
                          </div>
                          <strong>{brl(wallet.balanceCents)}</strong>
                          <small>
                            {names[wallet.kind]} · Desde {dateLabel(wallet.openingDate)}
                          </small>
                          {wallet === main && s.wallets.length > 1 && (
                            <p className="main-badge">
                              <Star aria-hidden="true" /> Conta principal
                            </p>
                          )}
                        </div>
                      )
                    })}
                  </div>
                </section>
              ),
          )}
          {!s.wallets.length && <p className="muted">Nenhuma conta financeira cadastrada.</p>}
        </div>
      </section>

      <section className="panel">
        <div className="panel-head">
          <h2>Transferências no mês</h2>
        </div>
        <div className="panel-body">
          {error ? (
            <p role="alert" className="error-text">
              {error}
            </p>
          ) : !moves ? (
            <Loading />
          ) : moves.length ? (
            moves.map((t) => (
              <div className="row" key={t.id}>
                <span>
                  {s.wallets.find((w) => w.id === t.fromWalletId)?.name} →{' '}
                  {s.wallets.find((w) => w.id === t.toWalletId)?.name}
                  <small>{dateLabel(t.date)}</small>
                </span>
                <b>{brl(t.amountCents)}</b>
              </div>
            ))
          ) : (
            <div className="empty">Nenhuma transferência neste período.</div>
          )}
        </div>
      </section>

      {edit && <AccountDialog {...props} edit={edit} onClose={() => setEdit(undefined)} />}
    </div>
  )
}

export function Categories(props: ViewProps) {
  const { summary: s, readOnly } = props
  const [edit, setEdit] = useState<Editor>()
  const [batch, setBatch] = useState(false)
  const other = s.categories.find((c) => c.name.toLocaleLowerCase('pt-BR') === 'outros')
  return (
    <>
      <section className="panel">
        <div className="panel-head">
          <h2>Categorias</h2>
          {!readOnly && (
            <button className="btn small" onClick={() => setEdit({ type: 'categorias' })}>
              <Plus />
              Nova categoria
            </button>
          )}
        </div>
        <div className="panel-body">
          {!readOnly && other && s.categories.length > 1 && (
            <button className="btn" onClick={() => setBatch(true)}>
              Classificar gastos em Outros
            </button>
          )}
          {s.categories.map((category) => (
            <div className="row" key={category.id}>
              <CategoryIcon category={category} />
              <span>{category.name}</span>
              {!readOnly && (
                <button
                  className="icon-btn"
                  aria-label={'Editar ' + category.name}
                  onClick={() => setEdit({ type: 'categorias', category })}
                >
                  <Pencil />
                </button>
              )}
            </div>
          ))}
        </div>
      </section>
      {edit && <AccountDialog {...props} edit={edit} onClose={() => setEdit(undefined)} />}
      {batch && other && <BatchCategories {...props} source={other} close={() => setBatch(false)} />}
    </>
  )
}
