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
  TrendingUp,
} from 'lucide-react'
import { brl, mainWallet, months, ym, type Budget, type Entry, type ViewProps } from '../finance'
import GraficoTotais from './GraficoTotais'
import DailyForecast, { ForecastDialog } from './DailyForecast'
import ExpectedIncome from './ExpectedIncome'
import PaymentAgenda from './PaymentAgenda'
import { IncreaseAlert } from '../planning/RecurringCharges'
import SpendingDetail from '../planning/SpendingDetail'
import { notify } from '../utils/notify'
import { averagePeriod, mainIncrease, spendingTrends } from '../spendingTrend'
import { Modal } from '../ui'
type Props = ViewProps & {
  openAgenda: () => void
  offline: boolean
  viewInvoice: (id: string, dueDate: string) => void
  budgets: Budget[]
  changeMonth: (m: number) => void
  planning: () => void
  accounts?: () => void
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
function Metrics({
  summary: s,
  year,
  month,
  refresh,
  readOnly,
  offline,
  inspect,
  accounts,
}: ViewProps & Pick<Props, 'offline' | 'inspect' | 'accounts'>) {
  const main = mainWallet(s)
  const allAccounts = !!main && s.wallets.length > 1
  const [incomeOpen, setIncomeOpen] = useState(false)
  const [hidden, setHidden] = useState(false)
  const [leftOpen, setLeftOpen] = useState(false)
  const [help, setHelp] = useState(false)
  const past = ym(year, month) < s.today.slice(0, 7)
  const ahead = ym(year, month) > s.today.slice(0, 7)
  // Pela data prevista. Um salário antecipado continua sendo a receita deste mês, já recebida.
  const expected = s.annual.find((row) => row.month === month)?.incomeCents ?? 0
  const openIncome = () => {
    if (offline) notify('Conecte-se para ver as receitas previstas.', 'error')
    else setIncomeOpen(true)
  }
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
        <strong>{value(main?.balanceCents ?? s.balanceCents)}</strong>
        <span>
          {!s.wallets.length
            ? 'Sem contas financeiras'
            : main
              ? main.name + (allAccounts ? ' · conta principal' : '')
              : 'Soma de ' + s.wallets.length + (s.wallets.length === 1 ? ' conta' : ' contas')}
        </span>
        {!main && s.wallets.length > 1 && !readOnly && accounts && (
          <button type="button" className="forecast-low" onClick={accounts}>
            <span>Escolher conta principal</span>
            <ChevronRight aria-hidden="true" />
          </button>
        )}
      </section>
      <section className="panel metric income">
        <div className="metric-title">
          <span className="metric-icon">
            <ArrowDownLeft />
          </span>
          {ahead ? 'Receitas previstas' : 'Receitas recebidas'}
        </div>
        <strong>{value(ahead ? expected : s.receivedCents)}</strong>
        <span>
          {ahead ? 'Já recebido' : 'A receber'} <b>{value(ahead ? expected - s.receivableCents : s.receivableCents)}</b>
        </span>
        {!past && (expected > 0 || !readOnly) && (
          <button type="button" className="forecast-low" aria-haspopup="dialog" onClick={openIncome}>
            <span>{expected > 0 ? 'Ver receitas' : 'Adicionar salário ou outra receita'}</span>
            <ChevronRight aria-hidden="true" />
          </button>
        )}
      </section>
      <section className="panel metric expense">
        <div className="metric-title">
          <span className="metric-icon">
            <ArrowUpRight />
          </span>
          A pagar
        </div>
        <strong>{value(s.payableCents)}</strong>
        <span>
          Despesas pagas <b>{value(s.paidCents)}</b>
        </span>
        {s.forecast?.days.some((day) => day.expenseCents > 0) && (
          <button type="button" className="forecast-low" aria-haspopup="dialog" onClick={() => setLeftOpen(true)}>
            <span>Ver quanto sobra</span>
            <ChevronRight aria-hidden="true" />
          </button>
        )}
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
          {allAccounts && ' · todas as contas'}
        </span>
        <DailyForecast
          forecast={s.forecast}
          today={s.today}
          hidden={hidden}
          allAccounts={allAccounts}
          received={expected > 0}
          addIncome={readOnly ? undefined : openIncome}
        />
      </section>
      {incomeOpen && (
        <ExpectedIncome
          {...{ summary: s, year, month, refresh, readOnly, hidden }}
          inspect={(entry, quick) => {
            setIncomeOpen(false)
            inspect(entry, quick)
          }}
          onClose={() => setIncomeOpen(false)}
        />
      )}
      {leftOpen && s.forecast && (
        <ForecastDialog
          forecast={s.forecast}
          {...{ today: s.today, hidden, allAccounts }}
          received={expected > 0}
          addIncome={readOnly ? undefined : openIncome}
          onClose={() => setLeftOpen(false)}
        />
      )}
      {help && (
        <Modal title="Como ler os indicadores" onClose={() => setHelp(false)}>
          <div className="prose">
            <p>
              <b>Saldo atual</b>{' '}
              {main
                ? 'é o dinheiro que está hoje na conta principal, ' + main.name + '. Reserva, investimentos e outras contas ficam em Contas financeiras.'
                : 'soma o dinheiro que está hoje em todas as contas. Escolha uma conta principal em Contas financeiras para ver somente ela.'}
            </p>
            <p>
              <b>Recebidas e pagas</b> usam a data em que o dinheiro entrou ou saiu no mês selecionado, com
              estornos descontados.
            </p>
            <p>
              <b>A receber e a pagar</b> somam os lançamentos em aberto com vencimento nesse mês, como o
              gráfico de receitas e despesas.
            </p>
            <p>
              <b>Gastos por categoria e orçamento</b> usam o mês da compra, mesmo que a fatura do cartão vença
              depois. Cada parcela conta em um mês.
            </p>
            <p>
              <b>Saldo previsto</b> parte do total de todas as contas, soma os recebimentos em aberto e desconta
              as despesas pendentes até o fim do período, incluindo atrasos. Em meses passados, mostramos o saldo efetivo
              no último dia.
            </p>
            <p>
              <b>Menor saldo</b> é o do dia mais apertado do período. Desconta só as contas que vencem até esse dia.
              Para descontar todas, toque em <b>Ver quanto sobra</b>, no cartão A pagar.
            </p>
          </div>
        </Modal>
      )}
    </div>
  )
}
type Inspect = (id: string | null, name: string) => void
function Spending({
  summary,
  inspectCategory,
  year,
  month,
}: Pick<Props, 'summary' | 'year' | 'month'> & { inspectCategory: Inspect }) {
  const [detail, setDetail] = useState(false)
  const past = ym(year, month) < summary.today.slice(0, 7)
  const trends = spendingTrends(summary)
  const top = mainIncrease(trends)
  const topName = summary.categories.find((c) => c.id === top?.categoryId)?.name
  const period = averagePeriod(summary.spendingAverage?.months ?? 0)
  // Durante o mês ainda faltam gastos. Só um mês encerrado pode ficar abaixo da média.
  function comparison(id: string | null) {
    const trend = trends.find((t) => t.categoryId === id)
    if (!trend || (trend.percent < 0 && !past)) return ''
    const average = 'média de ' + brl(trend.averageCents)
    if (Math.abs(trend.percent) < 5) return 'Na ' + average
    return Math.abs(trend.percent) + '% ' + (trend.percent > 0 ? 'acima' : 'abaixo') + ' da ' + average
  }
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
  function select(id: string | null, name: string) {
    if (id === 'more') setDetail(true)
    else inspectCategory(id, name)
  }
  return (
    <section className="panel spending">
      <div className="panel-head">
        <div>
          <h2>Gastos por categoria</h2>
          <p className="caption">Pelo mês da compra, não da fatura</p>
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
              <button key={r.categoryId} onClick={() => select(r.categoryId, r.name)}>
                <i style={{ background: r.color }} />
                <span>{r.name}</span>
                <strong>{Math.round((r.amountCents * 100) / total)}%</strong>
              </button>
            ))}
          </div>
        </div>
      )}
      {top && topName && (
        <button className="spending-trend" onClick={() => inspectCategory(top.categoryId, topName)}>
          <TrendingUp aria-hidden="true" />
          <span>
            <b>{topName}</b> {past ? 'ficou' : 'está'} <b>{top.percent}% acima</b> da média {period}.
          </span>
        </button>
      )}
      {detail && (
        <Modal
          title="Despesas por categoria"
          onClose={() => setDetail(false)}
          subtitle={
            'Total de ' +
            brl(total) +
            ' no mês, sem canceladas.' +
            (trends.length ? ' Comparação com a média ' + period + '.' : '')
          }
        >
          <div className="category-key expanded">
            {data.map((r) => (
              <button
                key={r.categoryId}
                onClick={() => {
                  setDetail(false)
                  inspectCategory(r.categoryId, r.name)
                }}
              >
                <i style={{ background: r.color }} />
                <span>
                  {r.name}
                  {comparison(r.categoryId) && <small>{comparison(r.categoryId)}</small>}
                </span>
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
export default function Dashboard(props: Props) {
  const { summary: s, budgets, changeMonth, planning, readOnly, newWallet } = props
  const [inspected, setInspected] = useState<{ id: string | null; name: string }>()
  const inspectCategory: Inspect = (id, name) => {
    if (props.offline) notify('Conecte-se para ver os gastos.', 'error')
    else setInspected({ id, name })
  }
  return (
    <div className="dashboard stack">
      {!s.wallets.length && !readOnly && (
        <section className="panel onboarding">
          <div>
            <h2>Comece pelo seu saldo</h2>
            <p className="caption">Adicione uma conta financeira para registrar pagamentos e recebimentos.</p>
          </div>
          <button className="btn" onClick={newWallet}>
            <Plus />
            Adicionar conta
          </button>
        </section>
      )}
      <Metrics {...props} />
      <IncreaseAlert summary={s} offline={props.offline} open={planning} />
      <PaymentAgenda {...props} />
      <div className="dash-grid">
        <GraficoTotais {...props} onSelect={changeMonth} />
        <Spending {...props} inspectCategory={inspectCategory} />
      </div>
      {budgets.length > 0 && (
        <section className="panel">
          <div className="panel-head">
            <div>
              <h2>Orçamento mensal</h2>
              <p className="caption">Gastos do mês em relação aos limites</p>
            </div>
            <button className="link" onClick={planning}>
              Planejar <ChevronRight />
            </button>
          </div>
          <div className="panel-body budget-rows">
            {budgets.slice(0, 5).map((item) => {
              const cat = s.categories.find((c) => c.id === item.categoryId)
              const pct = Math.round((item.spentCents * 100) / item.limitCents)
              return (
                <button
                  key={item.categoryId}
                  className="limit-line"
                  onClick={() => inspectCategory(item.categoryId, cat?.name ?? 'Categoria')}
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
            })}
          </div>
        </section>
      )}
      {inspected && (
        <SpendingDetail
          categoryId={inspected.id}
          name={inspected.name}
          year={props.year}
          month={props.month}
          onClose={() => setInspected(undefined)}
        />
      )}
    </div>
  )
}
