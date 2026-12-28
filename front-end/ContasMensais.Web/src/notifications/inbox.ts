import { useEffect, useRef, useState } from 'react'
import type { Entry, Space } from '../finance'
import api from '../services/api'
import { notify } from '../utils/notify'

export type Preferences = {
  created: boolean
  paid: boolean
  changes: boolean
  daysBefore: number
  version: number
}
export type Activity = {
  id: string
  entryId: string
  actorName: string
  mine: boolean
  action: 'criação' | 'pagamento' | 'edição' | 'estorno' | 'cancelamento' | 'importação'
  description: string
  amountCents: number
  count: number
  dueDate: string
  recordedAt: string
  read: boolean
}
export type Digest = {
  today: string
  unread: number
  overdue: number
  dueToday: number
  upcoming: number
  scheduled?: number
  stamp: string
  preferences: Preferences
}
export type Inbox = Digest & {
  asOf: string
  overdueCents: number
  dueTodayCents: number
  upcomingCents: number
  total: number
  agenda: AgendaPayment[]
  activities: Activity[]
}
export type AgendaPayment = {
  id: string
  description: string
  dueDate: string
  amountCents: number
} & ({ invoice: true; entry: null } | { invoice: false; entry: Entry })
export function dueBadge(due: string, today: string) {
  const days = (Date.parse(due) - Date.parse(today)) / 86400000
  const date = due.slice(8, 10) + '/' + due.slice(5, 7) + (Math.abs(days) > 180 ? '/' + due.slice(2, 4) : '')
  return {
    tone: days < 0 ? 'red' : days <= 2 ? 'amber' : '',
    text: days < 0 ? 'Vencida · ' + date : days === 0 ? 'Hoje' : days === 1 ? 'Amanhã' : date,
  }
}
export function needsAttention(digest?: Digest) {
  return !!(digest && (digest.overdue || digest.dueToday || digest.upcoming || digest.unread || digest.scheduled))
}
export function useInbox(
  spaces: Space[],
  owner: string,
  offline: boolean,
  revision: number,
  refresh: () => void,
  refreshSpaces: () => void,
) {
  const [digests, setDigests] = useState<Record<string, Digest>>({})
  const previous = useRef<Record<string, Digest>>({})
  useEffect(() => {
    if (offline || !spaces.length) return
    let active = true
    let running = false
    async function check() {
      if (document.hidden || running) return
      running = true
      let changed = false
      let revoked = false
      const next: Record<string, Digest> = {}
      await Promise.all(
        spaces.map(async (space) => {
          const id = space.ownerId
          const old = previous.current[id]
          try {
            const { data } = await api.get<Digest>('/notificacoes/resumo', { headers: { 'X-Espaco': id } })
            if (!active) return
            next[id] = data
            if (old && old.stamp !== data.stamp) {
              if (id === owner) changed = true
              if (data.unread > old.unread) notify('Nova atividade em ' + space.nome + '.')
            }
          } catch (error) {
            if ((error as { response?: { status: number } }).response?.status === 403) revoked = true
            else if (old) next[id] = old
          }
        }),
      )
      running = false
      if (!active) return
      previous.current = next
      setDigests(next)
      if (revoked) refreshSpaces()
      if (changed) refresh()
    }
    void check()
    const timer = window.setInterval(check, 15000)
    document.addEventListener('visibilitychange', check)
    window.addEventListener('focus', check)
    return () => {
      active = false
      clearInterval(timer)
      document.removeEventListener('visibilitychange', check)
      window.removeEventListener('focus', check)
    }
  }, [spaces, owner, offline, revision, refresh, refreshSpaces])
  return digests
}
