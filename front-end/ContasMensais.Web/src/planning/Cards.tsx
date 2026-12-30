import { merchantDisplay } from '../merchantDisplay'
import { useEffect, useState, type FormEvent } from 'react'
import { ChevronDown, CreditCard, Ellipsis, Mail, Pencil, Plus, RotateCcw, Trash2 } from 'lucide-react'
import { brl, dateLabel, defaultWallet, errorMessage, moneyText, moneyToCents, months, type ViewProps } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import EditPurchase from './EditPurchase'
import SendMail from './SendMail'
import { useSubmission } from './useSubmission'
import './planning.css'

type Item = {
  id: string
  purchaseId: string
  purchaseDate: string
  reversedDate: string | null
  description: string
  dueDate: string
  paidDate: string | null
  amountCents: number
  installment: number
  installmentCount: number
  contractCents: number
}
type Card = {
  id: string
  name: string
  walletId: string
  closingDay: number
  dueDay: number
  limitCents: number
  openCents: number
  version: number
  items: Item[]
  outlook: {
    nextDueDate: string | null
    nextCents: number
    installmentCount: number
    installmentCents: number
  } | null
}
type Editor =
  | { type: 'card' }
  | { type: 'edit'; card: Card }
  | { type: 'delete'; card: Card }
  | { type: 'purchase'; card: Card }
  | { type: 'pay'; card: Card; due: string; total: number }
  | { type: 'refund'; card: Card; item: Item }

function invoicesByDate(items: Item[]) {
  const invoices = new Map<string, Item[]>()
  for (const item of items) {
    if (item.reversedDate) continue
    const sameDate = invoices.get(item.dueDate)
    if (sameDate) sameDate.push(item)
    else invoices.set(item.dueDate, [item])
  }
  return [...invoices].sort(([a], [b]) => a.localeCompare(b))
}

function billStatus(due: string, today: string, paid: string | null, showPaidDate = false) {
  if (paid) return { text: showPaidDate ? 'Paga em ' + dateLabel(paid) : 'Paga', tone: 'green' }
  if (due < today) return { text: 'Vencida', tone: 'red' }
  if (due === today) return { text: 'Hoje', tone: 'amber' }
  return { text: 'Em aberto', tone: '' }
}

