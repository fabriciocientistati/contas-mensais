import { useState } from 'react'
import {
  Wallet,
  ArrowDownLeft,
  ArrowUpRight,
  ChartNoAxesCombined,
  Eye,
  EyeOff,
  ChevronRight,
  Plus,
  CircleHelp,
  CalendarCheck,
  CircleAlert,
} from 'lucide-react'
import {
  brl,
  months,
  shortMonth,
  ym,
  type Budget,
  type Entry,
  type Summary,
  type ViewProps,
} from '../finance'
import GraficoTotais from './GraficoTotais'
import { DueRow } from '../notifications/DueRow'
import { Modal } from '../ui'
type Props = ViewProps & {
  openAgenda: () => void
  budgets: Budget[]
  changeMonth: (m: number) => void
  viewList: (category?: string) => void
  planning: () => void
  inspect: (e: Entry, quick?: boolean) => void
  newWallet: () => void
}
function Curves() {
  return (
    <svg viewBox="0 0 300 155" preserveAspectRatio="none" className="curves" fill="none" aria-hidden="true">
      {Array.from({ length: 24 }, (_, n) => (
        <path
          key={n}
          d={
            'M' +
            (190 - n * 7) +
            ' 180 C ' +
            (320 - n * 11) +
            ' ' +
            (120 + n * 2) +
            ', ' +
            (212 + n * 3) +
            ' ' +
            (50 + n * 5) +
            ', 325 ' +
            (-10 + n * 6)
          }
          stroke="#77edbd"
          opacity={0.15 + n * 0.005}
        />
      ))}
    </svg>
  )
}
function Metrics({ summary: s, year, month }: ViewProps) {
  const [hidden, setHidden] = useState(false)
  const [help, setHelp] = useState(false)
  const past = ym(year, month) < s.today.slice(0, 7)
  const value = (v: number) => (hidden ? '••••••' : brl(v))
  const lastDay = new Date(year, month, 0).getDate() + ' de ' + months[month - 1].toLowerCase()
  return (
    <div className="kpis">
      <section className="panel metric balance">
        <Curves />
        <div className="metric-title">
          <span className="metric-icon">
            <Wallet />
          </span>
          Saldo atual
          <button
            className="icon-btn"
            aria-label={(hidden ? 'Mostrar' : 'Ocultar') + ' valores dos indicadores'}
            onClick={() => setHidden(!hidden)}
          >
            {hidden ? <EyeOff /> : <Eye />}
          </button>
        </div>
        <strong>{value(s.balanceCents)}</strong>
        <span>
          {!s.wallets.length
            ? 'Sem contas financeiras'
            : 'Em ' +
              s.wallets.length +
              (s.wallets.length === 1 ? ' conta financeira' : ' contas financeiras')}
        </span>
      </section>
      <section className="panel metric">
        <div className="metric-title">
          <span className="metric-icon">
            <ArrowDownLeft />
          </span>
          Receitas recebidas
        </div>
        <strong>{value(s.receivedCents)}</strong>
        <span>
          A receber <b>{value(s.receivableCents)}</b>
        </span>
      </section>
      <section className="panel metric expense">
        <div className="metric-title">
          <span className="metric-icon">
            <ArrowUpRight />
          </span>
          Despesas pagas
        </div>
        <strong>{value(s.paidCents)}</strong>
        <span>
          A pagar <b>{value(s.payableCents)}</b>
        </span>
      </section>
      <section className="panel metric forecast">
        <div className="metric-title">
          <span className="metric-icon">
            <ChartNoAxesCombined />
          </span>
          {past ? 'Saldo final' : 'Saldo previsto'}
          <button
            className="icon-btn"
            onClick={() => setHelp(true)}
            aria-label="Como os valores são calculados?"
          >
            <CircleHelp />
          </button>
        </div>
        <strong>{value(s.projectedCents)}</strong>
        <span>
          {past ? 'Fechamento em ' : 'Até '}
          {lastDay}
        </span>
      </section>
      {help && (
        <Modal title="Como ler os indicadores" onClose={() => setHelp(false)}>
          <div className="prose">
            <p>
              <b>Saldo atual</b> soma os saldos iniciais, recebimentos e pagamentos até hoje. Transferências
              entre suas próprias contas se compensam.
            </p>
            <p>
              <b>Recebidas e pagas</b> usam a data em que o dinheiro entrou ou saiu no mês selecionado, com
              estornos descontados.
            </p>
            <p>
              <b>A receber e a pagar</b> somam os lançamentos em aberto com vencimento nesse mês. Os gráficos
              também seguem o vencimento.
            </p>
            <p>
              <b>Saldo previsto</b> soma ao saldo de hoje os recebimentos em aberto e desconta as despesas
              pendentes até o fim do período, incluindo atrasos. Em meses passados, mostramos o saldo efetivo
              no último dia.
            </p>
          </div>
        </Modal>
      )}
    </div>
  )
}
function Spending({ summary, viewList }: Pick<Props, 'summary' | 'viewList'>) {
  const [detail, setDetail] = useState(false)
  const data = summary.byCategory
    .map((row) => {
      const cat = summary.categories.find((c) => c.id === row.categoryId)
      return { ...row, name: cat?.name ?? 'Sem categoria', color: cat?.color ?? '#8194a4' }
    })
    .filter((r) => r.amountCents > 0)
    .sort((a, b) => b.amountCents - a.amountCents)
  const total = data.reduce((n, r) => n + r.amountCents, 0)
  const grouped =
    data.length > 5
      ? [
          ...data.slice(0, 4),
          {
            name: 'Demais',
            color: '#a6b2c4',
            categoryId: 'more',
            amountCents: data.slice(4).reduce((n, r) => n + r.amountCents, 0),
          },
        ]
      : data
  function select(id: string | null) {
    if (id && id !== 'more') {
      setDetail(false)
      viewList(id)
    } else setDetail(true)
  }
  return (
    <section className="panel spending">
      <div className="panel-head">
        <div>
          <h2>Gastos por categoria</h2>
          <p className="caption">Despesas do mês</p>
        </div>
        <button className="link" onClick={() => setDetail(true)}>
          Ver todas <ChevronRight />
        </button>
      </div>
      {!total ? (
        <div className="empty">Sem despesas para este mês.</div>
      ) : (
        <div className="spending-body">
          <div className="donut">
            <svg viewBox="0 0 128 128" aria-hidden="true">
              {grouped.map((r, i) => {
                const part = (r.amountCents * 100) / total
                const offset = grouped.slice(0, i).reduce((n, x) => n + (x.amountCents * 100) / total, 0)
                return (
                  <circle
                    key={r.categoryId}
                    cx="64"
                    cy="64"
                    r="54"
                    fill="none"
                    stroke={r.color}
                    strokeWidth="15"
                    pathLength="100"
                    strokeDasharray={Math.max(0.08, part - (grouped.length > 1 ? 0.85 : 0)) + ' 100'}
                    strokeDashoffset={-offset}
                    transform="rotate(-90 64 64)"
                  />
                )
              })}
            </svg>
            <div>
              <span>Total</span>
              <strong>{brl(total)}</strong>
            </div>
          </div>
          <div className="category-key">
            {grouped.map((r) => (
              <button key={r.categoryId} onClick={() => select(r.categoryId)}>
                <i style={{ background: r.color }} />
                <span>{r.name}</span>
                <strong>{Math.round((r.amountCents * 100) / total)}%</strong>
              </button>
            ))}
          </div>
        </div>
      )}
      {detail && (
        <Modal
          title="Despesas por categoria"
          onClose={() => setDetail(false)}
          subtitle={'Total de ' + brl(total) + ' no mês, sem canceladas.'}
        >
          <div className="category-key expanded">
            {data.map((r) => (
              <button
                key={r.categoryId}
                onClick={() => {
                  setDetail(false)
                  viewList(r.categoryId ?? undefined)
                }}
              >
                <i style={{ background: r.color }} />
                <span>{r.name}</span>
                <strong>{brl(r.amountCents)}</strong>
                <ChevronRight />
              </button>
            ))}
          </div>
        </Modal>
      )}
    </section>
  )
}
function Upcoming({
  summary: s,
  inspect,
  readOnly,
}: {
  summary: Summary
  inspect: Props['inspect']
  readOnly: boolean
}) {
  const rows = [...s.overdue, ...s.upcoming]
  return (
    <div className="upcoming">
      {!rows.length ? (
        <div className="empty">
          <CalendarCheck />
          Sem vencimentos pendentes.
        </div>
      ) : (
        rows
          .slice(0, 5)
          .map((e) => (
            <DueRow
              key={e.id}
              entry={e}
              today={s.today}
              categories={s.categories}
              inspect={inspect}
              readOnly={readOnly}
            />
          ))
      )}
    </div>
  )
}
export default function Dashboard(props: Props) {
  const { summary: s, budgets, changeMonth, planning, viewList, readOnly, newWallet } = props
  return (
    <div className="dashboard stack">
      {!s.wallets.length && !readOnly && (
        <section className="panel onboarding">
          <div>
            <h2>Comece pelo seu saldo</h2>
            <p className="caption">Adicione uma conta financeira para registrar pagamentos e recebimentos.</p>
          </div>
          <button className="btn primary" onClick={newWallet}>
            <Plus />
            Adicionar conta
          </button>
        </section>
      )}
      <Metrics {...props} />
      <div className="dash-grid">
        <GraficoTotais {...props} onSelect={changeMonth} />
        <Spending {...props} />
      </div>
      <div className="dash-grid">
        <section className="panel">
          <div className="panel-head">
            <div>
              <h2>Próximos vencimentos</h2>
              {s.overdueCount > 0 ? (
                <p className="caption late">
                  <CircleAlert />
                  {s.overdueCount} em atraso · {brl(s.overdueCents)}
                </p>
              ) : (
                <p className="caption">A partir de hoje</p>
              )}
            </div>
            <button className="link" onClick={props.openAgenda}>
              Ver agenda <ChevronRight />
            </button>
          </div>
          <Upcoming {...props} />
        </section>
        <section className="panel">
          <div className="panel-head">
            <div>
              <h2>Orçamento mensal</h2>
              <p className="caption">Gastos em relação aos limites</p>
            </div>
            <button className="link" onClick={planning}>
              Planejar <ChevronRight />
            </button>
          </div>
          <div className="panel-body budget-rows">
            {budgets.length ? (
              budgets.slice(0, 5).map((item) => {
                const cat = s.categories.find((c) => c.id === item.categoryId)
                const pct = Math.round((item.spentCents * 100) / item.limitCents)
                return (
                  <button
                    key={item.categoryId}
                    className="limit-line"
                    onClick={() => viewList(item.categoryId)}
                  >
                    <span>
                      <b>{cat?.name}</b>
                      <strong>
                        {brl(item.spentCents)} <small>de {brl(item.limitCents)}</small>
                      </strong>
                    </span>
                    <span>
                      <span className="track">
                        <i
                          style={{
                            width: Math.min(100, pct) + '%',
                            background: pct > 100 ? 'var(--red)' : pct >= 80 ? '#e99837' : cat?.color,
                          }}
                        />
                      </span>
                      <small>{pct}%</small>
                    </span>
                  </button>
                )
              })
            ) : (
              <button className="empty link" onClick={planning}>
                {readOnly ? 'Nenhum limite definido.' : 'Defina seus limites por categoria'}
                <ChevronRight />
              </button>
            )}
          </div>
        </section>
      </div>
      <section className="panel">
        <div className="panel-head">
          <div>
            <h2>Compromissos futuros</h2>
            <p className="caption">Despesas em aberto após o mês selecionado</p>
          </div>
          <button className="link" onClick={planning}>
            Ver planejamento <ChevronRight />
          </button>
        </div>
        <div className="future">
          {s.future.slice(0, 6).map((r) => (
            <div key={r.month}>
              <small>
                {shortMonth(r.month)} {r.year}
              </small>
              <strong>{brl(r.amountCents)}</strong>
            </div>
          ))}
        </div>
      </section>
    </div>
  )
}
