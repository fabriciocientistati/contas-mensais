import { useState } from 'react'
import { ChevronRight, Plus, TriangleAlert } from 'lucide-react'
import { brl, dateLabel, type Forecast } from '../finance'
import { Modal } from '../ui'
import './daily-forecast.css'

type Props = { forecast?: Forecast | null; today: string; hidden: boolean; addIncome?: () => void }

export default function DailyForecast({ forecast: f, today, hidden, addIncome }: Props) {
  const [open, setOpen] = useState(false)
  // Meses encerrados, API anterior ou nenhum movimento: o saldo previsto já diz tudo.
  if (!f?.days.length) return null
  const value = (cents: number) => (hidden ? '••••••' : brl(cents))
  const short = (iso: string) => (iso === today ? 'hoje' : 'em ' + dateLabel(iso).slice(0, 5))
  const negative = f.negativeDate !== null
  const noIncome = f.days.every((day) => !day.incomeCents)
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
        <Modal
          title="Saldo dia a dia"
          subtitle="Saldo ao fim de cada dia, se tudo for pago e recebido no vencimento."
          onClose={() => setOpen(false)}
        >
          <dl className="forecast-summary">
            <div>
              <dt>Saldo {f.from === today ? 'atual' : 'no início do mês'}</dt>
              <dd>{value(f.openingCents)}</dd>
            </div>
            <div className={f.lowestCents < 0 ? 'negative' : ''}>
              <dt>Menor saldo, {short(f.lowestDate)}</dt>
              <dd>{value(f.lowestCents)}</dd>
            </div>
          </dl>
          {noIncome && (
            <div className="notice forecast-empty">
              Não há receitas previstas neste período. Inclua o salário e outras entradas para a previsão ficar
              completa.
              {addIncome && (
                <div>
                  <button
                    type="button"
                    className="btn small"
                    onClick={() => {
                      setOpen(false)
                      addIncome()
                    }}
                  >
                    <Plus /> Adicionar receita
                  </button>
                </div>
              )}
            </div>
          )}
          <table className="forecast-days">
            <thead>
              <tr>
                <th scope="col">Dia</th>
                <th scope="col">Movimento</th>
                <th scope="col">Saldo</th>
              </tr>
            </thead>
            <tbody>
              {f.days.map((day) => (
                <tr key={day.date} className={day.date === f.lowestDate ? 'lowest' : ''}>
                  <th scope="row">
                    {day.date === today ? 'Hoje' : dateLabel(day.date).slice(0, 5)}
                    {day.date === f.lowestDate && <small>Menor saldo</small>}
                  </th>
                  <td>
                    {day.incomeCents > 0 && <span className="positive">+ {value(day.incomeCents)}</span>}
                    {day.expenseCents > 0 && <span>− {value(day.expenseCents)}</span>}
                  </td>
                  <td className={day.balanceCents < 0 ? 'negative' : ''}>{value(day.balanceCents)}</td>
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
      )}
    </>
  )
}
