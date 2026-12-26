import { useState, useEffect, useMemo } from 'react'
import { Search, ChevronRight, ChevronLeft, Repeat2, SlidersHorizontal, Plus } from 'lucide-react'
import { brl, dateLabel, errorMessage, statusLabel, type Entry, type ViewProps } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { notify } from '../utils/notify'
import Exchange from '../planning/Exchange'
import { CategoryIcon } from './CategoryIcon'

type Result = { items: Entry[]; total: number; incomeCents: number; expenseCents: number }
type Props = ViewProps & {
  inspect: (e: Entry, quick?: boolean) => void
  initialCategory?: string
  create: () => void
  offline: boolean
}
const pageSize = 20
const empty = { q: '', status: '', kind: '', categoryId: '', walletId: '', paymentMode: '', cardId: '' }
export default function ListaContas(props: Props) {
  const { summary: s, month, year, readOnly, refresh, inspect, create, initialCategory, offline } = props
  const [search, setSearch] = useState('')
  const [filters, setFilters] = useState({
    ...empty,
    categoryId: initialCategory ?? '',
    kind: initialCategory ? 'despesa' : '',
  })
  const [page, setPage] = useState(1)
  const [result, setResult] = useState<Result>()
  const [error, setError] = useState('')
  const [extend, setExtend] = useState(false)
  const [busy, setBusy] = useState(false)
  const [actionError, setActionError] = useState('')
  const [cards, setCards] = useState<{ id: string; name: string }[]>([])
  const [cardOptionsUnavailable, setCardOptionsUnavailable] = useState(false)
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  const params = useMemo(
    () =>
      Object.fromEntries(
        Object.entries({ ...filters, mes: String(month), ano: String(year) }).filter(([, v]) => v),
      ),
    [filters, month, year],
  )
  useEffect(() => {
    if (search.trim() === filters.q) return
    if (offline) return
    const timer = setTimeout(() => {
      setResult(undefined)
      setFilters((f) => ({ ...f, q: search.trim() }))
      setPage(1)
    }, 300)
    return () => clearTimeout(timer)
  }, [search, filters.q, offline])
  useEffect(() => {
    if (offline) return
    let active = true
    api
      .get<Result>('/lancamentos', { params: { ...params, page, pageSize } })
      .then(({ data }) => {
        if (!active) return
        setError('')
        setResult(data)
        if (page > 1 && !data.items.length) setPage(Math.max(1, Math.ceil(data.total / pageSize)))
      })
      .catch((e) => {
        if (active) setError(errorMessage(e))
      })
    return () => {
      active = false
    }
  }, [s, params, page, offline])
  useEffect(() => {
    if (offline) return
    const controller = new AbortController()
    api
      .get<{ id: string; name: string }[]>('/cartoes/opcoes', { signal: controller.signal })
      .then(({ data }) => {
        setCards(data)
        setCardOptionsUnavailable(false)
      })
      .catch(() => {
        if (!controller.signal.aborted) setCardOptionsUnavailable(true)
      })
    return () => controller.abort()
  }, [offline])
  function filter(k: keyof typeof empty, value: string) {
    setPage(1)
    setResult(undefined)
    setFilters((current) => ({
      ...current,
      [k]: value,
      ...(k === 'paymentMode' && value === 'sem-cartao' ? { cardId: '' } : {}),
    }))
  }
  function turn(next: number) {
    setPage(next)
    setResult(undefined)
  }
  async function generate(through: FormDataEntryValue | null) {
    if (readOnly || busy) return
    setBusy(true)
    setActionError('')
    try {
      const { data } = await api.post('/recorrencias/gerar', { requestId, through })
      notify(
        data.generated ? data.generated + ' ocorrência(s) gerada(s).' : 'As recorrências já estão em dia.',
      )
      setExtend(false)
      refresh()
    } catch (e) {
      setActionError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }
  return (
    <section className="panel ledger">
      <div className="panel-head">
        <div>
          <h2>Movimentações</h2>
          <p className="caption">Por data de vencimento</p>
        </div>
        <div className="actions">
          {!readOnly && (
            <button
              className="btn small"
              onClick={() => {
                setActionError('')
                setExtend(true)
                setRequestId(crypto.randomUUID())
              }}
            >
              <Repeat2 />
              Gerar recorrências
            </button>
          )}
          {!offline && <Exchange {...props} filters={params} />}
        </div>
      </div>
      <div className="panel-body">
        <fieldset className="filters" disabled={offline}>
          <label className="search">
            <Search />
            <input
              aria-label="Buscar por descrição"
              placeholder="Buscar lançamento"
              type="search"
              maxLength={180}
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
          </label>
          <select aria-label="Tipo" value={filters.kind} onChange={(e) => filter('kind', e.target.value)}>
            <option value="">Todos os tipos</option>
            <option value="despesa">Despesas</option>
            <option value="receita">Receitas</option>
          </select>
          <select
            aria-label="Forma de compra"
            value={filters.paymentMode}
            onChange={(e) => filter('paymentMode', e.target.value)}
          >
            <option value="">Todas as formas</option>
            <option value="parcelada">Parceladas</option>
            <option value="credito-avista">Crédito à vista</option>
            <option value="sem-cartao">Despesas sem cartão</option>
          </select>
          <select
            aria-label="Cartão"
            value={filters.cardId}
            disabled={filters.paymentMode === 'sem-cartao' || cardOptionsUnavailable}
            onChange={(e) => filter('cardId', e.target.value)}
          >
            <option value="">{cardOptionsUnavailable ? 'Cartões indisponíveis' : 'Todos os cartões'}</option>
            {cards.map(({ id, name }) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </select>
          <select
            aria-label="Situação"
            value={filters.status}
            onChange={(e) => filter('status', e.target.value)}
          >
            <option value="">Todas as situações</option>
            <option value="aberto">Em aberto</option>
            <option value="vencido">Vencidas</option>
            <option value="pago">Liquidadas</option>
            <option value="cancelado">Canceladas</option>
          </select>
          <select
            aria-label="Categoria"
            value={filters.categoryId}
            onChange={(e) => filter('categoryId', e.target.value)}
          >
            <option value="">Categorias</option>
            {s.categories.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </select>
          <select
            aria-label="Conta financeira"
            value={filters.walletId}
            onChange={(e) => filter('walletId', e.target.value)}
          >
            <option value="">Contas financeiras</option>
            {s.wallets.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </select>
          {Object.values(filters).some(Boolean) && (
            <button
              className="link"
              onClick={() => {
                setSearch('')
                setFilters(empty)
                turn(1)
              }}
            >
              <SlidersHorizontal />
              Limpar
            </button>
          )}
        </fieldset>
        {error ? (
          <div role="alert" className="empty">
            {error}
            <button className="btn" onClick={refresh}>
              Tentar novamente
            </button>
          </div>
        ) : !result ? (
          <Loading />
        ) : (
          <>
            <div className="subtotals">
              <span>
                Subtotal do filtro · {result.total} {result.total === 1 ? 'item' : 'itens'}
              </span>
              <span>
                Receitas <b className="positive">{brl(result.incomeCents)}</b>
              </span>
              <span>
                Despesas <b>{brl(result.expenseCents)}</b>
              </span>
            </div>
            {result.items.length ? (
              <>
                <div className="ledger-head">
                  <span>Lançamento</span>
                  <span>Conta financeira</span>
                  <span>Vencimento</span>
                  <span>Situação</span>
                  <span>Valor</span>
                  <span />
                </div>
                {result.items.map((e) => {
                  const cat = s.categories.find((c) => c.id === e.categoryId)
                  const income = e.kind === 'receita'
                  const status = statusLabel(e, s.today)
                  const quick = !e.paidDate && !e.cancelled && !readOnly && !e.cardId
                  return (
                    <div className={'ledger-line' + (e.cancelled ? ' cancelled' : '')} key={e.id}>
                      <button className="due-info" onClick={() => inspect(e)}>
                        <CategoryIcon category={cat} income={income} card={!!e.cardId} />
                        <span>
                          <strong>{e.description}</strong>
                          <small>
                            {cat?.name ?? 'Sem categoria'}
                            {e.cardId ? ' · Cartão' : ''}
                            {e.installmentCount
                              ? ' · ' + e.installment + '/' + e.installmentCount
                              : e.seriesKind
                                ? ' · Recorrente'
                                : ''}
                          </small>
                        </span>
                      </button>
                      <span className="ledger-wallet">
                        {s.wallets.find((w) => w.id === (e.paidWalletId ?? e.walletId))?.name ?? '—'}
                      </span>
                      <span className="ledger-date">{dateLabel(e.dueDate)}</span>
                      <span
                        className={
                          'tag ' +
                          (e.paidDate
                            ? 'green'
                            : status === 'Vencida'
                              ? 'red'
                              : status === 'Hoje'
                                ? 'amber'
                                : '')
                        }
                      >
                        {status}
                      </span>
                      <strong className={income ? 'positive' : ''}>
                        {income ? '+ ' : '− '}
                        {brl(e.amountCents)}
                      </strong>
                      {quick ? (
                        <button className="btn small" onClick={() => inspect(e, true)}>
                          {income ? 'Receber' : 'Pagar'}
                        </button>
                      ) : (
                        <button
                          className="icon-btn"
                          aria-label={'Detalhes de ' + e.description}
                          onClick={() => inspect(e)}
                        >
                          <ChevronRight />
                        </button>
                      )}
                    </div>
                  )
                })}
                <div className="pagination">
                  <span>Cancelados ficam fora dos subtotais.</span>
                  <button
                    className="icon-btn"
                    aria-label="Página anterior"
                    disabled={offline || page === 1}
                    onClick={() => turn(page - 1)}
                  >
                    <ChevronLeft />
                  </button>
                  <span>
                    {page} de {Math.ceil(result.total / pageSize)}
                  </span>
                  <button
                    className="icon-btn"
                    aria-label="Próxima página"
                    disabled={offline || page * pageSize >= result.total}
                    onClick={() => turn(page + 1)}
                  >
                    <ChevronRight />
                  </button>
                </div>
              </>
            ) : (
              <div className="empty">
                Nenhum lançamento encontrado para o período e os filtros atuais.
                {!readOnly && (
                  <button className="btn" onClick={create}>
                    <Plus />
                    Novo lançamento
                  </button>
                )}
              </div>
            )}
          </>
        )}
      </div>
      {extend && (
        <Modal
          title="Gerar recorrências"
          subtitle="Cria apenas ocorrências mensais que ainda faltam, respeitando o fim de cada série."
          onClose={() => setExtend(false)}
        >
          <form
            onSubmit={(ev) => {
              ev.preventDefault()
              generate(new FormData(ev.currentTarget).get('through'))
            }}
          >
            <label className="field">
              Gerar até
              <input
                type="date"
                name="through"
                min={s.today}
                required
                onChange={() => setRequestId(crypto.randomUUID())}
              />
            </label>
            {actionError && (
              <p role="alert" className="error-text">
                {actionError}
              </p>
            )}
            <div className="modal-footer">
              <button className="btn primary" disabled={busy || readOnly}>
                Gerar ocorrências
              </button>
            </div>
          </form>
        </Modal>
      )}
    </section>
  )
}
