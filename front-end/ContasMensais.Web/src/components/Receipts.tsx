import { useEffect, useRef, useState } from 'react'
import { Download, FileText, Image, Paperclip, Trash2 } from 'lucide-react'
import { errorMessage } from '../finance'
import api from '../services/api'
import { Modal } from '../ui'
import { download } from '../utils/download'
import { notify } from '../utils/notify'
import { shrinkImage } from '../utils/shrinkImage'
import './receipts.css'

type Receipt = { id: string; fileName: string; contentType: string; size: number }
const limitBytes = 5 * 1024 * 1024
const limitFiles = 5
const accepted = ['application/pdf', 'image/jpeg', 'image/png', 'image/webp']
const sizeLabel = (bytes: number) =>
  bytes < 1024 * 1024
    ? Math.max(1, Math.round(bytes / 1024)) + ' KB'
    : (bytes / 1024 / 1024).toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + ' MB'

export default function Receipts({ entryId, readOnly }: { entryId: string; readOnly: boolean }) {
  const [items, setItems] = useState<Receipt[]>()
  const [failed, setFailed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [removing, setRemoving] = useState<string>()
  const [image, setImage] = useState<{ name: string; url: string; blob: Blob }>()
  const input = useRef<HTMLInputElement>(null)
  const route = '/lancamentos/' + entryId + '/comprovantes'

  useEffect(() => {
    const controller = new AbortController()
    api
      .get<Receipt[]>(route, { signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) setItems(data)
      })
      .catch(() => {
        if (!controller.signal.aborted) setFailed(true)
      })
    return () => controller.abort()
  }, [route])
  useEffect(() => () => void (image && URL.revokeObjectURL(image.url)), [image])

  async function run(action: () => Promise<void>) {
    if (busy) return
    setBusy(true)
    setError('')
    try {
      await action()
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setBusy(false)
    }
  }
  function attach(file: File) {
    if (!accepted.includes(file.type)) return setError('Use um PDF ou uma imagem JPG, PNG ou WebP.')
    void run(async () => {
      const content = await shrinkImage(file)
      if (content.size > limitBytes) return setError('Escolha um arquivo de até 5 MB.')
      const data = new FormData()
      data.append('requestId', crypto.randomUUID())
      data.append('file', content, file.name)
      const response = await api.post<Receipt>(route, data, { timeout: 90000 })
      setItems((old) => [...(old ?? []), response.data])
      notify('Comprovante anexado.')
    })
  }
  function open(item: Receipt) {
    void run(async () => {
      const { data } = await api.get<Blob>('/comprovantes/' + item.id, { responseType: 'blob', timeout: 90000 })
      if (item.contentType.startsWith('image/'))
        setImage({ name: item.fileName, url: URL.createObjectURL(data), blob: data })
      else download(data, item.fileName)
    })
  }
  function remove(item: Receipt) {
    if (removing !== item.id) return setRemoving(item.id)
    void run(async () => {
      await api.post('/comprovantes/' + item.id + '/excluir', { requestId: crypto.randomUUID() })
      setItems((old) => old?.filter((x) => x.id !== item.id))
      setRemoving(undefined)
      notify('Comprovante excluído.')
    })
  }

  if (failed) return <p className="muted">Os comprovantes estão indisponíveis no momento.</p>
  if (!items || (readOnly && !items.length)) return null
  return (
    <section className="receipts" aria-label="Comprovantes">
      <div className="receipts-head">
        <h4>Comprovantes</h4>
        {!readOnly && items.length < limitFiles && (
          <>
            <button type="button" className="btn small" disabled={busy} onClick={() => input.current?.click()}>
              <Paperclip /> {busy ? 'Aguarde…' : 'Anexar'}
            </button>
            <input
              ref={input}
              hidden
              type="file"
              accept={accepted.join(',')}
              onChange={(event) => {
                const file = event.target.files?.[0]
                event.target.value = ''
                if (file) attach(file)
              }}
            />
          </>
        )}
      </div>
      {!items.length && <p className="muted">PDF ou foto de até 5 MB. Só quem acessa este espaço pode ver.</p>}
      {items.length > 0 && (
        <ul>
          {items.map((item) => (
            <li key={item.id}>
              <button type="button" className="receipt-open" disabled={busy} onClick={() => open(item)}>
                {item.contentType === 'application/pdf' ? <FileText /> : <Image />}
                <span>
                  {item.fileName}
                  <small>
                    {item.contentType === 'application/pdf' ? 'Baixar PDF' : 'Ver imagem'} · {sizeLabel(item.size)}
                  </small>
                </span>
              </button>
              {!readOnly && (
                <button
                  type="button"
                  className={removing === item.id ? 'btn small danger' : 'icon-btn'}
                  aria-label={(removing === item.id ? 'Confirmar exclusão de ' : 'Excluir ') + item.fileName}
                  disabled={busy}
                  onClick={() => remove(item)}
                  onBlur={() => !busy && setRemoving(undefined)}
                >
                  {removing === item.id ? 'Excluir?' : <Trash2 />}
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
      {error && (
        <p className="error-text" role="alert">
          {error}
        </p>
      )}
      {image && (
        <Modal title={image.name} wide onClose={() => setImage(undefined)}>
          <img className="receipt-image" src={image.url} alt={'Comprovante ' + image.name} />
          <div className="modal-footer">
            <button type="button" className="btn" onClick={() => download(image.blob, image.name)}>
              <Download /> Baixar
            </button>
          </div>
        </Modal>
      )}
    </section>
  )
}
