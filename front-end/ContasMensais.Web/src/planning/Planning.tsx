import { useEffect, useState, type FormEvent } from 'react'
import { Copy, Pencil, Plus, Target, Trash2, WalletCards } from 'lucide-react'
import {
  brl,
  dateLabel,
  errorMessage,
  moneyText,
  moneyToCents,
  months,
  type Budget,
  type ViewProps,
} from '../finance'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import CopyBudgets from './CopyBudgets'
import PurchaseCheck from './PurchaseCheck'
import { reserveTotal } from './purchase-verdict'
import { goalPace, goalProgress, type Goal } from './goal-progress'
import SpendingDetail from './SpendingDetail'
import { RecurringPanel } from './RecurringCharges'
import { useSubmission } from './useSubmission'
import './planning.css'

type Plan = { budgets: Budget[]; previous: Budget[]; goals: Goal[] }
type Editor = { type: 'budget'; budget?: Budget } | { type: 'goal'; goal?: Goal }

function Progress({
  current,
  target,
  title,
  budget = false,
}: {
  current: number
  target: number
  title: string
  budget?: boolean
}) {
  const ratio = current / target
  const color = !budget || ratio < 0.8 ? 'green' : ratio < 1 ? 'amber' : 'red'
  const label = !budget
    ? ratio >= 1
      ? 'Concluída'
      : 'Em andamento'
    : ratio > 1
      ? 'Acima do limite'
      : ratio === 1
        ? 'Limite atingido'
        : ratio >= 0.8
          ? 'Perto do limite'
          : 'Dentro do limite'
  return (
    <>
      <div className="p-line p-values">
        <span>
          <strong>{brl(current)}</strong> de {brl(target)}
        </span>
        <span className={'tag ' + color}>
          {label} · {Math.floor(ratio * 100)}%
        </span>
      </div>
      <progress
        className={'p-progress ' + color}
        aria-label={title}
        value={Math.min(current, target)}
        max={target}
      />
    </>
  )
}

