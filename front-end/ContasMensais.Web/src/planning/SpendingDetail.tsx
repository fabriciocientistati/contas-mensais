import { useEffect, useState } from 'react'
import { brl, dateLabel, errorMessage, months } from '../finance'
import { merchantDisplay } from '../merchantDisplay'
import api from '../services/api'
import { Loading, Modal } from '../ui'
import './recurring.css'

type Spending = {
  id: string
  categoryId: string | null
  description: string
  date: string
  dueDate: string
  amountCents: number
  onCard: boolean
  purchaseDate: string | null
  installment: number | null
  installmentCount: number | null
}

/** Mostra de onde vem o valor de uma categoria no mês. */
export default function SpendingDetail({
  categoryId,
  name,
  year,
  month,
  onClose,
}: {
  categoryId: string | null
  name: string
  year: number
  month: number
  onClose: () => void
}) {
  const [items, setItems] = useState<Spending[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    const controller = new AbortController()
    api
      .get<Spending[]>('/financeiro/gastos', { params: { ano: year, mes: month }, signal: controller.signal })
      .then(({ data }) => {
        if (!controller.signal.aborted) setItems(data.filter((item) => item.categoryId === categoryId))
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [categoryId, year, month])
  const short = (iso: string) => dateLabel(iso).slice(0, 5)
  function details(item: Spending) {
    if (!item.onCard) return 'Vencimento em ' + short(item.dueDate)
    const parts = (item.installmentCount ?? 1) > 1
    return (
      (parts
        ? 'Parcela ' + item.installment + ' de ' + item.installmentCount + ', compra em ' + dateLabel(item.purchaseDate!)
        : 'Compra em ' + short(item.purchaseDate!)) +
      ' · fatura de ' +
      short(item.dueDate)
    )
  }
  return (
    <Modal
      title={'Gastos com ' + name}
      subtitle={
        months[month - 1] + ' de ' + year + '. Compras no cartão contam no mês da compra, não no da fatura.'
      }
      onClose={onClose}
    >
      {error ? (
        <p className="error-text" role="alert">
          {error}
        </p>
      ) : !items ? (
        <Loading />
      ) : !items.length ? (
        <div className="empty">Nenhum gasto neste mês.</div>
      ) : (
        <>
          <ul className="recurring-list">
            {items.map((item) => (
              <li key={item.id}>
                <span>
                  <b>{merchantDisplay(item.description)}</b>
                  <small>{details(item)}</small>
                </span>
                <span className="recurring-value">
                  <strong>{brl(item.amountCents)}</strong>
                </span>
              </li>
            ))}
          </ul>
          <p className="p-line spending-total">
            <span>
              Total · {items.length} {items.length === 1 ? 'gasto' : 'gastos'}
            </span>
            <strong>{brl(items.reduce((sum, item) => sum + item.amountCents, 0))}</strong>
          </p>
        </>
      )}
    </Modal>
  )
}
