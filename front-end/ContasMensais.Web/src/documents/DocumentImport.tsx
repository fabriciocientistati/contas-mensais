import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Barcode, Camera, FileScan, FileText, Plus } from 'lucide-react'
import { brl, dateLabel, errorMessage, moneyText, moneyToCents, type ViewProps } from '../finance'
import api from '../services/api'
import { Modal } from '../ui'
import { notify } from '../utils/notify'
import {
  boletoDraft,
  documentRequestId,
  identify,
  merchantKey,
  parseDocument,
  pixDraft,
  suggestCategory,
  type CategoryRule,
  type DocumentKind,
  type DocumentRow,
} from './parse'
import { suggestPicPayCard, suggestPicPayCategory, type PicPaySource } from './picpay'
import type { PixDetails } from './pix'
import { parseBoleto, type BoletoDetails } from './boleto'
import type { OurocardInvoice } from './ourocard'
import type { PicPayPdfInvoice } from './picpay-pdf'
import PicPayReconciliation, { type Decision, type ReviewPurchase } from './PicPayReconciliation'
import { reconcilePicPay, type Reconciliation, type RecordedPurchase } from './reconcile-picpay'
import './documents.css'

type CardBrief = { id: string; name: string }
type Draft = Omit<DocumentRow, 'cents'> & {
  id: number
  value: string
  categoryId: string
  selected: boolean
  cardEnding?: string
  bankCategory?: string
  sourceLine?: number
  categoryEdited?: boolean
  rememberCategory?: boolean
}
const rowLimit = 60
const pageSize = 12
const createOtherCategory = 'criar-outros'
const blankRow = { description: '', date: '', cents: 0, count: 1, first: 1 }

