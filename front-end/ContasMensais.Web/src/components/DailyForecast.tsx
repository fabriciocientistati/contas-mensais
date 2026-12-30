import { useState } from 'react'
import { ChevronRight, Plus, TriangleAlert } from 'lucide-react'
import { brl, dateLabel, type Forecast } from '../finance'
import { Modal } from '../ui'
import './daily-forecast.css'

type Props = {
  forecast?: Forecast | null
  today: string
  hidden: boolean
  allAccounts?: boolean
  /** As receitas do mês já entraram no saldo. Não convida a cadastrar de novo. */
  received?: boolean
  addIncome?: () => void
}

type DialogProps = Omit<Props, 'forecast'> & { forecast: Forecast; onClose: () => void }

/** Mostra a conta completa: quanto sobra pagando tudo, o dia mais apertado e cada dia do período. */
export function ForecastDialog({ forecast: f, today, hidden, allAccounts, received, addIncome, onClose }: DialogProps) {
  const value = (cents: number) => (hidden ? '••••••' : brl(cents))
  const minus = (cents: number) => '− ' + value(cents)
  const day = (iso: string) => dateLabel(iso).slice(0, 5)
  const sum = (key: 'incomeCents' | 'expenseCents', until = '9999') =>
    f.days.reduce((total, d) => total + (d.date <= until ? d[key] : 0), 0)
  const expense = sum('expenseCents')
  const income = sum('incomeCents')
  const expenseBefore = sum('expenseCents', f.lowestDate)
  const incomeBefore = sum('incomeCents', f.lowestDate)
  const lastBill = f.days.filter((d) => d.expenseCents > 0).pop()?.date
  const left = f.openingCents - expense
  const start = f.from !== today ? 'Saldo no início do mês' : allAccounts ? 'Total das contas hoje' : 'Saldo atual'
  return (
    <Modal
      title="Como fica o seu saldo"
      subtitle={
        'Considera cada conta paga e cada receita recebida no vencimento.' +
        (allAccounts ? ' Soma todas as suas contas, inclusive o dinheiro guardado.' : '')
      }
      onClose={onClose}
    >
      <div className="forecast-math">
        <section>
          <h3>Pagando todas as contas</h3>
          <dl>
            <div>
              <dt>{start}</dt>
              <dd>{value(f.openingCents)}</dd>
            </div>
            {lastBill && (
              <div>
                <dt>Todas as contas, até {day(lastBill)}</dt>
                <dd>{minus(expense)}</dd>
              </div>
            )}
            <div className="result">
              <dt>
                {left < 0 ? 'Falta' : 'Sobra'}
                {income > 0 && ' sem contar receitas'}
              </dt>
              <dd>{value(Math.abs(left))}</dd>
            </div>
            {income > 0 && (
              <>
                <div>
                  <dt>Receitas previstas</dt>
                  <dd>+ {value(income)}</dd>
                </div>
                <div className="result">
                  <dt>Saldo no fim do mês</dt>
                  <dd className={left + income < 0 ? 'negative' : ''}>{value(left + income)}</dd>
                </div>
              </>
            )}
          </dl>
        </section>
        {income > 0 && (
          <section>
            <h3>Dia mais apertado: {f.lowestDate === today ? 'hoje' : day(f.lowestDate)}</h3>
            <dl>
              <div>
                <dt>{start}</dt>
                <dd>{value(f.openingCents)}</dd>
              </div>
              {expenseBefore > 0 && (
                <div>
                  <dt>Contas até {f.lowestDate === today ? 'hoje' : day(f.lowestDate)}</dt>
                  <dd>{minus(expenseBefore)}</dd>
                </div>
              )}
              {incomeBefore > 0 && (
                <div>
                  <dt>Receitas até {f.lowestDate === today ? 'hoje' : day(f.lowestDate)}</dt>
                  <dd>+ {value(incomeBefore)}</dd>
                </div>
              )}
              <div className="result">
                <dt>Menor saldo</dt>
                <dd className={f.lowestCents < 0 ? 'negative' : ''}>{value(f.lowestCents)}</dd>
              </div>
            </dl>
            {expense > expenseBefore && income > incomeBefore && (
              <p className="muted">
                Os outros {value(expense - expenseBefore)} em contas vencem depois, já com receitas previstas para
                cobrir.
              </p>
            )}
          </section>
        )}
      </div>
      {income === 0 && received && (
        <p className="muted">As receitas cadastradas para este mês já foram recebidas e estão no saldo.</p>
      )}
      {income === 0 && !received && (
        <div className="notice forecast-empty">
          Não há receitas previstas neste período. Inclua o salário e outras entradas para a previsão ficar
          completa.
          {addIncome && (
            <div>
              <button
                type="button"
                className="btn small"
                onClick={() => {
                  onClose()
                  addIncome()
                }}
              >
                <Plus /> Adicionar receita
              </button>
            </div>
          )}
        </div>
      )}
      <h3 className="forecast-title">Dia a dia</h3>
      <table className="forecast-days">
        <thead>
          <tr>
            <th scope="col">Dia</th>
            <th scope="col">Movimento</th>
            <th scope="col">Saldo</th>
          </tr>
        </thead>
        <tbody>
          {f.days.map((item) => (
            <tr key={item.date} className={item.date === f.lowestDate ? 'lowest' : ''}>
              <th scope="row">
                {item.date === today ? 'Hoje' : dateLabel(item.date).slice(0, 5)}
                {item.date === f.lowestDate && <small>Menor saldo</small>}
              </th>
              <td>
                {item.incomeCents > 0 && <span className="positive">+ {value(item.incomeCents)}</span>}
                {item.expenseCents > 0 && <span>− {value(item.expenseCents)}</span>}
              </td>
              <td className={item.balanceCents < 0 ? 'negative' : ''}>{value(item.balanceCents)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {(f.lateExpenseCents > 0 || f.lateIncomeCents > 0) && (
        <p className="muted">
          Os atrasos entram como se fossem quitados hoje:{' '}
          {[
            f.lateExpenseCents > 0 && value(f.lateExpenseCents) + ' a pagar',
            f.lateIncomeCents > 0 && value(f.lateIncomeCents) + ' a receber',
          ]
            .filter(Boolean)
            .join(' e ')}
          .
        </p>
      )}
    </Modal>
  )
}

export default function DailyForecast({ forecast: f, today, hidden, allAccounts, received, addIncome }: Props) {
  const [open, setOpen] = useState(false)
  // Meses encerrados, API anterior ou nenhum movimento: o saldo previsto já diz tudo.
  if (!f?.days.length) return null
  const value = (cents: number) => (hidden ? '••••••' : brl(cents))
  const short = (iso: string) => (iso === today ? 'hoje' : 'em ' + dateLabel(iso).slice(0, 5))
  const negative = f.negativeDate !== null
  return (
    <>
      <button
        type="button"
        className={'forecast-low' + (negative ? ' negative' : '')}
        aria-haspopup="dialog"
        onClick={() => setOpen(true)}
      >
        {negative && <TriangleAlert aria-hidden="true" />}
        <span>
          {negative ? (
            <>
              Fica negativo <b>{short(f.negativeDate!)}</b>
            </>
          ) : (
            <>
              Menor saldo <b>{value(f.lowestCents)}</b>{' '}
              <span className="forecast-date">{short(f.lowestDate)}</span>
            </>
          )}
        </span>
        <ChevronRight aria-hidden="true" />
      </button>
      {open && (
        <ForecastDialog
          forecast={f}
          {...{ today, hidden, allAccounts, received, addIncome }}
          onClose={() => setOpen(false)}
        />
      )}
    </>
  )
}
