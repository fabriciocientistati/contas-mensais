// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, type ReactNode } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import Accounts from '../components/Accounts'
import Dashboard from '../components/Dashboard'
import FormularioNovaConta from '../components/FormularioNovaConta'
import api from '../services/api'
import { defaultWallet, type Summary, type Wallet } from '../finance'

const wallet = (id: string, name: string, kind: Wallet['kind'], balanceCents: number): Wallet => ({
  id,
  name,
  kind,
  balanceCents,
  openingCents: 0,
  openingDate: '2026-01-01',
  version: 1,
})
const wallets = [
  wallet('b', 'Banco', 'banco', 30000),
  wallet('c', 'Carteira', 'carteira', 20000),
  wallet('i', 'Investimento', 'investimento', 900000),
  wallet('r', 'Reserva', 'reserva', 100000),
]
const summary = (extra: Partial<Summary> = {}) =>
  ({
    today: '2026-12-30',
    balanceCents: 1050000,
    projectedCents: 1120000,
    receivedCents: 0,
    receivableCents: 0,
    payableCents: 0,
    paidCents: 0,
    wallets,
    mainWalletId: 'c',
    categories: [],
    byCategory: [],
    overdue: [],
    upcoming: [],
    future: [],
    annual: [],
    ...extra,
  }) as unknown as Summary
const none = () => {}
const view = { year: 2026, month: 12, refresh: none, readOnly: false }
const energy = '83820000001-0 79401234567-1 89012345678-5 90123456789-4'
function withChecksum(code: string) {
  let crc = 0xffff
  for (const byte of new TextEncoder().encode(code)) {
    crc ^= byte << 8
    for (let bit = 0; bit < 8; bit++) crc = ((crc << 1) ^ (crc & 0x8000 ? 0x1021 : 0)) & 0xffff
  }
  return code + crc.toString(16).toUpperCase().padStart(4, '0')
}
const pix = withChecksum(
  '00020126390014BR.GOV.BCB.PIX0117teste@example.org53039865406179.405802BR5917ENERGIA DE ENSAIO6009SAO PAULO62070503***6304',
)