function Review({
  summary,
  year,
  month,
  refresh,
  close,
  picpay,
}: ViewProps & { close: () => void; picpay?: PicPaySource }) {
  const otherCategory =
    summary.categories.find((category) => category.name.trim().toLowerCase() === 'outros')?.id ??
    createOtherCategory
  const [document, setDocument] = useState<{
    text: string
    fingerprint: string
    name: string
    pix?: PixDetails
    boleto?: BoletoDetails
    codeOnly?: boolean
    ourocard?: OurocardInvoice
    picpayPdf?: PicPayPdfInvoice
  }>()
  const [lockedFile, setLockedFile] = useState<File>()
  const passwordInput = useRef<HTMLInputElement>(null)
  const [boletoInput, setBoletoInput] = useState('')
  const [boletoNotice, setBoletoNotice] = useState('')
  const [pixNotice, setPixNotice] = useState('')
  const [kind, setKind] = useState<DocumentKind>(picpay ? 'card' : 'boleto')
  const [rows, setRows] = useState<Draft[]>(
    () =>
      picpay?.rows.map((row, id) => ({
        ...row,
        id,
        value: moneyText(row.cents),
        selected: true,
        sourceLine: row.line,
        categoryId: suggestPicPayCategory(row, summary.categories) || otherCategory,
      })) ?? [],
  )
  const [invoice, setInvoice] = useState(!!picpay)
  const [due, setDue] = useState('')
  const [skipped, setSkipped] = useState(0)
  const [cardId, setCardId] = useState('')
  const [cards, setCards] = useState<CardBrief[]>([])
  const [cardsError, setCardsError] = useState('')
  const [saved, setSaved] = useState<number[]>([])
  const [comparison, setComparison] = useState<{ purchases: ReviewPurchase[]; matches: Reconciliation[] }>()
  const [decisions, setDecisions] = useState<Record<number, Decision>>({})
  const [failed, setFailed] = useState<Record<number, string>>({})
  const [busy, setBusy] = useState('')
  const [error, setError] = useState('')
  const [page, setPage] = useState(0)
  const [mappedCards, setMappedCards] = useState<Record<string, string>>({})
  const [remembered, setRemembered] = useState<Map<string, string>>(new Map())
  const [rulesUnavailable, setRulesUnavailable] = useState(false)
  const abort = useRef<AbortController | null>(null)
  const card = kind === 'card'
  const selected = rows.filter((row) => row.selected && !saved.includes(row.id))
  const hadResults = saved.length > 0
  const disabled = !!busy
  const picpayPdf = document?.picpayPdf
  const picpayInvoice = picpay ?? picpayPdf
  const endings = [...new Set(picpayInvoice?.rows.map((row) => row.cardEnding))].sort()
  const pageCount = Math.max(1, Math.ceil(rows.length / pageSize))
  const ourocard = document?.ourocard
  const paginated = !!(picpayInvoice || ourocard)
  const visibleRows = paginated ? rows.slice(page * pageSize, (page + 1) * pageSize) : rows
  const source = picpay ?? document
  const missingCategory = selected.filter((row) => !row.categoryId).length

  function destination(row: Draft) {
    if (!picpayInvoice || !row.cardEnding) return cardId
    return mappedCards[row.cardEnding] ?? suggestPicPayCard(row.cardEnding, cards)
  }

  useEffect(() => () => abort.current?.abort(), [])
  useEffect(() => {
    if (lockedFile && !disabled) passwordInput.current?.focus()
  }, [lockedFile, disabled])
  useEffect(() => {
    const controller = new AbortController()
    api
      .get<CategoryRule[]>('/categorias/regras', { signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return
        const byMerchant = new Map(data.map((rule) => [merchantKey(rule.description), rule.categoryId]))
        setRemembered(byMerchant)
        setRows((current) =>
          current.map((row) => {
            const categoryId = byMerchant.get(merchantKey(row.description))
            return !row.categoryEdited && categoryId ? { ...row, categoryId } : row
          }),
        )
      })
      .catch(() => {
        if (!controller.signal.aborted) setRulesUnavailable(true)
      })
    return () => controller.abort()
  }, [])
  useEffect(() => {
    if (!card) return
    const controller = new AbortController()
    api
      .get<CardBrief[]>('/cartoes', { params: { ano: year, mes: month }, signal: controller.signal })
      .then(({ data }) => {
        setCards(data)
        setCardsError('')
        if (ourocard) {
          const matches = data.filter(({ name }) => /\b(?:ourocard|banco\s+do\s+brasil|bb)\b/i.test(name))
          setCardId(matches.length === 1 ? matches[0].id : '')
        } else if (data.length === 1) setCardId(data[0].id)
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setCardsError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [card, year, month, ourocard])

  function suggestions(text: string, type: DocumentKind, pix?: PixDetails, boleto?: BoletoDetails) {
    const result = parseDocument(text, type, summary.today)
    if (result.rows.length > rowLimit)
      throw new Error('Foram encontradas mais de 60 linhas. Separe o documento em arquivos menores.')
    const invoiceDetected = type === 'card' && (result.rows.length > 0 || /fatura/i.test(text))
    const boletoSuggestion =
      type === 'boleto' && boleto ? boletoDraft(text, summary.today, boleto, pix) : undefined
    const pixSuggestion = type === 'boleto' && pix && !boleto ? pixDraft(text, summary.today, pix) : undefined
    const suggestion = boletoSuggestion ?? pixSuggestion
    const candidates = suggestion
      ? [suggestion.row]
      : type === 'card' && !invoiceDetected
        ? parseDocument(text, 'expense', summary.today).rows
        : result.rows
    setPixNotice(
      pixSuggestion
        ? [
            'QR Code Pix identificado.',
            pixSuggestion.differentAmount && 'Os valores lidos divergem. Confira o valor no documento.',
            pixSuggestion.differentDate && 'As datas lidas divergem. Confira o vencimento no documento.',
            pixSuggestion.dateFromPix && 'O vencimento foi sugerido pela mensagem do Pix.',
          ]
            .filter(Boolean)
            .join(' ')
        : '',
    )
    setBoletoNotice(
      boletoSuggestion
        ? [
            'Código do boleto identificado.',
            boletoSuggestion.differentAmount && 'Os valores lidos divergem. Confira o valor no documento.',
            boletoSuggestion.differentDate && 'As datas lidas divergem. Confira o vencimento no documento.',
            boletoSuggestion.dateFromCode && 'Confira no boleto a data sugerida pelo código.',
            boletoSuggestion.dateFromPix && 'O vencimento foi sugerido pela mensagem do Pix.',
          ]
            .filter(Boolean)
            .join(' ')
        : '',
    )
    setKind(type)
    setDue(result.due)
    setSkipped(result.skipped)
    setInvoice(invoiceDetected)
    setRows(
      (candidates.length ? candidates : [blankRow]).map((row, id) => ({
        ...row,
        value: row.cents > 0 ? moneyText(row.cents) : '',
        id,
        categoryId:
          remembered.get(merchantKey(row.description)) ||
          suggestCategory(row.description, summary.categories) ||
          (suggestion
            ? suggestCategory(result.rows[0]?.description ?? '', summary.categories) ||
              suggestCategory(
                boleto?.electricity ? 'Energia elétrica' : (pix?.merchant ?? ''),
                summary.categories,
              )
            : '') ||
          otherCategory,
        selected: true,
      })),
    )
  }

  function reviewBoleto(event: FormEvent) {
    event.preventDefault()
    if (disabled) return
    const boleto = parseBoleto(boletoInput)
    if (!boleto) {
      setError(
        'Código inválido. Confira os 47 ou 48 números da linha digitável ou os 44 do código de barras.',
      )
      return
    }
    setError('')
    suggestions('', 'boleto', undefined, boleto)
    setDocument({ text: '', fingerprint: '', name: 'Boleto informado por código', boleto, codeOnly: true })
    setBoletoInput('')
  }

  async function scan(file?: File, password?: string) {
    if (!file || disabled) return
    const controller = new AbortController()
    abort.current?.abort()
    abort.current = controller
    setError('')
    setBusy('Preparando o documento…')
    try {
      const { readDocument, PdfPasswordError } = await import('./read')
      const result = await readDocument(
        file,
        (label) => {
          if (!controller.signal.aborted) setBusy(label)
        },
        controller.signal,
        password,
      ).catch((reason: unknown) => {
        if (!(reason instanceof PdfPasswordError)) throw reason
        if (!controller.signal.aborted) {
          setLockedFile(file)
          if (reason.incorrect) setError(reason.message)
        }
        return undefined
      })
      if (!result || controller.signal.aborted) return
      setLockedFile(undefined)
      const statement = result.ourocard ?? result.picpayPdf
      if (statement) {
        const bank = result.ourocard ? 'Ourocard' : 'PicPay'
        const source = statement
        if (!source.rows.length)
          throw new Error('Nenhuma compra em reais foi identificada na fatura atual do ' + bank + '.')
        if (source.rows.length > 250)
          throw new Error('A fatura tem mais de 250 compras. Divida o PDF para importar.')
        setKind('card')
        setInvoice(true)
        setDue(source.due)
        setCardId('')
        setMappedCards({})
        setPixNotice('')
        setBoletoNotice('')
        setSkipped(0)
        setPage(0)
        setRows(
          source.rows.map((row, id) => ({
            ...row,
            id,
            selected: true,
            value: moneyText(row.cents),
            sourceLine: 'line' in row ? row.line : undefined,
            categoryId:
              remembered.get(merchantKey(row.description)) ||
              suggestCategory(row.description, summary.categories) ||
              otherCategory,
          })),
        )
      } else {
        suggestions(
          result.text,
          identify(result.text, !!(result.pix || result.boleto)),
          result.pix,
          result.boleto,
        )
      }
      setDocument({ ...result, name: file.name })
      setSaved([])
      setFailed({})
    } catch (reason) {
      if (!controller.signal.aborted)
        setError(reason instanceof Error ? reason.message : 'Não foi possível ler o documento.')
    } finally {
      if (!controller.signal.aborted) setBusy('')
    }
  }

  function patch(id: number, change: Partial<Draft>) {
    setRows((list) => list.map((row) => (row.id === id ? { ...row, ...change } : row)))
  }

  function changeCategory(id: number, categoryId: string) {
    setRows((current) => {
      const selected = current.find((row) => row.id === id)
      if (!selected) return current
      const merchant = merchantKey(selected.description)
      return current.map((row) => {
        if (row.id === id) return { ...row, categoryId, categoryEdited: true, rememberCategory: !!categoryId }
        if (
          categoryId &&
          merchant.length >= 2 &&
          merchantKey(row.description) === merchant &&
          !row.categoryEdited &&
          !saved.includes(row.id)
        )
          return { ...row, categoryId, categoryEdited: true }
        return row
      })
    })
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!source || disabled || !selected.length) return
    if (card && invoice && !due) {
      setError('Informe o vencimento da fatura.')
      return
    }
    if (card && selected.some((row) => !destination(row))) {
      setError(
        picpayInvoice
          ? 'Escolha o cartão para cada final com compras selecionadas.'
          : 'Escolha o cartão da compra.',
      )
      return
    }
    const badRow = selected.find(
      (row) =>
        !row.description.trim() ||
        !row.date ||
        !(moneyToCents(row.value) > 0) ||
        !Number.isInteger(row.count) ||
        row.count < 1 ||
        row.count > 120 ||
        (card && (!row.categoryId || row.date > summary.today)) ||
        (card &&
          invoice &&
          (!Number.isInteger(row.first) || row.first < 1 || row.first > row.count || due < row.date)),
    )
    if (badRow) {
      if (paginated) setPage(Math.floor(badRow.id / pageSize))
      setError(
        (badRow.sourceLine ? 'Linha ' + badRow.sourceLine + '. ' : '') +
          'Revise data, valor, categoria e parcelas deste lançamento.',
      )
      return
    }
    setError('')
    if (picpayInvoice) {
      const purchases = selected.map((row) => {
        const target = destination(row)
        return {
          id: row.id,
          cardId: target,
          cardName: cards.find((item) => item.id === target)?.name ?? 'Cartão selecionado',
          description: row.description.trim(),
          purchaseDate: row.date,
          amountCents: moneyToCents(row.value),
          installment: row.first,
          installmentCount: row.count,
        }
      })
      setBusy('Conferindo compras já registradas…')
      try {
        const matches = await comparePurchases(purchases)
        setDecisions({})
        setComparison({ purchases, matches })
      } catch (reason) {
        setError(errorMessage(reason))
      } finally {
        setBusy('')
      }
      return
    }
    await saveRows(selected)
  }

  async function comparePurchases(purchases: ReviewPurchase[]) {
    const { data } = await api.get<{ id: string; items: RecordedPurchase[] }[]>('/cartoes', {
      params: { ano: Number(due.slice(0, 4)), mes: Number(due.slice(5, 7)) },
    })
    const targets = new Set(purchases.map((row) => row.cardId))
    if ([...targets].some((id) => !data.some((item) => item.id === id))) {
      throw new Error('Um dos cartões selecionados não está disponível neste espaço.')
    }
    const recorded = data
      .filter((item) => targets.has(item.id))
      .flatMap((item) => item.items)
      .sort((left, right) => left.id.localeCompare(right.id))
    return reconcilePicPay(purchases, recorded)
  }

  async function confirmComparison() {
    if (
      disabled ||
      !comparison ||
      comparison.matches.some((row) => row.status === 'review' && !decisions[row.id])
    )
      return
    setBusy('Atualizando a conferência…')
    setError('')
    try {
      const matches = await comparePurchases(comparison.purchases)
      if (JSON.stringify(matches) !== JSON.stringify(comparison.matches)) {
        setComparison({ ...comparison, matches })
        setDecisions({})
        setError('A fatura mudou desde a conferência. Revise o resultado atualizado.')
        return
      }
      const toImport = new Set(
        matches
          .filter(
            (row) => row.status === 'new' || (row.status === 'review' && decisions[row.id] === 'import'),
          )
          .map((row) => row.id),
      )
      const excluded = new Set(matches.filter((row) => !toImport.has(row.id)).map((row) => row.id))
      await saveRows(selected.filter((row) => toImport.has(row.id)))
      setRows((current) => current.map((row) => (excluded.has(row.id) ? { ...row, selected: false } : row)))
      setComparison(undefined)
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setBusy('')
    }
  }

  async function saveRows(toSave: Draft[]) {
    if (!source || !toSave.length) return
    setFailed({})
    let count = 0
    for (const [index, row] of toSave.entries()) {
      setBusy('Registrando ' + (index + 1) + ' de ' + toSave.length + '…')
      try {
        const cents = moneyToCents(row.value)
        const targetCard = destination(row)
        const category =
          row.categoryId === createOtherCategory
            ? { categoryId: null, defaultToOther: true }
            : { categoryId: row.categoryId || null }
        const requestId = await documentRequestId(
          !card && document?.boleto ? 'boleto:' + document.boleto.barcode : source.fingerprint,
          row.sourceLine ?? row.id,
          card ? targetCard : 'despesa',
        )
        if (card) {
          await api.post('/cartoes/' + targetCard + '/compras', {
            requestId,
            description: row.description.trim(),
            ...category,
            amountCents: invoice ? cents * row.count : cents,
            purchaseDate: row.date,
            count: row.count,
            ...(row.rememberCategory ? { rememberCategory: true } : {}),
            ...(invoice ? { invoiceDue: due, firstInstallment: row.first } : {}),
          })
        } else {
          await api.post('/lancamentos', {
            requestId,
            kind: 'despesa',
            description: row.description.trim(),
            dueDate: row.date,
            amountCents: cents,
            ...category,
            fromDocument: true,
            ...(kind === 'boleto' && (document?.boleto || document?.pix)
              ? {
                  paymentCodes: { boleto: document.boleto?.line, pix: document.pix?.code },
                }
              : {}),
            ...(row.rememberCategory ? { rememberCategory: true } : {}),
            ...(row.count > 1 ? { seriesKind: 'parcelada', count: row.count } : {}),
          })
        }
        count++
        setSaved((previous) => [...previous, row.id])
      } catch (reason) {
        if ((reason as { code?: string }).code === 'ERR_CANCELED') return
        setFailed((previous) => ({ ...previous, [row.id]: errorMessage(reason) }))
      }
    }
    setBusy('')
    if (count) refresh()
    if (count === toSave.length)
      notify(count === 1 ? 'Lançamento registrado.' : count + ' compras registradas.')
  }

  return (
    <Modal
      title={
        picpayInvoice
          ? 'Conferir fatura do PicPay'
          : ourocard
            ? 'Conferir fatura do Ourocard'
            : 'Lançar de foto ou PDF'
      }
      wide
      className="document-import"
      onClose={() => !disabled && close()}
    >
      <div className="document-stack">
        {lockedFile ? (
          <form
            className="document-stack"
            onSubmit={(event) => {
              event.preventDefault()
              const form = event.currentTarget
              const password = String(new FormData(form).get('pdfPassword') ?? '')
              form.reset()
              if (password) void scan(lockedFile, password)
            }}
          >
            <p>Digite a senha para abrir este PDF no navegador.</p>
            <label className="field">
              Senha do PDF
              <input
                type="password"
                name="pdfPassword"
                ref={passwordInput}
                autoComplete="off"
                required
                disabled={disabled}
              />
            </label>
            <div className="modal-footer">
              <button
                type="button"
                className="btn"
                disabled={disabled}
                onClick={() => {
                  setLockedFile(undefined)
                  setError('')
                }}
              >
                Escolher outro arquivo
              </button>
              <button className="btn primary" disabled={disabled}>
                Desbloquear PDF
              </button>
            </div>
          </form>
        ) : !source ? (
          <>
            <div className="document-drop">
              <FileScan size={28} />
              <strong>Adicionar documento</strong>
              <span>Foto ou PDF de conta com Pix, boleto ou fatura. Até 15 MB.</span>
              <div className="document-sources">
                <label className="btn">
                  <FileText size={16} /> Escolher arquivo
                  <input
                    aria-label="Escolher arquivo"
                    type="file"
                    accept="application/pdf,image/jpeg,image/png,image/webp"
                    disabled={disabled}
                    onChange={(event) => {
                      void scan(event.currentTarget.files?.[0])
                      event.currentTarget.value = ''
                    }}
                  />
                </label>
                <label className="btn">
                  <Camera size={16} /> Tirar foto
                  <input
                    aria-label="Tirar foto"
                    type="file"
                    accept="image/jpeg,image/png,image/webp"
                    capture="environment"
                    disabled={disabled}
                    onChange={(event) => {
                      void scan(event.currentTarget.files?.[0])
                      event.currentTarget.value = ''
                    }}
                  />
                </label>
              </div>
            </div>
            <form className="document-stack document-code" onSubmit={reviewBoleto}>
              <label className="field">
                Linha digitável ou número do código de barras
                <input
                  type="text"
                  inputMode="numeric"
                  autoComplete="off"
                  maxLength={96}
                  placeholder="Cole ou digite os números do boleto"
                  value={boletoInput}
                  disabled={disabled}
                  onChange={(event) => setBoletoInput(event.target.value)}
                />
              </label>
              <button className="btn" type="submit" disabled={disabled || !boletoInput.trim()}>
                <Barcode size={16} /> Ler código do boleto
              </button>
            </form>
          </>
        ) : comparison ? (
          <PicPayReconciliation
            purchases={comparison.purchases}
            matches={comparison.matches}
            decisions={decisions}
            decide={(id, decision) => setDecisions((previous) => ({ ...previous, [id]: decision }))}
            back={() => {
              setComparison(undefined)
              setError('')
            }}
            confirm={() => void confirmComparison()}
            busy={disabled}
          />
        ) : (
          <form className="document-stack" onSubmit={submit}>
            <p className="document-file">
              <FileText size={17} /> <span>{source.name}</span>
            </p>
            <p className="muted">Confira as sugestões. Só as linhas selecionadas serão registradas.</p>
            {boletoNotice && (
              <p className="muted" role="status">
                {boletoNotice}
              </p>
            )}
            {pixNotice && (
              <p className="muted" role="status">
                {pixNotice}
              </p>
            )}
            <p className="muted">
              {rulesUnavailable
                ? 'Não foi possível carregar as categorias lembradas. Você pode revisar as sugestões.'
                : 'Ao registrar, o app lembra as categorias que você corrigir por compra neste espaço.'}
            </p>
            <div className="document-grid">
              {!picpayInvoice && document && !ourocard && (
                <label className="field">
                  Tipo do documento
                  <select
                    value={kind}
                    disabled={disabled || hadResults || document.codeOnly}
                    onChange={(event) => {
                      try {
                        suggestions(
                          document.text,
                          event.target.value as DocumentKind,
                          document.pix,
                          document.boleto,
                        )
                      } catch (reason) {
                        setError((reason as Error).message)
                      }
                    }}
                  >
                    <option value="boleto">
                      {document.pix && !document.boleto ? 'Conta avulsa com Pix' : 'Boleto'}
                    </option>
                    <option value="card">Cartão de crédito</option>
                    <option value="expense">Recibo ou outra despesa</option>
                  </select>
                </label>
              )}
              {card && !picpayInvoice && (
                <label className="field">
                  Cartão deste espaço
                  <select
                    value={cardId}
                    disabled={disabled || hadResults}
                    onChange={(event) => setCardId(event.target.value)}
                  >
                    <option value="">Selecione o cartão</option>
                    {cards.map((item) => (
                      <option key={item.id} value={item.id}>
                        {item.name}
                      </option>
                    ))}
                  </select>
                  {!cards.length && (
                    <small>{cardsError || 'Para registrar compras, cadastre o cartão em Cartões.'}</small>
                  )}
                </label>
              )}
              {card && !picpayInvoice && !ourocard && (
                <label className="document-check">
                  <input
                    type="checkbox"
                    checked={invoice}
                    disabled={disabled || hadResults}
                    onChange={(event) => setInvoice(event.target.checked)}
                  />
                  O documento é uma fatura
                </label>
              )}
              {card && invoice && (
                <label className="field">
                  Vencimento da fatura
                  <input
                    type="date"
                    min="1900-01-01"
                    max="2190-12-31"
                    value={due}
                    disabled={disabled || hadResults}
                    onChange={(event) => setDue(event.target.value)}
                  />
                </label>
              )}
            </div>
            {picpayInvoice && (
              <>
                <p className="muted">
                  Associe os finais da fatura aos cartões cadastrados. Escolha o mesmo cartão para os finais
                  que fazem parte da mesma fatura.
                </p>
                <div className="document-grid">
                  {picpayPdf && endings.length > 1 && cards.length > 0 && (
                    <label className="field">
                      Usar o mesmo cartão para toda a fatura
                      <select
                        value=""
                        disabled={disabled || hadResults}
                        onChange={(event) => {
                          const cardId = event.target.value
                          if (cardId)
                            setMappedCards(Object.fromEntries(endings.map((ending) => [ending, cardId])))
                        }}
                      >
                        <option value="">Escolher cartão</option>
                        {cards.map((item) => (
                          <option key={item.id} value={item.id}>
                            {item.name}
                          </option>
                        ))}
                      </select>
                    </label>
                  )}
                  {endings.map((ending) => (
                    <label className="field" key={ending}>
                      {ending === 'principal'
                        ? 'Cartão para lançamentos sem final impresso'
                        : 'Cartão para final ' + ending}
                      <select
                        value={mappedCards[ending] ?? suggestPicPayCard(ending, cards)}
                        disabled={
                          disabled || rows.some((row) => row.cardEnding === ending && saved.includes(row.id))
                        }
                        onChange={(event) => {
                          const value = event.target.value
                          setMappedCards((previous) => ({ ...previous, [ending]: value }))
                        }}
                      >
                        <option value="">Selecione o cartão</option>
                        {cards.map((item) => (
                          <option key={item.id} value={item.id}>
                            {item.name}
                          </option>
                        ))}
                      </select>
                    </label>
                  ))}
                </div>
                {!cards.length && (
                  <p className="muted">
                    {cardsError || 'Cadastre um cartão neste espaço para importar as compras.'}
                  </p>
                )}
                {(picpayInvoice.skipped > 0 || picpayInvoice.issues.length > 0) && (
                  <div className="notice">
                    {picpayInvoice.skipped > 0 && (
                      <p>
                        {picpayInvoice.skipped} pagamento(s), crédito(s) ou estorno(s) ficaram fora da
                        importação.
                      </p>
                    )}
                    {picpayInvoice.issues.length > 0 && (
                      <details>
                        <summary>
                          {picpayInvoice.issues.length} linha(s) com dados inválidos ficaram fora da prévia
                        </summary>
                        <ul>
                          {picpayInvoice.issues.map((issue) => (
                            <li key={issue.line}>
                              Linha {issue.line}. {issue.reason}
                            </li>
                          ))}
                        </ul>
                      </details>
                    )}
                  </div>
                )}
              </>
            )}
            {card && invoice && (
              <p className="notice">
                Confira o valor de cada parcela na fatura. O aplicativo gera a parcela exibida e as seguintes
                pelo mesmo valor. Corrija eventuais diferenças de centavos após conferir as próximas faturas.
              </p>
            )}
            {skipped > 0 && (
              <p className="muted">
                {skipped} linha(s) de crédito, pagamento ou com parcela inválida ficaram fora das sugestões.
              </p>
            )}
            {ourocard && ourocard.skipped + ourocard.future + ourocard.invalid > 0 && (
              <div className="notice">
                {ourocard.skipped > 0 && (
                  <p>{ourocard.skipped} pagamento(s), crédito(s) ou estorno(s) ignorados.</p>
                )}
                {ourocard.future > 0 && (
                  <p>
                    {ourocard.future} linha(s) da projeção da próxima fatura ficaram fora. As parcelas futuras
                    já são geradas a partir das compras selecionadas.
                  </p>
                )}
                {ourocard.invalid > 0 && (
                  <p>
                    {ourocard.invalid} linha(s) sem valor reconhecido em reais ou com dados incompletos.
                    Confira o PDF original.
                  </p>
                )}
              </div>
            )}
            {paginated && (
              <div className="document-review-bar">
                <p className="muted">
                  {rows.length} compras · {selected.length} selecionadas · {saved.length} registradas
                </p>
                {missingCategory > 0 && (
                  <label className="field">
                    Preencher {missingCategory} categorias em branco
                    <select
                      value=""
                      disabled={disabled}
                      onChange={(event) => {
                        const categoryId = event.target.value
                        if (!categoryId) return
                        setRows((previous) =>
                          previous.map((row) =>
                            row.selected && !row.categoryId && !saved.includes(row.id)
                              ? { ...row, categoryId, categoryEdited: true }
                              : row,
                          ),
                        )
                      }}
                    >
                      <option value="">Escolher categoria</option>
                      {summary.categories.map((category) => (
                        <option key={category.id} value={category.id}>
                          {category.name}
                        </option>
                      ))}
                    </select>
                  </label>
                )}
                {pageCount > 1 && (
                  <nav className="document-pages" aria-label="Páginas da fatura">
                    <button
                      type="button"
                      className="btn small"
                      disabled={disabled || page === 0}
                      onClick={() => setPage(page - 1)}
                    >
                      Anterior
                    </button>
                    <span aria-live="polite">
                      Página {page + 1} de {pageCount}
                    </span>
                    <button
                      type="button"
                      className="btn small"
                      disabled={disabled || page + 1 >= pageCount}
                      onClick={() => setPage(page + 1)}
                    >
                      Próxima
                    </button>
                  </nav>
                )}
              </div>
            )}
            <div className="document-rows">
              {visibleRows.map((row) => {
                const done = saved.includes(row.id)
                const inactive = disabled || done || !row.selected
                const value = moneyToCents(row.value)
                return (
                  <section key={row.id} className="document-row">
                    <div className="document-row-head">
                      <label className="document-check">
                        <input
                          type="checkbox"
                          checked={row.selected}
                          disabled={disabled || done}
                          onChange={(event) => patch(row.id, { selected: event.target.checked })}
                        />
                        {row.description || 'Lançamento ' + (row.id + 1)}
                      </label>
                      {done && <span className="tag green">Registrado</span>}
                    </div>
                    {row.cardEnding && (
                      <small>
                        {row.cardEnding === 'principal' ? 'Final não impresso' : 'Final ' + row.cardEnding}
                        {!picpayPdf && ' · ' + (row.bankCategory || 'Categoria de origem não informada')}
                      </small>
                    )}
                    <div className="document-grid">
                      <label className="field">
                        Descrição
                        <input
                          maxLength={120}
                          value={row.description}
                          disabled={inactive}
                          onChange={(event) => patch(row.id, { description: event.target.value })}
                        />
                      </label>
                      <label className="field">
                        {card ? 'Data da compra' : 'Primeiro vencimento'}
                        <input
                          type="date"
                          min="1900-01-01"
                          max={card ? summary.today : '2199-12-31'}
                          value={row.date}
                          disabled={inactive}
                          onChange={(event) => patch(row.id, { date: event.target.value })}
                        />
                      </label>
                      <label className="field">
                        {card && invoice ? 'Valor da parcela (R$)' : 'Valor total (R$)'}
                        <input
                          inputMode="decimal"
                          maxLength={18}
                          placeholder="0,00"
                          value={row.value}
                          disabled={inactive}
                          onChange={(event) => patch(row.id, { value: event.target.value })}
                        />
                      </label>
                      <label className="field">
                        Categoria
                        <select
                          value={row.categoryId}
                          disabled={inactive}
                          onChange={(event) => changeCategory(row.id, event.target.value)}
                        >
                          <option value="">{card ? 'Selecione' : 'Sem categoria'}</option>
                          {(row.categoryId === createOtherCategory ||
                            otherCategory === createOtherCategory) && (
                            <option value={createOtherCategory}>Outros</option>
                          )}
                          {summary.categories
                            .filter(
                              (category) =>
                                row.categoryId !== createOtherCategory || category.id !== otherCategory,
                            )
                            .map((category) => (
                              <option key={category.id} value={category.id}>
                                {category.name}
                              </option>
                            ))}
                        </select>
                        {row.categoryId &&
                          !row.categoryEdited &&
                          remembered.get(merchantKey(row.description)) === row.categoryId && (
                            <small>Lembrada</small>
                          )}
                      </label>
                      {card && invoice && (
                        <label className="field">
                          Parcela exibida
                          <input
                            type="number"
                            min={1}
                            max={120}
                            value={row.first || ''}
                            disabled={inactive}
                            onChange={(event) => patch(row.id, { first: Number(event.target.value) })}
                          />
                        </label>
                      )}
                      <label className="field">
                        Total de parcelas
                        <input
                          type="number"
                          min={1}
                          max={120}
                          value={row.count || ''}
                          disabled={inactive}
                          onChange={(event) => patch(row.id, { count: Number(event.target.value) })}
                        />
                      </label>
                    </div>
                    {card && invoice && row.count >= row.first && row.first > 0 && value > 0 && (
                      <small>
                        {row.first === row.count ? '1 parcela' : 'Parcelas ' + row.first + ' a ' + row.count}{' '}
                        · {brl(value * (row.count - row.first + 1))}
                        {due && ' · início em ' + dateLabel(due)}
                      </small>
                    )}
                    {failed[row.id] && (
                      <p className="error-text" role="alert">
                        {failed[row.id]}
                      </p>
                    )}
                  </section>
                )
              })}
            </div>
            {!paginated && rows.length < rowLimit && (
              <button
                type="button"
                className="btn small"
                disabled={disabled}
                onClick={() =>
                  setRows((previous) => [
                    ...previous,
                    {
                      ...blankRow,
                      id: previous.length,
                      value: '',
                      categoryId: otherCategory,
                      selected: true,
                    },
                  ])
                }
              >
                <Plus size={15} /> Adicionar linha
              </button>
            )}
            {document && !ourocard && !picpayPdf && (
              <details>
                <summary>Ver texto reconhecido</summary>
                <pre>
                  {document.text.slice(0, 32000) ||
                    'Nenhum texto reconhecido. Você pode preencher os campos manualmente.'}
                </pre>
              </details>
            )}
            <div className="modal-footer">
              <button
                type="button"
                className="btn"
                disabled={disabled}
                onClick={() => {
                  if (picpay) close()
                  else setDocument(undefined)
                  setError('')
                }}
              >
                Ler outro arquivo
              </button>
              <button className="btn primary" disabled={disabled || !selected.length}>
                {picpayInvoice
                  ? 'Conferir duplicidades'
                  : 'Registrar ' +
                    (selected.length === 1 ? '1 lançamento' : selected.length + ' lançamentos')}
              </button>
            </div>
          </form>
        )}
        {busy && (
          <p role="status" className="notice">
            {busy}
          </p>
        )}
        {error && (
          <p className="error-text" role="alert">
            {error}
          </p>
        )}
        <small className="muted">
          A leitura acontece neste navegador. A API recebe apenas os lançamentos confirmados.
        </small>
      </div>
    </Modal>
  )
}

export function DocumentImport(props: ViewProps) {
  const [open, setOpen] = useState(false)
  if (props.readOnly) return null
  return (
    <>
      <button type="button" className="btn small" onClick={() => setOpen(true)}>
        <FileScan size={16} /> Foto ou PDF
      </button>
      {open && <Review {...props} close={() => setOpen(false)} />}
    </>
  )
}

export function PicPayImport(props: ViewProps & { source: PicPaySource; close: () => void }) {
  if (props.readOnly) return null
  return <Review {...props} picpay={props.source} />
}
