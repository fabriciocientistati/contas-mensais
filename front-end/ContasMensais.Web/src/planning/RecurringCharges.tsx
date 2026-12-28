import { useState } from 'react'
import { Repeat2, TrendingUp, X } from 'lucide-react'
import { brl, dateLabel, type Summary } from '../finance'
import { merchantDisplay } from '../merchantDisplay'
import { Loading } from '../ui'
import { increaseKey, increaseText, isUpcoming, rememberIncreases, seenIncreases, useRecurringCharges } from './recurring'
import './recurring.css'

export function RecurringPanel({ summary }: { summary: Summary }) {
  const { charges, error } = useRecurringCharges(summary)
  const total = charges?.reduce((sum, charge) => sum + charge.amountCents, 0) ?? 0
  return (
    <section className="panel p-wide">
      <div className="panel-head">
        <div>
          <h2 className="p-heading">
            <Repeat2 />
            Assinaturas e contas mensais
          </h2>
          <p className="caption">Reconhecidas pelas cobranças que se repetem todo mês</p>
        </div>
        {total > 0 && (
          <span className="recurring-total">
            <strong>{brl(total)}</strong> por mês
          </span>
        )}
      </div>
      <div className="panel-body">
        {error ? (
          <p className="muted" role="alert">
            {error}
          </p>
        ) : !charges ? (
          <Loading />
        ) : !charges.length ? (
          <div className="empty">
            As cobranças aparecem aqui depois de três meses seguidos, uma vez por mês. Parcelas não entram.
          </div>
        ) : (
          <ul className="recurring-list">
            {charges.map((charge) => (
              <li key={charge.description + charge.lastDate}>
                <span>
                  <b>{merchantDisplay(charge.description)}</b>
                  <small>
                    {[
                      summary.categories.find((c) => c.id === charge.categoryId)?.name,
                      charge.onCard && 'No cartão',
                      charge.nextDate
                        ? 'Próxima em ' + dateLabel(charge.nextDate).slice(0, 5)
                        : 'Última em ' + dateLabel(charge.lastDate).slice(0, 5),
                      charge.variable && 'Valor variável',
                    ]
                      .filter(Boolean)
                      .join(' · ')}
                  </small>
                </span>
                <span className="recurring-value">
                  <strong>{brl(charge.amountCents)}</strong>
                  {charge.increase && (
                    <span className="tag amber" title={increaseText(charge)}>
                      <TrendingUp aria-hidden="true" />
                      {isUpcoming(charge)
                        ? 'Próxima: ' + brl(charge.increase.currentCents)
                        : (charge.increase.variable ? 'Média: ' : 'Antes: ') +
                          brl(charge.increase.previousCents)}
                    </span>
                  )}
                </span>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  )
}

/** Aviso discreto no painel. Some quando a pessoa fecha e só volta com um novo aumento. */
export function IncreaseAlert({
  summary,
  offline,
  open,
}: {
  summary: Summary
  offline: boolean
  open: () => void
}) {
  const { charges } = useRecurringCharges(summary, !offline)
  const [seen, setSeen] = useState(seenIncreases)
  // Um preço fixo que subiu importa mais do que a oscilação de uma conta de consumo.
  const news = (
    charges?.filter((charge) => charge.increase && !seen.includes(increaseKey(charge))) ?? []
  ).sort((a, b) => Number(a.variable) - Number(b.variable))
  if (!news.length) return null
  return (
    <section className="panel increase-alert" aria-label="Aumentos em cobranças mensais">
      <TrendingUp aria-hidden="true" />
      <div>
        {news.slice(0, 2).map((charge) => (
          <p key={increaseKey(charge)}>{increaseText(charge)}</p>
        ))}
        <button className="link" onClick={open}>
          {news.length > 2 ? 'Ver todos os ' + news.length + ' aumentos' : 'Ver cobranças mensais'}
        </button>
      </div>
      <button
        className="icon-btn"
        aria-label="Dispensar aviso de aumento"
        onClick={() => {
          const keys = news.map(increaseKey)
          rememberIncreases(keys)
          setSeen((old) => [...old, ...keys])
        }}
      >
        <X />
      </button>
    </section>
  )
}