describe('Conta principal e código no lançamento', () => {
  let root: Root
  let container: HTMLDivElement
  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
    vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener: none, removeEventListener: none }))
    HTMLDialogElement.prototype.showModal = function () {
      this.open = true
    }
    HTMLDialogElement.prototype.close = function () {
      this.open = false
    }
    vi.spyOn(api, 'get').mockResolvedValue({ data: [] })
    container = document.createElement('div')
    document.body.append(container)
    root = createRoot(container)
  })
  afterEach(() => {
    act(() => root.unmount())
    container.remove()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
  })
  const show = (node: ReactNode) => act(async () => root.render(node))
  const text = (selector: string) => container.querySelector(selector)!.textContent!.replace(/\u00a0/g, ' ')
  const dashboard = (s: Summary) => {
    // A agenda tem consulta própria e fica fora deste teste.
    vi.spyOn(api, 'get').mockReturnValue(new Promise(() => {}))
    return show(
      <Dashboard
        {...view}
        summary={s}
        offline={false}
        budgets={[]}
        openAgenda={none}
        viewInvoice={none}
        changeMonth={none}
        planning={none}
        accounts={none}
        inspect={none}
        newWallet={none}
      />,
    )
  }

  it('mostra só a principal no saldo atual e mantém o previsto com todas as contas', async () => {
    await dashboard(summary())
    expect(text('.balance')).toContain('R$ 200,00Carteira · conta principal')
    expect(text('.metric.forecast')).toContain('R$ 11.200,00Até 31 de dezembro · todas as contas')
  })
  it('sem escolha, mantém a soma e convida a escolher', async () => {
    await dashboard(summary({ mainWalletId: null }))
    expect(text('.balance')).toContain('R$ 10.500,00Soma de 4 contasEscolher conta principal')
    expect(text('.metric.forecast')).not.toContain('todas as contas')
  })
  it('separa o dia a dia do dinheiro guardado e troca a principal', async () => {
    const put = vi.spyOn(api, 'put').mockResolvedValue({ data: {} })
    await show(<Accounts {...view} summary={summary({ mainWalletId: null })} />)
    const groups = [...container.querySelectorAll('.wallet-groups > section')].map((g) => g.textContent!.replace(/\u00a0/g, ' '))
    expect(groups[0]).toContain('R$ 500,00')
    expect(groups[1]).toContain('Dinheiro guardadoReserva e investimentosR$ 10.000,00')
    const choice = () => container.querySelector<HTMLSelectElement>('.main-choice select')!
    expect([...choice().options].map((o) => o.text)).toEqual(['Escolha a conta', 'Banco', 'Carteira'])
    await act(async () => {
      choice().value = 'c'
      choice().dispatchEvent(new Event('change', { bubbles: true }))
    })
    expect(put).toHaveBeenCalledWith('/carteiras/c', expect.objectContaining({ main: true, version: 1, kind: 'carteira' }))
    // Continua à vista depois da escolha, e explica quando não há o que escolher.
    await show(<Accounts {...view} summary={summary()} />)
    expect([...choice().options].map((o) => o.text)).toEqual(['Carteira', 'Banco'])
    await show(<Accounts {...view} summary={summary({ wallets: wallets.slice(1) })} />)
    expect(choice()).toBeNull()
    expect(text('.main-choice')).toContain('única conta do dia a dia')
  })
  it('não sugere o dinheiro guardado para pagar', () => {
    expect(defaultWallet(summary())?.id).toBe('c')
    expect(defaultWallet(summary({ mainWalletId: null, wallets: [wallets[3], wallets[1]] }))?.id).toBe('c')
  })

  const form = () =>
    show(<FormularioNovaConta {...view} summary={summary()} onClose={none} cards={none} newWallet={none} />)
  const input = (name: string) => container.querySelector<HTMLInputElement>('[name=' + name + ']')!
  const paste = (value: string) =>
    act(() => {
      const field = input('code')
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(field, value)
      field.dispatchEvent(new Event('input', { bubbles: true }))
    })
  const submit = () =>
    act(async () => {
      container.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })
  const amount = () => container.querySelector<HTMLInputElement>('input[inputmode=decimal]')!.value
  const due = () => container.querySelector<HTMLInputElement>('input[type=date][min]')!.value

  it('preenche os dados do Pix com a data de hoje e aceita o boleto da mesma conta', async () => {
    await form()
    await paste(pix)
    expect(text('.code-chip')).toContain('Pix reconhecidoENERGIA DE ENSAIO · R$ 179,40 · sem vencimento')
    expect([input('description').value, amount(), due()]).toEqual(['ENERGIA DE ENSAIO', '179,40', '2026-12-30'])
    expect(text('form')).toContain('Colocamos hoje')
    await paste(energy)
    expect(container.querySelectorAll('.code-chip')).toHaveLength(2)
    expect(input('code')).toBeNull()
    act(() => container.querySelector<HTMLButtonElement>('[aria-label="Remover Boleto"]')!.click())
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
    await submit()
    expect(post).toHaveBeenCalledWith(
      '/lancamentos',
      expect.objectContaining({ amountCents: 17940, dueDate: '2026-12-30', walletId: 'c', paymentCodes: { boleto: null, pix } }),
    )
  })
  it('não inventa o vencimento de um boleto sem data e recusa um código incompleto', async () => {
    await form()
    await paste(energy.slice(0, 40))
    expect(container.querySelector('.code-chip')).toBeNull()
    expect(text('.payment-code')).toContain('Não reconhecemos este código')
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: {} })
    await submit()
    expect(post).not.toHaveBeenCalled()
    await paste('')
    await paste('Linha digitável: ' + energy)
    expect([input('description').value, amount(), due()]).toEqual(['Energia elétrica', '179,40', ''])
    expect(text('form')).toContain('Informe o vencimento.')
  })
})