export default function Cards({
  summary,
  year,
  month,
  refresh,
  readOnly,
  targetCard,
  viewInvoice,
}: ViewProps & { targetCard?: string; viewInvoice: (cardId: string, date: string) => void }) {
  const [cards, setCards] = useState<Card[]>()
  const [expanded, setExpanded] = useState<string | undefined>(targetCard)
  const [purchaseLimit, setPurchaseLimit] = useState(15)
  const [failure, setFailure] = useState('')
  const [revision, setRevision] = useState(0)
  const [editor, setEditor] = useState<Editor>()
  const [purchaseEdit, setPurchaseEdit] = useState<{ card: Card; item: Item }>()
  const [mailing, setMailing] = useState<{ card: Card; due: string }>()
  const [editedDueDay, setEditedDueDay] = useState('')
  const [moveInvoice, setMoveInvoice] = useState(false)
  function refreshCards() {
    setRevision((n) => n + 1)
    refresh()
  }
  const { save, pending, error, setError } = useSubmission(() => {
    setEditor(undefined)
    refreshCards()
  })
  useEffect(() => {
    const controller = new AbortController()
    setFailure('')
    api
      .get<Card[]>('/cartoes', { params: { ano: year, mes: month, visao: true }, signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) setCards(data)
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setFailure(errorMessage(reason))
      })
    return () => controller.abort()
  }, [year, month, revision, summary])
  useEffect(() => {
    function closeMenus(event: PointerEvent) {
      for (const menu of document.querySelectorAll<HTMLDetailsElement>('.purchase-actions[open]')) {
        if (!menu.contains(event.target as Node)) menu.open = false
      }
    }
    document.addEventListener('pointerdown', closeMenus)
    return () => document.removeEventListener('pointerdown', closeMenus)
  }, [])

  function open(value: Editor) {
    setError('')
    setEditedDueDay(value.type === 'edit' ? String(value.card.dueDay) : '')
    setMoveInvoice(false)
    setEditor(value)
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!editor || readOnly || pending) return
    if (editor.type === 'delete') {
      void save(
        '/cartoes/' + editor.card.id + '/excluir',
        { version: editor.card.version },
        'Cartão excluído.',
      )
      return
    }
    const data = new FormData(event.currentTarget)
    const read = (name: string) => String(data.get(name) ?? '').trim()
    const cents = moneyToCents(read('amount'))
    if ((editor.type === 'card' || editor.type === 'edit' || editor.type === 'purchase') && !(cents > 0))
      return setError('Informe um valor positivo em reais.')
    if (editor.type === 'card' || editor.type === 'edit') {
      const terms = {
        limitCents: cents,
        closingDay: Number(read('closing')),
        dueDay: Number(read('due')),
        walletId: read('wallet'),
      }
      if (editor.type === 'card')
        void save('/cartoes', { ...terms, name: read('name') }, 'Cartão adicionado.')
      else
        void save(
          '/cartoes/' + editor.card.id,
          {
            ...terms,
            version: editor.card.version,
            ...(data.has('moveInvoice')
              ? { moveOpenInvoiceMonth: `${year}-${String(month).padStart(2, '0')}-01` }
              : {}),
          },
          'Cartão atualizado.',
          'put',
        )
      return
    }
    const path = '/cartoes/' + editor.card.id
    const command = { date: read('date'), version: editor.card.version }
    if (editor.type === 'purchase') {
      void save(
        path + '/compras',
        {
          description: read('name'),
          categoryId: read('category'),
          purchaseDate: read('date'),
          amountCents: cents,
          count: Number(read('count')),
        },
        'Compra registrada. Consulte as parcelas no mês de vencimento da fatura.',
      )
    } else if (editor.type === 'pay') {
      void save(
        path + '/faturas/' + editor.due + '/pagar',
        { ...command, walletId: read('wallet') },
        'Fatura paga.',
      )
    } else {
      void save(path + '/compras/' + editor.item.purchaseId + '/estornar', command, 'Compra estornada.')
    }
  }

  if (failure)
    return (
      <div className="panel p-error" role="alert">
        {failure}
        <button className="btn" onClick={() => setRevision((n) => n + 1)}>
          Tentar novamente
        </button>
      </div>
    )
  if (!cards) return <Loading />
  const wallets = summary.wallets.map((w) => (
    <option key={w.id} value={w.id}>
      {w.name}
    </option>
  ))
  const titles = {
    card: 'Novo cartão',
    edit: 'Editar cartão',
    delete: 'Excluir cartão',
    purchase: 'Nova compra',
    pay: 'Pagar fatura',
    refund: 'Estornar compra',
  }
  const title = editor ? titles[editor.type] : ''
  const selectedMonth = months[month - 1].toLowerCase()
  const editing = editor?.type === 'edit' ? editor.card : undefined
  const openItems = editing?.items.filter((item) => !item.reversedDate && !item.paidDate) ?? []
  const day = Number(editedDueDay)
  const destination =
    Number.isInteger(day) && day >= 1 && day <= 31
      ? `${year}-${String(month).padStart(2, '0')}-${String(Math.min(day, new Date(Date.UTC(year, month, 0)).getUTCDate())).padStart(2, '0')}`
      : ''
  const moved = openItems.filter((item) => item.dueDate !== destination)
  const destinationPaid = !!(
    moveInvoice &&
    destination &&
    moved.length &&
    editing?.items.some((item) => item.dueDate === destination && item.paidDate && !item.reversedDate)
  )

  return (
    <div className="p-stack">
      <div className="p-line">
        <p className="muted">
          Faturas com vencimento em {months[month - 1].toLowerCase()} de {year}.
        </p>
        {!readOnly && wallets.length > 0 && (
          <button
            className={'btn' + (cards.some((card) => card.id === expanded) ? '' : ' primary')}
            onClick={() => open({ type: 'card' })}
          >
            <Plus />
            Novo cartão
          </button>
        )}
      </div>
      {!cards.length && (
        <section className="panel empty">
          <CreditCard size={32} />
          <h2>Nenhum cartão cadastrado</h2>
          <p>
            {wallets.length
              ? 'Use um apelido para acompanhar o limite e as próximas faturas.'
              : 'Adicione primeiro uma conta financeira para pagar as faturas.'}
          </p>
        </section>
      )}
      {[...cards]
        .sort((a, b) => Number(b.id === targetCard) - Number(a.id === targetCard))
        .map((card) => {
          const invoices = invoicesByDate(card.items)
          const invoiceSummary = invoices.find(([, items]) => !items[0].paidDate) ?? invoices[0]
          const compactStatus =
            invoiceSummary && billStatus(invoiceSummary[0], summary.today, invoiceSummary[1][0].paidDate)
          const firstOpenDue = invoices.find(([, items]) => !items[0].paidDate)?.[0]
          const invoiceTotal = invoices
            .flatMap(([, items]) => items)
            .reduce((sum, item) => sum + item.amountCents, 0)
          const paymentAccount = summary.wallets.find((w) => w.id === card.walletId)?.name
          const outlook = card.outlook
          const nextDue = outlook?.nextDueDate
          const isExpanded = expanded === card.id
          const panelId = 'card-details-' + card.id
          return (
            <section className="panel" key={card.id}>
              <div className="panel-head p-card-header">
                <div>
                  <h2>
                    <button
                      type="button"
                      className="p-heading p-card-toggle"
                      aria-expanded={isExpanded}
                      aria-controls={panelId}
                      onClick={() => {
                        setExpanded(isExpanded ? undefined : card.id)
                        setPurchaseLimit(15)
                      }}
                    >
                      <CreditCard aria-hidden="true" />
                      {card.name}
                      <ChevronDown className="p-card-chevron" aria-hidden="true" />
                    </button>
                  </h2>
                  {!isExpanded && (
                    <div className="muted p-card-compact">
                      {invoiceSummary && (
                        <span>
                          Fatura de {selectedMonth} <strong>{brl(invoiceTotal)}</strong>
                        </span>
                      )}
                      {invoiceSummary && compactStatus && (
                        <span>
                          {invoiceSummary[1][0].paidDate ? 'Vencimento' : 'Vence em'}{' '}
                          {dateLabel(invoiceSummary[0])}
                          <span className={'tag ' + compactStatus.tone}>{compactStatus.text}</span>
                          {invoices.length > 1 && <small>+{invoices.length - 1} no mês</small>}
                        </span>
                      )}
                      {!invoiceSummary && <span>Sem fatura no mês</span>}
                      <span>
                        Limite disponível{' '}
                        <strong>{brl(Math.max(0, card.limitCents - card.openCents))}</strong>
                      </span>
                    </div>
                  )}
                </div>
                {!readOnly && (
                  <div className="p-actions">
                    <button
                      className="btn small"
                      aria-label={'Editar cartão ' + card.name}
                      onClick={() => open({ type: 'edit', card })}
                    >
                      <Pencil /> Editar cartão
                    </button>
                    <button
                      className={'btn small' + (isExpanded && !firstOpenDue ? ' primary' : '')}
                      disabled={!summary.categories.length}
                      onClick={() => open({ type: 'purchase', card })}
                    >
                      <Plus /> Nova compra
                    </button>
                  </div>
                )}
              </div>
              {isExpanded ? (
                <div className="panel-body" id={panelId}>
                  {!summary.categories.length && (
                    <p className="muted">Cadastre uma categoria para registrar compras.</p>
                  )}
                  {invoices.length > 0 && (
                    <div className="p-bills">
                      {invoices.map(([due, items]) => {
                        const total = items.reduce((sum, item) => sum + item.amountCents, 0)
                        const settled = items[0].paidDate
                        const status = billStatus(due, summary.today, settled, true)
                        return (
                          <div className="p-bill" key={due}>
                            <div className="p-line">
                              <h3>
                                Fatura · {due.slice(8, 10)} de {months[month - 1].toLowerCase()}
                              </h3>
                              <span className={'tag ' + status.tone}>{status.text}</span>
                            </div>
                            <strong>{brl(total)}</strong>
                            <p className="muted">Vence em {dateLabel(due)}</p>
                            <div className="p-actions">
                              {!settled && !readOnly && (
                                <button
                                  className={'btn small' + (due === firstOpenDue ? ' primary' : '')}
                                  aria-label={'Pagar fatura de ' + dateLabel(due)}
                                  onClick={() => open({ type: 'pay', card, due, total })}
                                >
                                  Pagar fatura
                                </button>
                              )}
                              <button
                                className="btn small"
                                aria-label={'Enviar por e-mail a fatura de ' + dateLabel(due)}
                                onClick={() => setMailing({ card, due })}
                              >
                                <Mail /> Enviar por e-mail
                              </button>
                            </div>
                          </div>
                        )
                      })}
                    </div>
                  )}
                  <div className="p-invoice">
                    <div className="p-card">
                      <span>Limite disponível hoje</span>
                      <strong>{brl(Math.max(0, card.limitCents - card.openCents))}</strong>
                      <progress
                        aria-label="Limite utilizado"
                        className="p-progress"
                        max={card.limitCents}
                        value={Math.min(card.openCents, card.limitCents)}
                      />
                      <span>
                        <span className="p-card-amount">{brl(card.openCents)}</span> utilizados de{' '}
                        <span className="p-card-amount">{brl(card.limitCents)}</span>
                      </span>
                      {card.openCents > card.limitCents && (
                        <span>
                          <span className="p-card-amount">{brl(card.openCents - card.limitCents)}</span> acima
                          do limite
                        </span>
                      )}
                      <div className="p-card-settings">
                        <span>
                          Fechamento dia {card.closingDay} · Vencimento dia {card.dueDay}
                        </span>
                        {paymentAccount && <span>Conta padrão · {paymentAccount}</span>}
                      </div>
                    </div>
                    <div className="p-card-metrics">
                      <div className="p-bill">
                        <div>
                          <span>Próxima fatura em aberto</span>
                          {nextDue && (
                            <small className="muted">
                              {months[Number(nextDue.slice(5, 7)) - 1]} de {nextDue.slice(0, 4)}
                            </small>
                          )}
                        </div>
                        <strong>{nextDue ? brl(outlook.nextCents) : '—'}</strong>
                        {nextDue ? (
                          <button
                            className="link"
                            onClick={() => viewInvoice(card.id, nextDue)}
                            aria-label={'Ver fatura de ' + dateLabel(nextDue)}
                          >
                            {dateLabel(nextDue)}
                          </button>
                        ) : (
                          <small className="muted">Sem fatura após este mês</small>
                        )}
                      </div>
                      <div className="p-bill">
                        <span>
                          Parcelas após {selectedMonth} de {year}
                        </span>
                        <strong>{brl(outlook?.installmentCents ?? 0)}</strong>
                        <small className="muted">
                          {outlook?.installmentCount ?? 0}{' '}
                          {outlook?.installmentCount === 1 ? 'parcela em aberto' : 'parcelas em aberto'}
                        </small>
                        {!!outlook?.installmentCount && (
                          <small className="muted">Inclui parcelas da próxima fatura, quando houver.</small>
                        )}
                      </div>
                    </div>
                  </div>
                  {!invoices.length && <p className="muted">Sem fatura no mês selecionado.</p>}
                  {card.items.length > 0 && (
                    <details className="p-purchase-list">
                      <summary>Compras do mês ({card.items.length})</summary>
                      {card.items.slice(0, purchaseLimit).map((item) => {
                        const name = merchantDisplay(item.description)
                        return (
                          <article className="p-item p-line p-purchase" key={item.id}>
                            <div>
                              <strong>{name}</strong>
                              <div className="muted">
                                {dateLabel(item.purchaseDate)} ·{' '}
                                {item.installmentCount > 1
                                  ? 'Parcela ' +
                                    item.installment +
                                    '/' +
                                    item.installmentCount +
                                    ' de uma compra de ' +
                                    brl(item.contractCents)
                                  : 'À vista'}
                                {invoices.length > 1 && ' · Fatura de ' + dateLabel(item.dueDate)}
                              </div>
                              {name !== item.description && (
                                <details className="merchant-source">
                                  <summary>Descrição original</summary>
                                  <span>{item.description}</span>
                                </details>
                              )}
                            </div>
                            <div className="p-actions">
                              <strong>{brl(item.amountCents)}</strong>
                              {item.reversedDate ? (
                                <span className="tag">Estornada em {dateLabel(item.reversedDate)}</span>
                              ) : (
                                !readOnly && (
                                  <details
                                    className="purchase-actions"
                                    onBlur={(event) => {
                                      const next = event.relatedTarget
                                      if (next && !event.currentTarget.contains(next))
                                        event.currentTarget.open = false
                                    }}
                                    onKeyDown={(event) => {
                                      if (event.key !== 'Escape' || !event.currentTarget.open) return
                                      event.currentTarget.open = false
                                      event.currentTarget.querySelector('summary')?.focus()
                                    }}
                                  >
                                    <summary className="btn small" aria-label={'Ações de ' + name}>
                                      <Ellipsis aria-hidden="true" />
                                    </summary>
                                    <div className="purchase-actions-options">
                                      <button
                                        type="button"
                                        className="btn small"
                                        onClick={(event) => {
                                          event.currentTarget.closest('details')?.removeAttribute('open')
                                          setPurchaseEdit({ card, item })
                                        }}
                                      >
                                        <Pencil /> Editar compra
                                      </button>
                                      <button
                                        type="button"
                                        className="btn small"
                                        onClick={(event) => {
                                          event.currentTarget.closest('details')?.removeAttribute('open')
                                          open({ type: 'refund', card, item })
                                        }}
                                      >
                                        <RotateCcw /> Estornar
                                      </button>
                                    </div>
                                  </details>
                                )
                              )}
                            </div>
                          </article>
                        )
                      })}
                      {purchaseLimit < card.items.length && (
                        <button
                          type="button"
                          className="btn small"
                          onClick={() => setPurchaseLimit((value) => value + 15)}
                        >
                          Mostrar mais compras ({card.items.length - purchaseLimit} restantes)
                        </button>
                      )}
                    </details>
                  )}
                </div>
              ) : (
                <div id={panelId} hidden />
              )}
            </section>
          )
        })}
      {mailing && (
        <SendMail
          kind="fatura"
          title="Enviar fatura por e-mail"
          subtitle={mailing.card.name + ' · vencimento em ' + dateLabel(mailing.due)}
          body={{ cardId: mailing.card.id, due: mailing.due }}
          onClose={() => setMailing(undefined)}
        >
          O e-mail leva o total e a lista de compras desta fatura, com datas, parcelas e valores.
        </SendMail>
      )}
      {purchaseEdit && !readOnly && (
        <EditPurchase
          path={'/cartoes/' + purchaseEdit.card.id + '/compras/' + purchaseEdit.item.purchaseId}
          cardName={purchaseEdit.card.name}
          onClose={() => setPurchaseEdit(undefined)}
          onSaved={() => {
            setPurchaseEdit(undefined)
            refreshCards()
          }}
        />
      )}
      {editor && !readOnly && (
        <Modal
          title={title}
          onClose={() => !pending && setEditor(undefined)}
          subtitle={
            editor.type === 'card'
              ? 'Use um apelido. Não informe o número ou o código de segurança.'
              : editor.card.name
          }
        >
          <form onSubmit={submit}>
            <div className="form-grid">
              {(editor.type === 'card' || editor.type === 'edit') && (
                <>
                  {editor.type === 'card' && (
                    <label className="field">
                      Apelido
                      <input name="name" required maxLength={80} placeholder="Ex. Cartão principal" />
                    </label>
                  )}
                  <label className="field">
                    Limite (R$)
                    <input
                      name="amount"
                      inputMode="decimal"
                      required
                      placeholder="0,00"
                      defaultValue={editing && moneyText(editing.limitCents)}
                    />
                  </label>
                  <label className="field">
                    Dia de fechamento
                    <input
                      name="closing"
                      type="number"
                      min="1"
                      max="31"
                      defaultValue={editing?.closingDay}
                      required
                    />
                  </label>
                  <label className="field">
                    Dia de vencimento
                    <input
                      name="due"
                      type="number"
                      min="1"
                      max="31"
                      value={editing ? editedDueDay : undefined}
                      onChange={editing ? (event) => setEditedDueDay(event.target.value) : undefined}
                      required
                    />
                  </label>
                  <label className="field span2">
                    Conta padrão para pagamento
                    <select name="wallet" defaultValue={editing?.walletId ?? defaultWallet(summary)?.id} required>
                      {wallets}
                    </select>
                  </label>
                  {editing && (
                    <>
                      {openItems.length > 0 && (
                        <label className="span2 document-check">
                          <input
                            type="checkbox"
                            name="moveInvoice"
                            checked={moveInvoice}
                            onChange={(event) => setMoveInvoice(event.target.checked)}
                          />
                          Aplicar o vencimento às compras em aberto de {months[month - 1].toLowerCase()} de{' '}
                          {year}
                        </label>
                      )}
                      {moveInvoice &&
                        destination &&
                        (destinationPaid ? (
                          <p className="span2 error-text" role="alert">
                            Já existe uma fatura paga em {dateLabel(destination)}. Escolha outro dia para
                            reunir as compras.
                          </p>
                        ) : (
                          <div className="span2 p-notice" aria-live="polite">
                            <strong>
                              {brl(openItems.reduce((sum, item) => sum + item.amountCents, 0))} na fatura de{' '}
                              {dateLabel(destination)}
                            </strong>
                            <div>
                              {moved.length === 0
                                ? 'Nenhum lançamento em aberto precisa mudar de data.'
                                : moved.length === 1
                                  ? '1 lançamento em aberto vai mudar de data.'
                                  : moved.length + ' lançamentos em aberto vão mudar de data.'}
                            </div>
                          </div>
                        ))}
                      <p className="span2 muted">
                        O novo ciclo vale para as próximas compras. Ao marcar a opção, as compras em aberto do
                        mês selecionado ficam reunidas no novo vencimento. Os pagamentos são preservados.
                      </p>
                    </>
                  )}
                </>
              )}
              {editor.type === 'purchase' && (
                <>
                  <label className="field span2">
                    Descrição
                    <input name="name" maxLength={120} required />
                  </label>
                  <label className="field">
                    Total da compra (R$)
                    <input inputMode="decimal" name="amount" required placeholder="0,00" />
                  </label>
                  <label className="field">
                    Parcelas
                    <input name="count" type="number" min="1" max="120" defaultValue="1" required />
                  </label>
                  <label className="field">
                    Categoria
                    <select name="category" required>
                      {summary.categories.map((c) => (
                        <option value={c.id} key={c.id}>
                          {c.name}
                        </option>
                      ))}
                    </select>
                  </label>
                </>
              )}
              {editor.type === 'pay' && (
                <>
                  <p className="span2 p-notice">
                    Serão pagos {brl(editor.total)} da fatura de {dateLabel(editor.due)}. As parcelas já estão
                    nas despesas.
                  </p>
                  <label className="field">
                    Conta de pagamento
                    <select name="wallet" defaultValue={editor.card.walletId} required>
                      {wallets}
                    </select>
                  </label>
                </>
              )}
              {editor.type === 'refund' && (
                <p className="span2 p-notice">
                  Estornar toda a compra “{editor.item.description}” de {brl(editor.item.contractCents)}? As{' '}
                  {editor.item.installmentCount} parcela(s) serão canceladas. Valores pagos voltam às contas
                  de origem na data informada. Confirme apenas se o dinheiro foi devolvido.
                </p>
              )}
              {editor.type === 'delete' && (
                <p className="span2 muted">
                  Só é possível excluir cartões sem compras ou faturas no histórico.
                </p>
              )}
              {(editor.type === 'purchase' || editor.type === 'pay' || editor.type === 'refund') && (
                <label className="field">
                  {editor.type === 'pay'
                    ? 'Data do pagamento'
                    : editor.type === 'refund'
                      ? 'Data do estorno'
                      : 'Data da compra'}
                  <input type="date" name="date" max={summary.today} defaultValue={summary.today} required />
                </label>
              )}
              {(editor.type === 'purchase' || editor.type === 'card') && (
                <p className="span2 muted">
                  Compras no dia do fechamento entram no próximo ciclo. Cada parcela aparece no mês de
                  vencimento. Se o dia não existir, vale o último dia do mês.
                </p>
              )}
            </div>
            {error && (
              <p className="error-text" role="alert">
                {error}
              </p>
            )}
            <div className="modal-footer">
              {editing && (
                <button
                  type="button"
                  className="btn danger"
                  disabled={pending}
                  onClick={() => open({ type: 'delete', card: editing })}
                >
                  <Trash2 /> Excluir cartão
                </button>
              )}
              <button type="button" className="btn" disabled={pending} onClick={() => setEditor(undefined)}>
                Cancelar
              </button>
              {editor.type === 'edit' && error && (
                <button
                  type="button"
                  className="btn"
                  disabled={pending}
                  onClick={() => {
                    setEditor(undefined)
                    setRevision((value) => value + 1)
                  }}
                >
                  Recarregar cadastro
                </button>
              )}
              <button
                className={
                  'btn ' + (editor.type === 'refund' || editor.type === 'delete' ? 'danger' : 'primary')
                }
                disabled={pending || destinationPaid}
              >
                {pending
                  ? editor.type === 'delete'
                    ? 'Excluindo…'
                    : 'Salvando…'
                  : editor.type === 'delete'
                    ? 'Confirmar exclusão'
                    : editor.type === 'refund'
                      ? 'Estornar compra'
                      : editor.type === 'pay'
                        ? 'Confirmar pagamento'
                        : 'Salvar'}
              </button>
            </div>
          </form>
        </Modal>
      )}
    </div>
  )
}
