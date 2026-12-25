import { useEffect, useState, type FormEvent } from 'react'
import { CreditCard, Plus, RotateCcw } from 'lucide-react'
import { brl, dateLabel, errorMessage, moneyToCents, months, type ViewProps } from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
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
}
type Editor =
  | { type: 'card' }
  | { type: 'purchase'; card: Card }
  | { type: 'pay'; card: Card; due: string; total: number }
  | { type: 'refund'; card: Card; item: Item }

export default function Cards({
  summary,
  year,
  month,
  refresh,
  readOnly,
  targetCard,
}: ViewProps & { targetCard?: string }) {
  const [cards, setCards] = useState<Card[]>()
  const [failure, setFailure] = useState('')
  const [revision, setRevision] = useState(0)
  const [editor, setEditor] = useState<Editor>()
  const { save, pending, error, setError } = useSubmission(() => {
    setEditor(undefined)
    setRevision((n) => n + 1)
    refresh()
  })
  useEffect(() => {
    const controller = new AbortController()
    setFailure('')
    api
      .get<Card[]>('/cartoes', { params: { ano: year, mes: month }, signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) setCards(data)
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setFailure(errorMessage(reason))
      })
    return () => controller.abort()
  }, [year, month, revision, summary])

  function open(value: Editor) {
    setError('')
    setEditor(value)
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!editor || readOnly || pending) return
    const data = new FormData(event.currentTarget)
    const read = (name: string) => String(data.get(name) ?? '').trim()
    const cents = moneyToCents(read('amount'))
    if ((editor.type === 'card' || editor.type === 'purchase') && !(cents > 0))
      return setError('Informe um valor positivo em reais.')
    if (editor.type === 'card') {
      void save(
        '/cartoes',
        {
          name: read('name'),
          limitCents: cents,
          closingDay: Number(read('closing')),
          dueDay: Number(read('due')),
          walletId: read('wallet'),
        },
        'Cartão adicionado.',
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
  const title =
    editor?.type === 'card'
      ? 'Novo cartão'
      : editor?.type === 'purchase'
        ? 'Nova compra'
        : editor?.type === 'pay'
          ? 'Pagar fatura'
          : 'Estornar compra'

  return (
    <div className="p-stack">
      <div className="p-line">
        <p className="muted">
          Faturas com vencimento em {months[month - 1].toLowerCase()} de {year}.
        </p>
        {!readOnly && wallets.length > 0 && (
          <button className="btn primary" onClick={() => open({ type: 'card' })}>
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
          const active = card.items.filter((item) => !item.reversedDate)
          const total = active.reduce((sum, item) => sum + item.amountCents, 0)
          const first = active[0]
          const settled = first?.paidDate
          const overdue = first && first.dueDate < summary.today
          return (
            <section className="panel" key={card.id}>
              <div className="panel-head">
                <h2 className="p-heading">
                  <CreditCard />
                  {card.name}
                </h2>
                {!readOnly && (
                  <button
                    className="btn small"
                    disabled={!summary.categories.length}
                    onClick={() => open({ type: 'purchase', card })}
                  >
                    <Plus />
                    Nova compra
                  </button>
                )}
              </div>
              <div className="panel-body">
                {!summary.categories.length && (
                  <p className="muted">Cadastre uma categoria para registrar compras.</p>
                )}
                <div className="p-invoice">
                  <div className="p-card">
                    <span>Limite disponível hoje</span>
                    <strong>{brl(card.limitCents - card.openCents)}</strong>
                    <progress
                      aria-label="Limite utilizado"
                      className="p-progress"
                      max={card.limitCents}
                      value={card.openCents}
                    />
                    <span>
                      {brl(card.openCents)} utilizados de {brl(card.limitCents)}
                    </span>
                  </div>
                  <div className="p-bill">
                    <div className="p-line">
                      <span>Fatura de {months[month - 1].toLowerCase()}</span>
                      {first && (
                        <span className={'tag ' + (settled ? 'green' : overdue ? 'red' : 'amber')}>
                          {settled ? 'Paga' : overdue ? 'Vencida' : 'Em aberto'}
                        </span>
                      )}
                    </div>
                    <strong>{brl(total)}</strong>
                    <p className="muted">
                      Fecha no dia {card.closingDay} ·{' '}
                      {first ? 'Vence em ' + dateLabel(first.dueDate) : 'Vence no dia ' + card.dueDay}
                    </p>
                    {settled ? (
                      <span className="tag green">Paga em {dateLabel(settled)}</span>
                    ) : (
                      first &&
                      !readOnly && (
                        <button
                          className="btn primary small"
                          onClick={() => open({ type: 'pay', card, due: first.dueDate, total })}
                        >
                          Pagar fatura
                        </button>
                      )
                    )}
                  </div>
                </div>
                {!card.items.length && <p className="empty">Nenhuma parcela vence neste mês.</p>}
                {card.items.map((item) => (
                  <article className="p-item p-line" key={item.id}>
                    <div>
                      <strong>{item.description}</strong>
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
                      </div>
                    </div>
                    <div className="p-actions">
                      <strong>{brl(item.amountCents)}</strong>
                      {item.reversedDate ? (
                        <span className="tag">Estornada em {dateLabel(item.reversedDate)}</span>
                      ) : (
                        !readOnly && (
                          <button className="btn small" onClick={() => open({ type: 'refund', card, item })}>
                            <RotateCcw />
                            Estornar
                          </button>
                        )
                      )}
                    </div>
                  </article>
                ))}
              </div>
            </section>
          )
        })}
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
              {editor.type === 'card' && (
                <>
                  <label className="field">
                    Apelido
                    <input name="name" required maxLength={80} placeholder="Ex. Cartão principal" />
                  </label>
                  <label className="field">
                    Limite (R$)
                    <input name="amount" inputMode="decimal" required placeholder="0,00" />
                  </label>
                  <label className="field">
                    Dia de fechamento
                    <input name="closing" type="number" min="1" max="31" required />
                  </label>
                  <label className="field">
                    Dia de vencimento
                    <input name="due" type="number" min="1" max="31" required />
                  </label>
                  <label className="field span2">
                    Conta padrão para pagamento
                    <select name="wallet" required>
                      {wallets}
                    </select>
                  </label>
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
              {editor.type !== 'card' && (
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
              <button type="button" className="btn" disabled={pending} onClick={() => setEditor(undefined)}>
                Cancelar
              </button>
              <button
                className={'btn ' + (editor.type === 'refund' ? 'danger' : 'primary')}
                disabled={pending}
              >
                {pending
                  ? 'Salvando…'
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
