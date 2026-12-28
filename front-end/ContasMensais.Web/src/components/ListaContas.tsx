import { useState, useEffect, useMemo } from 'react'
import { Search, ChevronRight, ChevronLeft, SlidersHorizontal, Plus, X } from 'lucide-react'
import { brl, errorMessage, type Entry, type ViewProps } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { notify } from '../utils/notify'
import Exchange from '../planning/Exchange'
import { LedgerEntry, LedgerInvoice, type LedgerRow } from './LedgerRows'
import './ledger.css'

type Result = {
  rows: LedgerRow[]
  groupCount: number
  total: number
  incomeCents: number
  expenseCents: number
}
type LegacyResult = Omit<Result, 'rows' | 'groupCount'> & { items: Entry[] }
type Props = ViewProps & {
  inspect: (e: Entry, quick?: boolean) => void
  initialCategory?: string
  create: () => void
  offline: boolean
}
const pageSize = 20
const empty = { q: '', status: '', kind: '', categoryId: '', walletId: '', paymentMode: '', cardId: '' }
const statuses: Record<string, string> = {
  aberto: 'Em aberto',
  vencido: 'Vencidas',
  pago: 'Liquidadas',
  cancelado: 'Canceladas',
}
const kinds: Record<string, string> = { despesa: 'Despesas', receita: 'Receitas' }
const paymentModes: Record<string, string> = {
  parcelada: 'Parceladas',
  'credito-avista': 'Crédito à vista',
  'sem-cartao': 'Despesas sem cartão',
}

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
  const [advanced, setAdvanced] = useState(false)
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
      .get<Result | LegacyResult>('/lancamentos', { params: { ...params, page, pageSize, grouped: true } })
      .then(({ data }) => {
        if (!active) return
        const view: Result =
          'rows' in data
            ? data
            : {
                ...data,
                groupCount: data.total,
                rows: data.items.map((entry) => ({ ...entry, invoice: false, entry })),
              }
        setError('')
        setResult(view)
        if (page > 1 && !view.rows.length) setPage(Math.max(1, Math.ceil(view.groupCount / pageSize)))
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
  const activeFilters = [
    filters.kind,
    filters.paymentMode,
    filters.cardId,
    filters.categoryId,
    filters.walletId,
  ].filter(Boolean).length
  const chips: [keyof typeof empty, string | undefined][] = [
    ['q', filters.q && 'Busca: ' + filters.q],
    ['status', statuses[filters.status]],
    ['kind', kinds[filters.kind]],
    ['paymentMode', paymentModes[filters.paymentMode]],
    [
      'cardId',
      filters.cardId && (cards.find((card) => card.id === filters.cardId)?.name ?? 'Cartão filtrado'),
    ],
    [
      'categoryId',
      filters.categoryId &&
        (s.categories.find((c) => c.id === filters.categoryId)?.name ?? 'Categoria filtrada'),
    ],
    [
      'walletId',
      filters.walletId && (s.wallets.find((w) => w.id === filters.walletId)?.name ?? 'Conta filtrada'),
    ],
  ]
  function clearFilters() {
    setSearch('')
    setFilters(empty)
    turn(1)
  }
  return (
    <section className="panel ledger">
      <div className="panel-head">
        <div>
          <h2>Movimentações</h2>
          <p className="caption">Por data de vencimento</p>
        </div>
        {!offline && (
          <Exchange
            {...props}
            filters={params}
            generate={() => {
              setActionError('')
              setExtend(true)
              setRequestId(crypto.randomUUID())
            }}
          />
        )}
      </div>
      <div className="panel-body">
        <fieldset className="filters ledger-toolbar" disabled={offline}>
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
          <select
            aria-label="Situação"
            value={filters.status}
            onChange={(e) => filter('status', e.target.value)}
          >
            <option value="">Todas as situações</option>
            {Object.entries(statuses).map(([id, name]) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </select>
          <button type="button" className="btn" onClick={() => setAdvanced(true)}>
            <SlidersHorizontal /> Filtros{activeFilters ? ' (' + activeFilters + ')' : ''}
          </button>
        </fieldset>
        {chips.some(([, label]) => label) && (
          <ul className="ledger-filter-chips" aria-label="Filtros ativos">
            {chips.map(
              ([key, label]) =>
                label && (
                  <li key={key}>
                    <button
                      type="button"
                      disabled={offline}
                      aria-label={'Remover filtro ' + label}
                      onClick={() => {
                        if (key === 'q') setSearch('')
                        filter(key, '')
                      }}
                    >
                      <span>{label}</span>
                      <X aria-hidden="true" />
                    </button>
                  </li>
                ),
            )}
          </ul>
        )}
        {advanced && (
          <Modal title="Filtros de lançamentos" onClose={() => setAdvanced(false)}>
            <fieldset className="filters ledger-advanced" disabled={offline}>
              <select aria-label="Tipo" value={filters.kind} onChange={(e) => filter('kind', e.target.value)}>
                <option value="">Todos os tipos</option>
                {Object.entries(kinds).map(([id, name]) => (
                  <option key={id} value={id}>
                    {name}
                  </option>
                ))}
              </select>
              <select
                aria-label="Forma de compra"
                value={filters.paymentMode}
                onChange={(e) => filter('paymentMode', e.target.value)}
              >
                <option value="">Todas as formas</option>
                {Object.entries(paymentModes).map(([id, name]) => (
                  <option key={id} value={id}>
                    {name}
                  </option>
                ))}
              </select>
              <select
                aria-label="Cartão"
                value={filters.cardId}
                disabled={filters.paymentMode === 'sem-cartao' || cardOptionsUnavailable}
                onChange={(e) => filter('cardId', e.target.value)}
              >
                <option value="">
                  {cardOptionsUnavailable ? 'Cartões indisponíveis' : 'Todos os cartões'}
                </option>
                {cards.map(({ id, name }) => (
                  <option key={id} value={id}>
                    {name}
                  </option>
                ))}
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
            </fieldset>
            <div className="modal-footer">
              <button className="btn" onClick={clearFilters}>
                Limpar filtros
              </button>
              <button className="btn primary" onClick={() => setAdvanced(false)}>
                Concluir
              </button>
            </div>
          </Modal>
        )}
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
            {result.rows.length ? (
              <>
                {result.rows.map((row) =>
                  row.invoice ? (
                    <LedgerInvoice
                      key={row.id + row.dueDate}
                      invoice={row}
                      filters={params}
                      summary={s}
                      inspect={inspect}
                      readOnly={readOnly}
                      offline={offline}
                    />
                  ) : (
                    <LedgerEntry
                      key={row.id}
                      entry={row.entry}
                      summary={s}
                      inspect={inspect}
                      readOnly={readOnly}
                    />
                  ),
                )}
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
                    {page} de {Math.ceil(result.groupCount / pageSize)}
                  </span>
                  <button
                    className="icon-btn"
                    aria-label="Próxima página"
                    disabled={offline || page * pageSize >= result.groupCount}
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
