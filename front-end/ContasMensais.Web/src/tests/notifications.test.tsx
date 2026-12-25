// @vitest-environment jsdom
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { Center } from '../notifications/Center'
import { dueBadge } from '../notifications/inbox'
import api from '../services/api'
import type { Summary } from '../finance'

const today = '2026-12-15'
const openEntry = {
  id: 'condominio',
  description: 'Condomínio',
  amountCents: 29000,
  dueDate: today,
  paidDate: null,
}
const activity = {
  id: 'aviso',
  entryId: 'condominio',
  description: 'Condomínio',
  actorName: 'Marina',
  mine: false,
  action: 'pagamento',
  amountCents: 29000,
  recordedAt: '2026-12-15T15:00:00Z',
  dueDate: today,
  read: false,
  count: 1,
}
const page = {
  today,
  asOf: '2026-12-15T15:03:00Z',
  unread: 1,
  total: 1,
  agenda: [openEntry],
  activities: [activity],
  overdue: 0,
  dueToday: 1,
  upcoming: 0,
  overdueCents: 0,
  dueTodayCents: 29000,
  upcomingCents: 0,
  preferences: { daysBefore: 7, created: true, paid: true, changes: true, version: 0 },
}
describe('Central de notificações', () => {
  let root: Root
  let container: HTMLDivElement
  const inspect = vi.fn()
  const refresh = vi.fn()
  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
    container = document.createElement('div')
    document.body.append(container)
    root = createRoot(container)
    Object.defineProperty(HTMLDialogElement.prototype, 'showModal', {
      configurable: true,
      value() {
        this.open = true
      },
    })
    Object.defineProperty(HTMLDialogElement.prototype, 'close', {
      configurable: true,
      value() {
        this.open = false
      },
    })
    vi.spyOn(api, 'get').mockResolvedValue({ data: page })
    vi.spyOn(api, 'post').mockResolvedValue({ status: 204 })
  })
  afterEach(async () => {
    await act(async () => root.unmount())
    container.remove()
    vi.unstubAllGlobals()
    vi.restoreAllMocks()
    vi.clearAllMocks()
  })
  async function render(readOnly = false) {
    await act(async () => {
      root.render(
        <Center
          summary={{ categories: [] } as unknown as Summary}
          year={2026}
          month={12}
          name="Nossa casa"
          otherUnread={0}
          revision={0}
          household
          offline={false}
          zone="America/Cuiaba"
          readOnly={readOnly}
          inspect={inspect}
          refresh={refresh}
          onClose={() => {}}
        />,
      )
    })
  }
  async function click(text: string) {
    const button = Array.from(container.querySelectorAll('button')).find((b) =>
      b.textContent?.startsWith(text),
    )
    expect(button).toBeDefined()
    await act(async () => button!.click())
  }
  it('mostra prazos na virada de ano sem converter dias em horários locais', () => {
    expect(dueBadge('2027-01-01', '2026-12-31').text).toBe('Amanhã')
    expect(dueBadge('2026-12-31', '2027-01-01').text).toBe('Vencida · 31/12')
    expect(dueBadge(today, today).text).toBe('Hoje')
    expect(dueBadge('2027-12-15', today).text).toBe('15/12/27')
  })
  it('consulta a versão atual antes de abrir a confirmação de pagamento', async () => {
    await render()
    const entry = { ...openEntry, version: 2 }
    vi.mocked(api.get).mockResolvedValueOnce({ data: entry })
    await click('Pagar')
    expect(api.get).toHaveBeenLastCalledWith('/lancamentos/condominio')
    expect(inspect).toHaveBeenCalledWith(entry, true)
    expect(api.post).not.toHaveBeenCalled()
  })
  it('evita oferecer pagamento se o outro participante já registrou a baixa', async () => {
    await render()
    vi.mocked(api.get).mockResolvedValueOnce({ data: { ...openEntry, paidDate: today } })
    await click('Pagar')
    expect(container.textContent).toContain('Pagamento já registrado')
    expect(inspect).not.toHaveBeenCalled()
    expect(refresh).toHaveBeenCalled()
  })
  it('a mera abertura não marca avisos como lidos e o leitor pode limpar só sua caixa até o instante exibido', async () => {
    await render(true)
    expect(container.textContent).not.toContain('Pagar')
    await click('Atividades')
    expect(container.textContent).toContain('Marina pagou')
    expect(api.post).not.toHaveBeenCalled()
    await click('Marcar todas')
    expect(api.post).toHaveBeenCalledWith('/notificacoes/lidas', { all: true, through: page.asOf })
  })
  it('abre o lançamento e marca só o aviso escolhido', async () => {
    await render()
    await click('Atividades')
    vi.mocked(api.get).mockResolvedValueOnce({ data: openEntry })
    await click('Marina')
    expect(api.post).toHaveBeenCalledWith('/notificacoes/lidas', { ids: ['aviso'] })
    expect(inspect).toHaveBeenCalledWith(openEntry, false)
  })
})
