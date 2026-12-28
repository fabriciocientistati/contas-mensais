import { useState, type FormEvent } from 'react'
import { brl, dateLabel, errorMessage, type ViewProps } from '../finance'
import { useSubmission } from '../planning/useSubmission'
import api from '../services/api'
import { Modal } from '../ui'
import { decodeOfx, parseOfx, type StatementItem } from './ofx'
import './statement.css'

type Match = { target: string; description: string; dueDate: string; invoice: boolean }
type Row = {
  index: number
  date: string
  amountCents: number
  kind: 'receita' | 'despesa'
  description: string
  status: 'novo' | 'registrado' | 'fora'
  suggested: string | null
  categoryId: string | null
  matches: Match[]
}
type Preview = { id: string; rows: Row[]; items: StatementItem[]; walletId: string }

const ignore = ''
const create = 'novo'

export default function StatementImport({
  summary,
  refresh,
  close,
}: Pick<ViewProps, 'summary' | 'refresh'> & { close: () => void }) {
  const [preview, setPreview] = useState<Preview>()
  const [choices, setChoices] = useState<Record<number, string>>({})
  const [categories, setCategories] = useState<Record<number, string>>({})
  const [loading, setLoading] = useState(false)
  const { save, pending, error, setError } = useSubmission(() => {
    close()
    refresh()
  })
  const busy = loading || pending
  const rows = preview?.rows.filter((row) => row.status === 'novo') ?? []
  const recorded = preview?.rows.filter((row) => row.status === 'registrado').length ?? 0
  const outside = preview?.rows.filter((row) => row.status === 'fora').length ?? 0
  const chosen = rows.filter((row) => choices[row.index])
  const created = chosen.filter((row) => choices[row.index] === create).length
  const settled = chosen.length - created
  const loose = rows.filter((row) => !row.matches.length && !choices[row.index])

  async function read(form: HTMLFormElement) {
    const data = new FormData(form)
    const file = data.get('file')
    const walletId = String(data.get('wallet') ?? '')
    if (!(file instanceof File) || !file.size || file.size > 2 * 1024 * 1024)
      return setError('Selecione um arquivo OFX de até 2 MB.')
    setLoading(true)
    setError('')
    try {
      let items: StatementItem[]
      try {
        items = parseOfx(decodeOfx(await file.arrayBuffer()))
      } catch (reason) {
        return setError(reason instanceof Error ? reason.message : 'Não foi possível ler o arquivo.')
      }
      const result = await api.post<{ id: string; rows: Row[] }>('/importacao/extrato/previa', { walletId, items })
      setChoices(
        Object.fromEntries(result.data.rows.filter((r) => r.suggested).map((r) => [r.index, r.suggested!])),
      )
      setCategories({})
      setPreview({ ...result.data, items, walletId })
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setLoading(false)
    }
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    if (!preview) return void read(event.currentTarget)
    if (!chosen.length) return
    void save(
      '/importacao/extrato/confirmar',
      {
        walletId: preview.walletId,
        items: preview.items,
        previewId: preview.id,
        choices: chosen.map((row) =>
          choices[row.index] === create
            ? { index: row.index, action: 'novo', categoryId: (categories[row.index] ?? row.categoryId) || null }
            : { index: row.index, action: 'baixa', target: choices[row.index] },
        ),
      },
      'Extrato importado.',
    )
  }

  return (
    <Modal
      title={preview ? 'Conferir extrato' : 'Importar extrato OFX'}
      wide={!!preview}
      onClose={() => !busy && close()}
    >
      <form onSubmit={submit}>
        {!preview ? (
          <>
            <p className="muted">
              Baixe o extrato no site do banco, no formato OFX. Vamos comparar com suas contas em aberto e você
              confirma antes de qualquer baixa.
            </p>
            <div className="form-grid">
              <label className="field span2">
                Arquivo OFX
                <input type="file" name="file" accept=".ofx,.qfx,application/x-ofx" required />
              </label>
              <label className="field span2">
                Conta deste extrato
                <select
                  name="wallet"
                  required
                  defaultValue={summary.wallets.length === 1 ? summary.wallets[0].id : ''}
                >
                  <option value="">Selecione a conta</option>
                  {summary.wallets.map((w) => (
                    <option key={w.id} value={w.id}>
                      {w.name}
                    </option>
                  ))}
                </select>
              </label>
              {!summary.wallets.length && (
                <p className="span2 muted">Cadastre uma conta financeira antes de importar o extrato.</p>
              )}
            </div>
          </>
        ) : (
          <>
            <p className="p-notice">
              {rows.length} para conferir · {recorded} já {recorded === 1 ? 'registrada' : 'registradas'}
              {outside > 0 && ' · ' + outside + ' fora do período da conta'}
            </p>
            {loose.length > 0 && (
              <div className="statement-bulk">
                <span className="muted">
                  {loose.length === 1
                    ? '1 movimentação não tem conta correspondente.'
                    : loose.length + ' movimentações não têm conta correspondente.'}
                </span>
                <button
                  type="button"
                  className="btn small"
                  disabled={busy}
                  onClick={() =>
                    setChoices((old) => ({ ...old, ...Object.fromEntries(loose.map((r) => [r.index, create])) }))
                  }
                >
                  Lançar todas como novas
                </button>
              </div>
            )}
            {!rows.length && <div className="empty">Nada novo neste extrato.</div>}
            <ul className="statement-rows" aria-label="Movimentações do extrato">
              {rows.map((row) => (
                <li key={row.index}>
                  <div className="statement-line">
                    <span>
                      <b>{row.description}</b>
                      <small>{dateLabel(row.date)}</small>
                    </span>
                    <strong className={row.kind === 'receita' ? 'positive' : ''}>
                      {row.kind === 'receita' ? '+ ' : '− '}
                      {brl(Math.abs(row.amountCents))}
                    </strong>
                  </div>
                  <div className="statement-choice">
                    <select
                      aria-label={'O que fazer com ' + row.description}
                      value={choices[row.index] ?? ignore}
                      disabled={busy}
                      onChange={(event) => setChoices({ ...choices, [row.index]: event.target.value })}
                    >
                      <option value={ignore}>Ignorar</option>
                      {row.matches.map((match) => (
                        <option
                          key={match.target}
                          value={match.target}
                          disabled={rows.some(
                            (other) => other.index !== row.index && choices[other.index] === match.target,
                          )}
                        >
                          {(row.kind === 'receita' ? 'Receber: ' : 'Dar baixa: ') +
                            match.description +
                            ' (vence ' +
                            dateLabel(match.dueDate).slice(0, 5) +
                            ')'}
                        </option>
                      ))}
                      <option value={create}>Lançar como nova {row.kind}</option>
                    </select>
                    {choices[row.index] === create && (
                      <select
                        aria-label={'Categoria de ' + row.description}
                        value={categories[row.index] ?? row.categoryId ?? ''}
                        disabled={busy}
                        onChange={(event) => setCategories({ ...categories, [row.index]: event.target.value })}
                      >
                        <option value="">Categoria: Outros</option>
                        {summary.categories.map((c) => (
                          <option key={c.id} value={c.id}>
                            {c.name}
                          </option>
                        ))}
                      </select>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          </>
        )}
        {error && (
          <p className="error-text" role="alert">
            {error}
          </p>
        )}
        <div className="modal-footer">
          <button
            className="btn"
            type="button"
            disabled={busy}
            onClick={() => {
              setError('')
              if (preview) setPreview(undefined)
              else close()
            }}
          >
            {preview ? 'Escolher outro arquivo' : 'Cancelar'}
          </button>
          <button className="btn primary" disabled={busy || (preview ? !chosen.length : !summary.wallets.length)}>
            {busy
              ? 'Processando…'
              : !preview
                ? 'Conferir extrato'
                : !chosen.length
                  ? 'Confirmar'
                  : 'Confirmar ' +
                    [
                      settled > 0 && settled + (settled === 1 ? ' baixa' : ' baixas'),
                      created > 0 && created + (created === 1 ? ' nova' : ' novas'),
                    ]
                      .filter(Boolean)
                      .join(' e ')}
          </button>
        </div>
      </form>
    </Modal>
  )
}
