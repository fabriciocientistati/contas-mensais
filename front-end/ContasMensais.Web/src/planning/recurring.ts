import { useEffect, useState } from 'react'
import { brl, dateLabel, errorMessage, type Summary } from '../finance'
import { merchantDisplay } from '../merchantDisplay'
import api from '../services/api'

export type RecurringCharge = {
  description: string
  amountCents: number
  categoryId: string | null
  onCard: boolean
  lastDate: string
  nextDate: string | null
  months: number
  variable: boolean
  increase: { previousCents: number; currentCents: number; date: string; variable: boolean } | null
}

/** Recarrega junto com o resumo, para acompanhar qualquer lançamento novo. */
export function useRecurringCharges(summary: Summary, enabled = true) {
  const [charges, setCharges] = useState<RecurringCharge[]>()
  const [error, setError] = useState('')
  useEffect(() => {
    if (!enabled) return
    const controller = new AbortController()
    api
      .get<RecurringCharge[]>('/financeiro/assinaturas', { signal: controller.signal })
      .then(({ data }) => {
        if (controller.signal.aborted) return
        setCharges(data)
        setError('')
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [summary, enabled])
  return { charges, error }
}

export function increaseText(charge: RecurringCharge) {
  const change = charge.increase!
  const name = merchantDisplay(charge.description)
  const upcoming = isUpcoming(charge)
  const when = upcoming ? ' em ' + dateLabel(change.date).slice(0, 5) : ''
  return change.variable
    ? name +
        (upcoming ? ' virá ' : ' veio ') +
        brl(change.currentCents) +
        when +
        ', acima da média de ' +
        brl(change.previousCents) +
        '.'
    : name +
        (upcoming ? ' sobe de ' : ' subiu de ') +
        brl(change.previousCents) +
        ' para ' +
        brl(change.currentCents) +
        when +
        '.'
}

/** O aumento está em uma cobrança já lançada para o próximo mês, não na que aparece na lista. */
export const isUpcoming = (charge: RecurringCharge) => !!charge.increase && charge.increase.date > charge.lastDate

const storage = 'cm:aumentos-vistos'
/** Guarda só um número no aparelho, sem o nome ou o valor da cobrança. */
export function increaseKey(charge: RecurringCharge) {
  let hash = 2166136261
  for (const char of charge.description + '|' + charge.increase?.currentCents + '|' + charge.increase?.date)
    hash = Math.imul(hash ^ char.codePointAt(0)!, 16777619)
  return hash >>> 0
}
export function seenIncreases(): number[] {
  try {
    const value: unknown = JSON.parse(localStorage.getItem(storage) ?? '[]')
    return Array.isArray(value) ? value.filter((n) => typeof n === 'number') : []
  } catch {
    return []
  }
}
export function rememberIncreases(keys: number[]) {
  try {
    localStorage.setItem(storage, JSON.stringify([...new Set([...seenIncreases(), ...keys])].slice(-200)))
  } catch {
    // Sem armazenamento local, o aviso apenas volta na próxima abertura.
  }
}
