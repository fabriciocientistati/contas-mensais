import { useEffect, useState, type FormEvent } from 'react'
import { Bell, Check, Pencil, Plus, Target, WalletCards } from 'lucide-react'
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
import MailReminders from './MailReminders'
import { useSubmission } from './useSubmission'
import './planning.css'

type Goal = {
  id: string
  name: string
  kind: 'reserva' | 'divida'
  targetCents: number
  currentCents: number
  version: number
  dueDate: string | null
}
type Reminders = {
  enabled: boolean
  daysBefore: number
  version: number
  items: { id: string; kind: string; description: string; dueDate: string; amountCents: number }[]
}
type Plan = { budgets: Budget[]; goals: Goal[]; reminders: Reminders }
type Editor = { type: 'budget'; budget?: Budget } | { type: 'goal'; goal?: Goal } | { type: 'reminder' }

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
      api.get<Reminders>('/lembretes', options),
    ])
      .then(([budgets, goals, reminders]) => {
        if (!controller.signal.aborted)
          setPlan({ budgets: budgets.data, goals: goals.data, reminders: reminders.data })
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setLoadError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [year, month, revision, summary])

  function open(next: Editor) {
    setError('')
    setEditor(next)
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
    } else if (editor.type === 'goal') {
      const targetCents = moneyToCents(field('target'))
      const currentCents = moneyToCents(field('current') || '0')
      if (!(targetCents > 0 && currentCents >= 0 && currentCents <= targetCents))
        return setError('O objetivo deve ser positivo e o progresso deve ficar entre zero e o objetivo.')
      const goal = editor.goal
      void save(
        goal ? '/metas/' + goal.id : '/metas',
        {
          name: field('name'),
          kind: goal?.kind ?? field('kind'),
          targetCents,
          currentCents,
          dueDate: field('due') || null,
          version: goal?.version ?? 0,
        },
        'Meta salva.',
        goal ? 'put' : 'post',
      )
    } else {
      void save(
        '/lembretes',
        { enabled: data.has('enabled'), daysBefore: Number(field('days')), version: plan.reminders.version },
        'Lembretes atualizados.',
        'put',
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
  const { budgets, goals, reminders } = plan
  const categories = summary.categories.filter((c) => !budgets.some((b) => b.categoryId === c.id))
  const budget = editor?.type === 'budget' ? editor.budget : undefined
  const goal = editor?.type === 'goal' ? editor.goal : undefined
  const title =
    editor?.type === 'budget'
      ? budget
        ? 'Editar orçamento'
        : 'Novo orçamento'
      : editor?.type === 'goal'
        ? goal
          ? 'Atualizar meta'
          : 'Nova meta'
        : 'Pendências do espaço'

  return (
    <div className="p-grid">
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
            Despesas pagas e em aberto com vencimento em {months[month - 1].toLowerCase()}. O alerta começa em
            80% do limite.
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
              </article>
            )
          })}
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
            Atualize o progresso manualmente. Acompanhar uma meta não altera o saldo das contas.
          </p>
          {!goals.length && (
            <div className="empty">Crie uma meta para formar uma reserva ou quitar uma dívida.</div>
          )}
          {goals.map((item) => (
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
              <Progress title={item.name} current={item.currentCents} target={item.targetCents} />
              {item.currentCents < item.targetCents && (
                <span className="muted">Faltam {brl(item.targetCents - item.currentCents)}</span>
              )}
            </article>
          ))}
        </div>
      </section>
      <MailReminders readOnly={readOnly} />
      <section className="panel p-wide">
        <div className="panel-head">
          <h2 className="p-heading">
            <Bell />
            Pendências do espaço
          </h2>
          {!readOnly && (
            <button className="btn small" onClick={() => open({ type: 'reminder' })}>
              Configurar
            </button>
          )}
        </div>
        <div className="panel-body">
          <p className="muted">
            {reminders.enabled
              ? 'Até 30 pendências vencidas e com vencimento nos próximos ' +
                reminders.daysBefore +
                ' dias, a partir de hoje.'
              : 'Ative a lista para ver as receitas e despesas pendentes neste espaço.'}
          </p>
          <p className="muted">
            Esta lista vale para todos no espaço. Configure seus avisos individuais pelo sino.
          </p>
          {reminders.enabled && !reminders.items.length && (
            <div className="empty">
              <Check /> Nenhum vencimento pendente nesse intervalo.
            </div>
          )}
          {reminders.items.map((item) => (
            <div key={item.id} className="p-line p-item">
              <div>
                <strong>{item.description}</strong>
                <div className="muted">
                  {dateLabel(item.dueDate)} · {item.kind === 'despesa' ? 'A pagar' : 'A receber'}
                </div>
              </div>
              {item.dueDate < summary.today && <span className="tag red">Em atraso</span>}
              <strong>{brl(item.amountCents)}</strong>
            </div>
          ))}
        </div>
      </section>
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
                    <select name="kind" disabled={!!goal} defaultValue={goal?.kind}>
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
                  <label className="field">
                    Já reservado ou pago (R$)
                    <input
                      name="current"
                      inputMode="decimal"
                      placeholder="0,00"
                      defaultValue={goal && moneyText(goal.currentCents)}
                    />
                  </label>
                </>
              )}
              {editor.type === 'reminder' && (
                <>
                  <label className="p-check span2">
                    <input name="enabled" type="checkbox" defaultChecked={reminders.enabled} />
                    Mostrar pendências deste espaço em Planejamento
                  </label>
                  <label className="field span2">
                    Dias de antecedência
                    <input
                      name="days"
                      type="number"
                      min="0"
                      max="30"
                      required
                      defaultValue={reminders.daysBefore}
                    />
                  </label>
                </>
              )}
            </div>
            {error && (
              <p role="alert" className="error-text">
                {error}
              </p>
            )}
            <div className="modal-footer">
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
