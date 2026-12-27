// @vitest-environment jsdom
import { act } from 'react'
import { createRoot } from 'react-dom/client'
import { expect, it, vi } from 'vitest'
import { PicPayImport } from '../documents/DocumentImport'
import type { Summary } from '../finance'
import api from '../services/api'

it('reutiliza uma categoria lembrada e registra a correção escolhida na confirmação', async () => {
  vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
  vi.stubGlobal('crypto', { subtle: { digest: vi.fn().mockResolvedValue(new Uint8Array(32).buffer) } })
  const container = document.createElement('div')
  document.body.append(container)
  const root = createRoot(container)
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
  const get = vi.spyOn(api, 'get').mockImplementation(async (route) => ({
    data:
      route === '/categorias/regras'
        ? [{ description: 'MP * LOJA FICTICIA', categoryId: 'moradia' }]
        : [{ id: 'card-a', name: 'Cartão principal', items: [] }],
  }))
  const post = vi.spyOn(api, 'post').mockResolvedValue({ status: 200 })
  const source = {
    name: 'fatura.csv',
    fingerprint: 'teste',
    skipped: 1,
    issues: [],
    rows: [
      {
        line: 2,
        description: 'Loja fictícia',
        date: '2026-12-05',
        cents: 1250,
        first: 3,
        count: 6,
        cardEnding: '0042',
        bankCategory: 'Parcelamentos',
      },
    ],
  }
  const summary = {
    today: '2026-12-26',
    categories: [
      { id: 'outros', name: 'Outros', color: '', version: 0 },
      { id: 'moradia', name: 'Moradia', color: '', version: 0 },
    ],
  } as Summary
  const submit = async () =>
    act(async () => {
      container.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })
  try {
    await act(async () =>
      root.render(
        <PicPayImport
          source={source}
          summary={summary}
          year={2026}
          month={12}
          refresh={() => {}}
          readOnly={false}
          close={() => {}}
        />,
      ),
    )
    expect(get).toHaveBeenCalled()
    expect(container.textContent).toContain('Lembrada')
    expect(post).not.toHaveBeenCalled()
    await submit()
    expect(container.textContent).toContain('Informe o vencimento')
    expect(post).not.toHaveBeenCalled()
    const due = container.querySelector<HTMLInputElement>('input[type=date]')!
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(due, '2026-12-29')
      due.dispatchEvent(new Event('input', { bubbles: true }))
    })
    const change = async (label: string, value: string) => {
      const field = [...container.querySelectorAll('label')].find((item) =>
        item.textContent?.trim().startsWith(label),
      )
      const input = field?.querySelector('select')
      expect(input).toBeTruthy()
      await act(async () => {
        input!.value = value
        input!.dispatchEvent(new Event('change', { bubbles: true }))
      })
    }
    await change('Cartão para final', 'card-a')
    await change('Categoria', 'outros')
    await submit()
    expect(container.textContent).toContain('Novas (1)')
    expect(post).not.toHaveBeenCalled()
    await act(async () => {
      const confirm = [...container.querySelectorAll('button')].find(
        (button) => button.textContent?.trim() === 'Registrar 1 compra',
      )
      expect(confirm).toBeTruthy()
      confirm!.click()
    })
    expect(post).toHaveBeenCalledTimes(1)
    expect(post).toHaveBeenCalledWith(
      '/cartoes/card-a/compras',
      expect.objectContaining({
        categoryId: 'outros',
        firstInstallment: 3,
        count: 6,
        invoiceDue: '2026-12-29',
        purchaseDate: '2026-12-05',
        amountCents: 7500,
        rememberCategory: true,
      }),
    )
  } finally {
    await act(async () => root.unmount())
    container.remove()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
  }
})
