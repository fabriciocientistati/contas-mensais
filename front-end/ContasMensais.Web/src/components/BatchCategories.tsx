import { useEffect, useState, type FormEvent } from 'react'
import { brl, dateLabel, errorMessage, ym, type Category, type Entry, type ViewProps } from '../finance'
import { merchantDisplay } from '../merchantDisplay'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import { notify } from '../utils/notify'
import './batch-categories.css'

const pageSize = 20
type Result = { items: Entry[]; total: number }

export default function BatchCategories({
  source,
  close,
  summary,
  year,
  month,
  refresh,
}: ViewProps & {
  source: Category
  close: () => void
}) {
  const [period, setPeriod] = useState(() => ym(year, month))
  const [periodYear, periodMonth] = period.split('-').map(Number)
  const [search, setSearch] = useState('')
  const [query, setQuery] = useState('')
  const [page, setPage] = useState(1)
  const [result, setResult] = useState<Result>()
  const [selected, setSelected] = useState<string[]>([])
  const [category, setCategory] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const [revision, setRevision] = useState(0)
  const [requestId, setRequestId] = useState(() => crypto.randomUUID())
  useEffect(() => {
    if (search.trim() === query) return
    const timer = window.setTimeout(() => {
      setQuery(search.trim())
      setPage(1)
      setResult(undefined)
      setSelected([])
    }, 250)
    return () => window.clearTimeout(timer)
  }, [search, query])
  useEffect(() => {
    const controller = new AbortController()
    api
      .get<Result>('/lancamentos', {
        signal: controller.signal,
        params: {
          ano: periodYear,
          mes: periodMonth,
          categoryId: source.id,
          kind: 'despesa',
          includeCancelled: false,
          q: query,
          page,
          pageSize,
        },
      })
      .then(({ data }) => {
        if (!controller.signal.aborted) {
          const last = Math.max(1, Math.ceil(data.total / pageSize))
          if (page > last) setPage(last)
          else setResult(data)
        }
      })
      .catch((reason: unknown) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [periodYear, periodMonth, source.id, query, page, revision])

  const eligible = result?.items.filter((entry) => !entry.cancelled) ?? []
  const all = eligible.length > 0 && eligible.every((entry) => selected.includes(entry.id))
  function select(ids: string[]) {
    setSelected(ids)
    setRequestId(crypto.randomUUID())
  }
  function reload(next = page) {
    setPage(next)
    setResult(undefined)
    select([])
    setError('')
    setRevision((value) => value + 1)
  }
  async function save(event: FormEvent) {
    event.preventDefault()
    if (!category || !selected.length || busy || search.trim() !== query) return
    setBusy(true)
    setError('')
    try {
      const items = eligible
        .filter((entry) => selected.includes(entry.id))
        .map(({ id, version }) => ({ id, version }))
      const { data } = await api.post<{ updated: number }>('/lancamentos/classificar', {
        requestId,
        categoryId: category,
        items,
      })
      notify(
        data.updated === 1 ? 'Um lançamento classificado.' : data.updated + ' lançamentos classificados.',
      )
      reload()
      refresh()
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setBusy(false)
    }
  }
  return (
    <Modal
      title="Classificar gastos em Outros"
      wide
      onClose={() => {
        if (!busy) close()
      }}
    >
      <form onSubmit={save}>
        <div className="form-grid">
          <label className="field">
            Mês dos lançamentos
            <input
              type="month"
              value={period}
              disabled={busy}
              onChange={(event) => {
                if (!event.target.value) return
                setPeriod(event.target.value)
                reload(1)
              }}
            />
          </label>
          <label className="field">
            Buscar por descrição
            <input
              type="search"
              maxLength={180}
              value={search}
              disabled={busy}
              onChange={(event) => setSearch(event.target.value)}
            />
          </label>
          <label className="field">
            Categoria de destino
            <select
              value={category}
              required
              disabled={busy}
              onChange={(event) => {
                setCategory(event.target.value)
                setRequestId(crypto.randomUUID())
              }}
            >
              <option value="">Selecione</option>
              {summary.categories
                .filter((item) => item.name.toLocaleLowerCase('pt-BR') !== 'outros')
                .map((item) => (
                  <option key={item.id} value={item.id}>
                    {item.name}
                  </option>
                ))}
            </select>
          </label>
        </div>
        {!result && !error && <Loading />}
        {result &&
          (eligible.length ? (
            <>
              <label className="check">
                <input
                  type="checkbox"
                  checked={all}
                  disabled={busy}
                  onChange={() => select(all ? [] : eligible.map((e) => e.id))}
                />
                Selecionar esta página
              </label>
              <div className="batch-category-list">
                {eligible.map((entry) => (
                  <label className="check batch-category-row" key={entry.id}>
                    <input
                      type="checkbox"
                      checked={selected.includes(entry.id)}
                      disabled={busy}
                      onChange={() =>
                        select(
                          selected.includes(entry.id)
                            ? selected.filter((id) => id !== entry.id)
                            : [...selected, entry.id],
                        )
                      }
                    />
                    <span>
                      {merchantDisplay(entry.description)} <small>{dateLabel(entry.dueDate)}</small>
                    </span>
                    <strong>{brl(entry.amountCents)}</strong>
                  </label>
                ))}
              </div>
            </>
          ) : (
            <p className="empty">Nenhuma despesa disponível para classificar nesta página.</p>
          ))}
        {result && result.total > pageSize && (
          <div className="ledger-invoice-pagination">
            <button
              type="button"
              className="btn small"
              disabled={busy || page === 1}
              onClick={() => reload(page - 1)}
            >
              Anterior
            </button>
            <span>
              Página {page} de {Math.ceil(result.total / pageSize)}
            </span>
            <button
              type="button"
              className="btn small"
              disabled={busy || page * pageSize >= result.total}
              onClick={() => reload(page + 1)}
            >
              Próxima
            </button>
          </div>
        )}
        <p className="caption">Todas as parcelas da compra recebem a categoria, inclusive as já pagas.</p>
        {error && (
          <p className="error-text" role="alert">
            {error}{' '}
            <button className="link" type="button" onClick={() => reload()}>
              Atualizar lista
            </button>
          </p>
        )}
        <div className="modal-footer">
          <button type="button" className="btn" onClick={close} disabled={busy}>
            Fechar
          </button>
          <button
            className="btn primary"
            disabled={busy || !selected.length || !category || search.trim() !== query}
          >
            {busy
              ? 'Classificando…'
              : `Classificar ${selected.length} ${selected.length === 1 ? 'lançamento' : 'lançamentos'}`}
          </button>
        </div>
      </form>
    </Modal>
  )
}