export default function Planning({ summary, year, month, refresh, readOnly }: ViewProps) {
  const [plan, setPlan] = useState<Plan>()
  const [loadError, setLoadError] = useState('')
  const [revision, setRevision] = useState(0)
  const [editor, setEditor] = useState<Editor>()
  const [copying, setCopying] = useState(false)
  const [removing, setRemoving] = useState(false)
  const [checking, setChecking] = useState(false)
  const [goalKind, setGoalKind] = useState<Goal['kind']>('reserva')
  const [goalWallet, setGoalWallet] = useState('')
  const [detail, setDetail] = useState<{ id: string; name: string }>()
  const { pending, error, setError, save } = useSubmission(() => {
    setEditor(undefined)
    setRevision((n) => n + 1)
    refresh()
  })

  useEffect(() => {
    const controller = new AbortController()
    const options = { signal: controller.signal }
    setLoadError('')
    Promise.all([
      api.get<Budget[]>('/orcamentos', { ...options, params: { ano: year, mes: month } }),
      api.get<Goal[]>('/metas', options),
      // Serve só para oferecer a cópia. Uma falha aqui não impede abrir o planejamento.
      api
        .get<Budget[]>('/orcamentos', {
          ...options,
          params: month === 1 ? { ano: year - 1, mes: 12 } : { ano: year, mes: month - 1 },
        })
        .then((response) => response.data)
        .catch((): Budget[] => []),
    ])
      .then(([budgets, goals, previous]) => {
        if (!controller.signal.aborted) setPlan({ budgets: budgets.data, goals: goals.data, previous })
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setLoadError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [year, month, revision, summary])

  function open(next: Editor) {
    setError('')
    setRemoving(false)
    if (next.type === 'goal') {
      setGoalKind(next.goal?.kind ?? 'reserva')
      setGoalWallet(next.goal?.walletId ?? '')
    }
    setEditor(next)
  }
  function removeBudget(budget: Budget) {
    if (readOnly || pending) return
    if (!removing) return setRemoving(true)
    void save(
      '/orcamentos/excluir',
      { year, month, categoryId: budget.categoryId, version: budget.version },
      'Limite excluído.',
    )
  }
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!editor || !plan || readOnly || pending) return
    const data = new FormData(event.currentTarget)
    const field = (name: string) => String(data.get(name) ?? '').trim()
    if (editor.type === 'budget') {
      const limitCents = moneyToCents(field('limit'))
      if (!(limitCents > 0)) return setError('Informe um limite positivo em reais.')
      void save(
        '/orcamentos',
        {
          year,
          month,
          categoryId: editor.budget?.categoryId ?? field('category'),
          limitCents,
          version: editor.budget?.version ?? 0,
        },
        'Orçamento salvo.',
        'put',
      )
    } else {
      const targetCents = moneyToCents(field('target'))
      const wallet = goalKind === 'reserva' ? summary.wallets.find((w) => w.id === goalWallet) : undefined
      // Guarda uma cópia do saldo, usada se a conta for desligada da meta.
      const currentCents = wallet
        ? Math.min(Math.max(0, wallet.balanceCents), targetCents)
        : moneyToCents(field('current') || '0')
      if (!(targetCents > 0 && currentCents >= 0 && currentCents <= targetCents))
        return setError('O objetivo deve ser positivo e o progresso deve ficar entre zero e o objetivo.')
      const goal = editor.goal
      void save(
        goal ? '/metas/' + goal.id : '/metas',
        {
          name: field('name'),
          kind: goalKind,
          targetCents,
          currentCents,
          dueDate: field('due') || null,
          walletId: wallet?.id ?? null,
          version: goal?.version ?? 0,
        },
        'Meta salva.',
        goal ? 'put' : 'post',
      )
    }
  }

  if (loadError)
    return (
      <div className="panel p-error" role="alert">
        {loadError}
        <button className="btn" onClick={() => setRevision((n) => n + 1)}>
          Tentar novamente
        </button>
      </div>
    )
  if (!plan) return <Loading />
  const { budgets, goals, previous } = plan
  const copyable = previous.filter((p) => !budgets.some((b) => b.categoryId === p.categoryId))
  const categories = summary.categories.filter((c) => !budgets.some((b) => b.categoryId === c.id))
  const budget = editor?.type === 'budget' ? editor.budget : undefined
  const goal = editor?.type === 'goal' ? editor.goal : undefined
  const freeWallets = (summary.wallets ?? []).filter((w) => !goals.some((g) => g.walletId === w.id && g.id !== goal?.id))
  const followsWallet = goalKind === 'reserva' && freeWallets.some((w) => w.id === goalWallet)
  const title =
    editor?.type === 'budget'
      ? budget
        ? 'Editar orçamento'
        : 'Novo orçamento'
      : goal
        ? 'Atualizar meta'
        : 'Nova meta'

  return (
    <div className="p-grid">
      <section className="panel p-wide purchase-open">
        <div>
          <h2>Posso comprar?</h2>
          <p className="caption">Simule o efeito no saldo e no orçamento.</p>
        </div>
        <button className="btn" onClick={() => setChecking(true)}>
          Simular
        </button>
      </section>
      <section className="panel">
        <div className="panel-head">
          <h2 className="p-heading">
            <WalletCards />
            Orçamento mensal
          </h2>
          {!readOnly && categories.length > 0 && (
            <button className="btn small" onClick={() => open({ type: 'budget' })}>
              <Plus />
              Definir limite
            </button>
          )}
        </div>
        <div className="panel-body">
          <p className="muted">
            O que você gastou em {months[month - 1].toLowerCase()}. Compras no cartão contam no mês da compra,
            mesmo que a fatura vença depois.
          </p>
          {!budgets.length && (
            <div className="empty">
              {summary.categories.length
                ? 'Nenhum limite definido neste mês.'
                : 'Cadastre uma categoria para definir o orçamento.'}
            </div>
          )}
          {budgets.map((item) => {
            const category = summary.categories.find((c) => c.id === item.categoryId)
            const name = category?.name ?? 'Categoria'
            return (
              <article className="p-item" key={item.categoryId}>
                <div className="p-line">
                  <h3>
                    <span aria-hidden className="p-dot" style={{ backgroundColor: category?.color }} />
                    {name}
                  </h3>
                  {!readOnly && (
                    <button
                      className="icon-btn"
                      aria-label={'Editar orçamento de ' + name}
                      onClick={() => open({ type: 'budget', budget: item })}
                    >
                      <Pencil />
                    </button>
                  )}
                </div>
                <Progress title={name} current={item.spentCents} target={item.limitCents} budget />
                <span className="muted">
                  {item.spentCents > item.limitCents ? 'Excesso de ' : 'Restam '}
                  {brl(Math.abs(item.limitCents - item.spentCents))}
                </span>
                <button className="link p-spending" onClick={() => setDetail({ id: item.categoryId, name })}>
                  Ver gastos
                </button>
              </article>
            )
          })}
          {!readOnly && copyable.length > 0 && (
            <button className="btn small p-copy-open" onClick={() => setCopying(true)}>
              <Copy />
              Copiar limites do mês anterior
            </button>
          )}
        </div>
      </section>
      <section className="panel">
        <div className="panel-head">
          <h2 className="p-heading">
            <Target />
            Minhas metas
          </h2>
          {!readOnly && (
            <button className="btn small" onClick={() => open({ type: 'goal' })}>
              <Plus />
              Nova meta
            </button>
          )}
        </div>
        <div className="panel-body">
          <p className="muted">
            Ligue uma reserva a uma conta para o progresso seguir o saldo. A meta não movimenta dinheiro.
          </p>
          {!goals.length && (
            <div className="empty">Crie uma meta para formar uma reserva ou quitar uma dívida.</div>
          )}
          {goals.map((item) => {
            const { wallet, currentCents } = goalProgress(item, summary.wallets ?? [])
            const pace = goalPace(item, currentCents, summary.today)
            return (
              <article className="p-item" key={item.id}>
                <div className="p-line">
                  <h3>{item.name}</h3>
                  {!readOnly && (
                    <button
                      className="icon-btn"
                      aria-label={'Atualizar meta ' + item.name}
                      onClick={() => open({ type: 'goal', goal: item })}
                    >
                      <Pencil />
                    </button>
                  )}
                </div>
                <span className="muted">
                  {item.kind === 'reserva' ? 'Reserva' : 'Quitação de dívida'}
                  {item.dueDate && ' · até ' + dateLabel(item.dueDate)}
                </span>
                <Progress title={item.name} current={currentCents} target={item.targetCents} />
                {currentCents < item.targetCents && (
                  <span className="muted">
                    Faltam {brl(item.targetCents - currentCents)}. {pace}
                  </span>
                )}
                {wallet && <div className="muted">Acompanha o saldo de {wallet.name}</div>}
              </article>
            )
          })}
        </div>
      </section>
      <RecurringPanel summary={summary} />
      <section className="panel p-wide">
        <div className="panel-head">
          <div>
            <h2>Próximos 12 meses</h2>
            <p className="caption">
              Despesas em aberto por vencimento após {months[month - 1].toLowerCase()} de {year}. Apenas
              ocorrências já geradas.
            </p>
          </div>
        </div>
        <div className="future">
          {summary.future.map((row) => (
            <div key={row.month}>
              <small>
                {months[row.month - 1]} {row.year}
              </small>
              <strong>{brl(row.amountCents)}</strong>
            </div>
          ))}
        </div>
      </section>
      {checking && (
        <PurchaseCheck
          categories={summary.categories}
          reserveCents={reserveTotal(summary.wallets ?? [], goals)}
          onClose={() => setChecking(false)}
        />
      )}
      {detail && (
        <SpendingDetail
          categoryId={detail.id}
          name={detail.name}
          year={year}
          month={month}
          onClose={() => setDetail(undefined)}
        />
      )}
      {copying && !readOnly && (
        <CopyBudgets
          limits={copyable}
          categories={summary.categories}
          year={year}
          month={month}
          onClose={() => setCopying(false)}
          onCopied={() => {
            setCopying(false)
            setRevision((n) => n + 1)
            refresh()
          }}
        />
      )}
      {editor && !readOnly && (
        <Modal title={title} onClose={() => !pending && setEditor(undefined)}>
          <form onSubmit={submit}>
            <div className="form-grid">
              {editor.type === 'budget' && (
                <>
                  <label className="field span2">
                    Categoria
                    <select name="category" defaultValue={budget?.categoryId} disabled={!!budget} required>
                      {(budget ? summary.categories : categories).map((c) => (
                        <option value={c.id} key={c.id}>
                          {c.name}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="field span2">
                    Limite de {months[month - 1].toLowerCase()} de {year} (R$)
                    <input
                      name="limit"
                      required
                      inputMode="decimal"
                      placeholder="0,00"
                      defaultValue={budget && moneyText(budget.limitCents)}
                    />
                  </label>
                </>
              )}
              {editor.type === 'goal' && (
                <>
                  <label className="field span2">
                    Nome da meta
                    <input
                      name="name"
                      placeholder="Ex. Reserva de emergência"
                      maxLength={80}
                      required
                      defaultValue={goal?.name}
                    />
                  </label>
                  <label className="field">
                    Tipo
                    <select
                      name="kind"
                      disabled={!!goal}
                      value={goalKind}
                      onChange={(e) => setGoalKind(e.target.value as Goal['kind'])}
                    >
                      <option value="reserva">Reserva</option>
                      <option value="divida">Quitação de dívida</option>
                    </select>
                  </label>
                  <label className="field">
                    Prazo opcional
                    <input name="due" type="date" defaultValue={goal?.dueDate ?? ''} />
                  </label>
                  <label className="field">
                    Objetivo (R$)
                    <input
                      name="target"
                      inputMode="decimal"
                      required
                      placeholder="0,00"
                      defaultValue={goal && moneyText(goal.targetCents)}
                    />
                  </label>
                  {goalKind === 'reserva' && freeWallets.length > 0 && (
                    <label className="field">
                      Progresso
                      <select name="wallet" value={goalWallet} onChange={(e) => setGoalWallet(e.target.value)}>
                        <option value="">Eu informo o valor</option>
                        {freeWallets.map((w) => (
                          <option key={w.id} value={w.id}>
                            Saldo de {w.name}
                          </option>
                        ))}
                      </select>
                    </label>
                  )}
                  {!followsWallet && (
                    <label className="field">
                      Já reservado ou pago (R$)
                      <input
                        name="current"
                        inputMode="decimal"
                        placeholder="0,00"
                        defaultValue={goal && moneyText(goal.currentCents)}
                      />
                    </label>
                  )}
                </>
              )}
            </div>
            {error && (
              <p role="alert" className="error-text">
                {error}
              </p>
            )}
            {removing && budget && (
              <p className="muted" role="status">
                O limite sai somente de {months[month - 1].toLowerCase()}. Seus lançamentos não mudam.
              </p>
            )}
            <div className="modal-footer">
              {budget && (
                <button
                  className="btn danger p-remove"
                  type="button"
                  disabled={pending}
                  onClick={() => removeBudget(budget)}
                >
                  <Trash2 />
                  {removing ? 'Confirmar exclusão' : 'Excluir limite'}
                </button>
              )}
              <button className="btn" type="button" disabled={pending} onClick={() => setEditor(undefined)}>
                Cancelar
              </button>
              <button className="btn primary" disabled={pending}>
                {pending ? 'Salvando…' : 'Salvar'}
              </button>
            </div>
          </form>
        </Modal>
      )}
    </div>
  )
}
