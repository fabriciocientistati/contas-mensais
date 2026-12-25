import { useState } from 'react'
import { ChevronRight, TrendingUp, TrendingDown } from 'lucide-react'
import { brl, months, shortMonth, type Summary } from '../finance'
import { Modal } from '../ui'

type ChartProps = { summary: Summary; month: number; year: number; onSelect: (month: number) => void }
function curve(values: number[], max: number) {
  const y = values.map((v) => 176 - (160 * v) / max)
  const x = (i: number) => i * 48
  const tangent = y.map((v, i) => {
    if (i === 0) return y[1] - v
    if (i === 11) return v - y[10]
    const a = v - y[i - 1],
      b = y[i + 1] - v
    return a * b <= 0 ? 0 : (2 * a * b) / (a + b)
  })
  return y
    .map((v, i) =>
      i === 0
        ? 'M0 ' + v
        : 'C' + [x(i) - 32, y[i - 1] + tangent[i - 1] / 3, x(i) - 16, v - tangent[i] / 3, x(i), v].join(' '),
    )
    .join(' ')
}
export default function GraficoTotais({ summary, month, year, onSelect }: ChartProps) {
  const [hover, setHover] = useState<number | null>(null)
  const [detail, setDetail] = useState(false)
  const rows = summary.annual
  const inc = rows.map((x) => x.incomeCents)
  const out = rows.map((x) => x.expenseCents)
  const high = Math.max(100, ...inc, ...out)
  const unit = Math.pow(10, Math.floor(Math.log10(high / 4)))
  const max = Math.ceil(high / 4 / unit) * unit * 4
  const pretty = (n: number) =>
    n >= 100_000_000
      ? (n / 100_000_000).toLocaleString('pt-BR') + ' mi'
      : n >= 100_000
        ? (n / 100_000).toLocaleString('pt-BR') + ' mil'
        : (n / 100).toLocaleString('pt-BR')
  const selected = hover ?? month - 1
  return (
    <section className="panel cash-chart">
      <div className="panel-head">
        <div>
          <h2>Receitas e despesas</h2>
          <p className="caption">Por vencimento em {year}</p>
        </div>
        <button className="link" onClick={() => setDetail(true)}>
          Ver detalhes <ChevronRight />
        </button>
      </div>
      <div className="chart-legend">
        <span>
          <i />
          Receitas
        </span>
        <span>
          <i />
          Despesas
        </span>
      </div>
      {rows.some((r) => r.incomeCents || r.expenseCents) ? (
        <div className="plot">
          {Array.from({ length: 5 }, (_, i) => (
            <div className="grid-line" key={i} style={{ top: ((16 + i * 40) / 193) * 100 + '%' }}>
              <span>{pretty((max * (4 - i)) / 4)}</span>
            </div>
          ))}
          <svg viewBox="0 0 528 193" preserveAspectRatio="none" aria-hidden="true">
            {(
              [
                ['income', inc, '#10a77e'],
                ['expense', out, '#f38b5a'],
              ] as const
            ).map(([id, values, color]) => {
              const d = curve(values, max)
              return (
                <g key={id}>
                  <defs>
                    <linearGradient id={id} x1="0" x2="0" y1="0" y2="1">
                      <stop offset="0%" stopColor={color} stopOpacity=".2" />
                      <stop offset="100%" stopColor={color} stopOpacity=".01" />
                    </linearGradient>
                  </defs>
                  <path d={d + ' L528 176 L0 176 Z'} fill={'url(#' + id + ')'} />
                  <path
                    d={d}
                    stroke={color}
                    strokeWidth="2.75"
                    fill="none"
                    strokeLinecap="round"
                    vectorEffect="non-scaling-stroke"
                  />
                </g>
              )
            })}
          </svg>
          <div className="chart-cursor" style={{ left: (selected / 11) * 100 + '%' }} />
          {rows.map((r, i) => (
            <button
              key={r.month}
              className={'plot-hit ' + (selected === i ? 'current' : '')}
              style={{ left: (i / 11) * 100 + '%' }}
              onMouseEnter={() => setHover(i)}
              onFocus={() => setHover(i)}
              onBlur={() => setHover(null)}
              onMouseLeave={() => setHover(null)}
              aria-label={
                months[i] + ', receitas ' + brl(r.incomeCents) + ', despesas ' + brl(r.expenseCents)
              }
              onClick={() => onSelect(r.month)}
            >
              <span>{shortMonth(i + 1)}</span>
              {[r.incomeCents, r.expenseCents].map((value, j) => (
                <i
                  key={j}
                  className={'plot-dot d' + j}
                  style={{ top: ((176 - (160 * value) / max) / 193) * 100 + '%' }}
                />
              ))}
            </button>
          ))}
          {hover !== null && (
            <div className="plot-info" style={{ left: Math.max(19, Math.min(81, (hover / 11) * 100)) + '%' }}>
              <strong>{months[hover]}</strong>
              <span>
                <TrendingUp />
                {brl(inc[hover])}
              </span>
              <span>
                <TrendingDown />
                {brl(out[hover])}
              </span>
            </div>
          )}
        </div>
      ) : (
        <div className="empty">Seu gráfico aparecerá com os lançamentos de {year}.</div>
      )}
      {detail && (
        <Modal
          title={'Resumo anual de ' + year}
          subtitle="Valores por mês de vencimento, incluindo lançamentos em aberto."
          onClose={() => setDetail(false)}
          wide
        >
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Mês</th>
                  <th>Receitas</th>
                  <th>Despesas</th>
                  <th>Diferença</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.month}>
                    <td>
                      <button
                        className="link"
                        onClick={() => {
                          setDetail(false)
                          onSelect(r.month)
                        }}
                      >
                        {months[r.month - 1]}
                      </button>
                    </td>
                    <td>{brl(r.incomeCents)}</td>
                    <td>{brl(r.expenseCents)}</td>
                    <td>{brl(r.incomeCents - r.expenseCents)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </Modal>
      )}
    </section>
  )
}
