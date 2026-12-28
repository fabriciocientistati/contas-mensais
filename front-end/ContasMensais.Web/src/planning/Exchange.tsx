import { useState, type FormEvent } from 'react'
import { Download, Ellipsis, FileScan, FileText, Landmark, Repeat2, Upload } from 'lucide-react'
import { brl, dateLabel, errorMessage, ym, type ViewProps } from '../finance'
import api from '../services/api'
import { Modal } from '../ui'
import { download } from '../utils/download'
import { notify } from '../utils/notify'
import { useSubmission } from './useSubmission'
import { isPicPayCsv, readPicPayCsv, type PicPaySource } from '../documents/picpay'
import { DocumentImport, PicPayImport } from '../documents/DocumentImport'
import StatementImport from '../documents/StatementImport'
import './planning.css'

type Row = {
  line: number
  description: string
  kind: string
  dueDate: string | null
  amountCents: number
  paidDate: string | null
  wallet: string
  category: string
  status: string
  error?: string
}
type Preview = {
  rows: Row[]
  previewId: string
  content: string
  categoryId: string | null
  walletId: string | null
}

export default function Exchange({
  summary,
  year,
  month,
  refresh,
  readOnly,
  filters,
  generate,
}: ViewProps & { filters: Record<string, string>; generate: () => void }) {
  const [actions, setActions] = useState(false)
  const [documentOpen, setDocumentOpen] = useState(false)
  const [statementOpen, setStatementOpen] = useState(false)
  const [opened, setOpened] = useState(false)
  const [loading, setLoading] = useState(false)
  const [preview, setPreview] = useState<Preview>()
  const [picpay, setPicpay] = useState<PicPaySource>()
  const { save, pending, error, setError } = useSubmission(() => {
    close()
    refresh()
  })
  const busy = loading || pending
  const ready = preview?.rows.filter((row) => row.status === 'novo').length ?? 0
  const invalid = preview?.rows.filter((row) => row.status === 'erro').length ?? 0

  function close() {
    setOpened(false)
    setError('')
    setPreview(undefined)
  }
  async function report(format: 'csv' | 'pdf') {
    setLoading(true)
    try {
      const params = Object.fromEntries(Object.entries(filters).filter(([, value]) => value !== ''))
      const response = await api.get<Blob>('/lancamentos/exportar/' + format, {
        params: { ...params, ano: year, mes: month },
        responseType: 'blob',
      })
      download(response.data, 'lancamentos-' + ym(year, month) + '.' + format)
    } catch (reason) {
      notify(errorMessage(reason), 'error')
    } finally {
      setLoading(false)
    }
  }
  async function validate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy || readOnly) return
    if (preview) {
      const { content, walletId, categoryId, previewId } = preview
      if (ready && !invalid)
        await save(
          '/importacao/confirmar',
          { content, walletId, categoryId, previewId },
          'Importação concluída.',
        )
      return
    }
    const data = new FormData(event.currentTarget)
    const file = data.get('file')
    if (!(file instanceof File) || !file.size || file.size > 512 * 1024)
      return setError('Selecione um CSV de até 512 KB.')
    const walletId = String(data.get('wallet') ?? '') || null
    const categoryId = String(data.get('category') ?? '') || null
    setLoading(true)
    setError('')
    try {
      const content = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer())
      if (isPicPayCsv(content)) {
        const source = await readPicPayCsv(content, file.name)
        close()
        setPicpay(source)
        return
      }
      const result = await api.post<Pick<Preview, 'previewId' | 'rows'>>('/importacao/previa', {
        content,
        walletId,
        categoryId,
      })
      setPreview({ ...result.data, content, categoryId, walletId })
    } catch (reason) {
      setError(
        reason instanceof TypeError
          ? 'Não foi possível ler o arquivo. Confira a codificação UTF-8.'
          : errorMessage(reason),
      )
    } finally {
      setLoading(false)
    }
  }
  function sample() {
    const header = '\uFEFFdata;tipo;descricao;valor;categoria;conta;liquidacao\r\n'
    const example = dateLabel(summary.today) + ';despesa;Exemplo de compra;12,50;;;\r\n'
    download(new Blob([header + example], { type: 'text/csv;charset=utf-8' }), 'modelo-lancamentos.csv')
  }

  return (
    <>
      <button className="btn small" onClick={() => setActions(true)} disabled={busy}>
        <Ellipsis /> Mais ações
      </button>
      {actions && (
        <Modal title="Mais ações" onClose={() => setActions(false)}>
          <div className="ledger-actions">
            <button
              type="button"
              className="btn small"
              disabled={busy}
              title="PDF com todos os resultados dos filtros"
              onClick={() => {
                setActions(false)
                void report('pdf')
              }}
            >
              <FileText />
              Exportar PDF
            </button>
            <button
              type="button"
              className="btn small"
              disabled={busy}
              title="CSV com todos os resultados dos filtros"
              onClick={() => {
                setActions(false)
                void report('csv')
              }}
            >
              <Download />
              Exportar CSV
            </button>
            {!readOnly && (
              <button
                type="button"
                className="btn small"
                disabled={busy}
                onClick={() => {
                  setActions(false)
                  setOpened(true)
                }}
              >
                <Upload />
                Importar CSV
              </button>
            )}
            {!readOnly && (
              <>
                <button
                  className="btn small"
                  onClick={() => {
                    setActions(false)
                    setDocumentOpen(true)
                  }}
                >
                  <FileScan /> Importar foto ou PDF
                </button>
                <button
                  className="btn small"
                  onClick={() => {
                    setActions(false)
                    setStatementOpen(true)
                  }}
                >
                  <Landmark /> Importar extrato OFX
                </button>
                <button
                  className="btn small"
                  onClick={() => {
                    setActions(false)
                    generate()
                  }}
                >
                  <Repeat2 /> Gerar recorrências
                </button>
              </>
            )}
          </div>
        </Modal>
      )}
      {documentOpen && (
        <DocumentImport
          summary={summary}
          year={year}
          month={month}
          refresh={refresh}
          readOnly={readOnly}
          close={() => setDocumentOpen(false)}
        />
      )}
      {statementOpen && !readOnly && (
        <StatementImport summary={summary} refresh={refresh} close={() => setStatementOpen(false)} />
      )}
      {picpay && !readOnly && (
        <PicPayImport
          source={picpay}
          close={() => setPicpay(undefined)}
          summary={summary}
          year={year}
          month={month}
          refresh={refresh}
          readOnly={readOnly}
        />
      )}
      {opened && !readOnly && (
        <Modal
          title={preview ? 'Conferir importação' : 'Importar lançamentos'}
          wide={!!preview}
          onClose={() => !busy && close()}
        >
          <form onSubmit={validate}>
            {!preview ? (
              <>
                <p className="muted">
                  Você pode usar o CSV original do PicPay. Para os demais arquivos, use o modelo abaixo.
                </p>
                <p className="muted">
                  Use CSV em UTF-8, separado por ponto e vírgula, com até 250 lançamentos individuais e 512
                  KB. O arquivo deve começar com data, tipo, descrição e valor. Use receita ou despesa, data
                  em dia/mês/ano e vírgula decimal.
                </p>
                <button type="button" className="btn small p-template" onClick={sample}>
                  <Download />
                  Baixar modelo
                </button>
                <div className="form-grid">
                  <label className="field span2">
                    Arquivo CSV
                    <input type="file" name="file" accept=".csv,text/csv" required />
                  </label>
                  <small className="span2 muted">Os padrões abaixo valem para o CSV do modelo.</small>
                  <label className="field">
                    Conta padrão
                    <select name="wallet">
                      <option value="">Sem conta</option>
                      {summary.wallets.map((w) => (
                        <option key={w.id} value={w.id}>
                          {w.name}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="field">
                    Categoria padrão
                    <select name="category">
                      <option value="">Outros quando não identificada</option>
                      {summary.categories.map((c) => (
                        <option key={c.id} value={c.id}>
                          {c.name}
                        </option>
                      ))}
                    </select>
                  </label>
                  <p className="span2 muted">
                    Os padrões preenchem campos em branco. Uma data de liquidação exige uma conta e movimenta
                    o saldo. Sem liquidação, o lançamento fica em aberto.
                  </p>
                </div>
              </>
            ) : (
              <>
                <p className="p-notice">
                  {ready} novos · {preview.rows.length - ready - invalid} duplicados · {invalid} com erro
                </p>
                <p className="muted">
                  Apenas novos lançamentos serão incluídos. Repetições de data, tipo, descrição, valor e conta
                  são ignoradas.
                </p>
                <div
                  className="table-wrap p-preview"
                  tabIndex={0}
                  role="region"
                  aria-label="Linhas do arquivo"
                >
                  <table>
                    <thead>
                      <tr>
                        <th>Linha</th>
                        <th>Lançamento</th>
                        <th>Valor</th>
                        <th>Situação</th>
                      </tr>
                    </thead>
                    <tbody>
                      {preview.rows.map((row) => (
                        <tr key={row.line}>
                          <td>{row.line}</td>
                          <td>
                            {row.description}
                            <div className="muted">
                              {[row.dueDate && dateLabel(row.dueDate), row.kind, row.wallet, row.category]
                                .filter(Boolean)
                                .join(' · ')}
                            </div>
                          </td>
                          <td>{row.error ? '—' : brl(row.amountCents)}</td>
                          <td>
                            {row.error ? (
                              <span className="error-text">{row.error}</span>
                            ) : (
                              <>
                                <span className={'tag ' + (row.status === 'novo' ? 'green' : 'amber')}>
                                  {row.status}
                                </span>
                                <div className="muted">
                                  {row.paidDate ? 'Liquidado em ' + dateLabel(row.paidDate) : 'Em aberto'}
                                </div>
                              </>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                {invalid > 0 && (
                  <p className="error-text">Corrija as linhas com erro e selecione o arquivo atualizado.</p>
                )}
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
                disabled={busy}
                type="button"
                onClick={() => {
                  if (preview) {
                    setPreview(undefined)
                    setError('')
                  } else close()
                }}
              >
                {preview ? 'Escolher outro arquivo' : 'Cancelar'}
              </button>
              <button className="btn primary" disabled={busy || (!!preview && (!ready || invalid > 0))}>
                {busy ? 'Processando…' : preview ? 'Importar ' + ready + ' lançamento(s)' : 'Conferir prévia'}
              </button>
            </div>
          </form>
        </Modal>
      )}
    </>
  )
}
