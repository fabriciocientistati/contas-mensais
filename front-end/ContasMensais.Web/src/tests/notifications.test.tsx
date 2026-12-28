// @vitest-environment jsdom
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { Center } from '../notifications/Center'
import NoticeSettings from '../notifications/NoticeSettings'
import ErrorBoundary from '../components/ErrorBoundary'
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
  agenda: [{ ...openEntry, invoice: false, entry: openEntry }],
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
  const viewInvoice = vi.fn()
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
          viewInvoice={viewInvoice}
          manageNotices={() => {}}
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
  it('salva pendências com requestId mesmo quando o resumo de atividades tem formato inválido', async () => {
    vi.mocked(api.get).mockImplementation(async (url) => {
      if (url === '/lembretes') return { data: { enabled: false, daysBefore: 3, version: 4, items: [] } }
      return { data: {} }
    })
    const put = vi.spyOn(api, 'put').mockResolvedValue({ status: 200 })
    await act(async () => {
      root.render(
        <NoticeSettings
          summary={{ today } as Summary}
          year={2026}
          month={12}
          refresh={refresh}
          readOnly={false}
        />,
      )
    })
    expect(container.textContent).toContain('Resposta inválida das preferências de atividades.')
    await click('Configurar pendências')
    expect(container.textContent).toContain('Sua configuração pessoal neste espaço.')
    await act(async () => container.querySelector<HTMLInputElement>('input[name="enabled"]')!.click())
    await act(async () => {
      container
        .querySelector('dialog form')!
        .dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })
    expect(put).toHaveBeenCalledWith('/lembretes', {
      requestId: expect.stringMatching(/^[0-9a-f-]{36}$/i),
      enabled: true,
      daysBefore: 3,
      version: 4,
    })
    expect(refresh).toHaveBeenCalledOnce()
  })
  it('mostra uma recuperação acionável quando um componente falha ao renderizar', async () => {
    let fail = true
    function Problem() {
      if (fail) throw new Error('Resposta inválida de teste')
      return <p>Tela recuperada</p>
    }
    vi.spyOn(console, 'error').mockImplementation(() => {})
    await act(async () =>
      root.render(
        <ErrorBoundary>
          <Problem />
        </ErrorBoundary>,
      ),
    )
    expect(container.querySelector('[role="alert"]')?.textContent).toContain('Algo deu errado')
    fail = false
    await click('Recarregar')
    expect(container.textContent).toContain('Tela recuperada')
  })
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
  it('abre a fatura diretamente pelo cartão e vencimento', async () => {
    vi.mocked(api.get).mockResolvedValue({
      data: {
        ...page,
        agenda: [
          {
            id: 'cartao',
            invoice: true,
            entry: null,
            description: 'Cartão da casa',
            dueDate: today,
            amountCents: 1509611,
          },
        ],
      },
    })
    await render()
    expect(container.textContent).toContain('15.096,11')
    const button = container.querySelector<HTMLButtonElement>('button[aria-label^="Ver fatura"]')
    await act(async () => button!.click())
    expect(viewInvoice).toHaveBeenCalledWith('cartao', today)
    expect(inspect).not.toHaveBeenCalled()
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
