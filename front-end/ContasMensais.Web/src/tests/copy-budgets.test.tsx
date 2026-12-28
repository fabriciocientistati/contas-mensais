// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import Planning from '../planning/Planning'
import api from '../services/api'
import type { Budget, Summary } from '../finance'

const categories = ['Mercado', 'Lazer', 'Casa'].map((name) => ({ id: name, name, color: '#106040', version: 1 }))
const limit = (categoryId: string, limitCents: number): Budget => ({
  categoryId,
  limitCents,
  spentCents: 0,
  version: 1,
})
const summary = { categories, future: [] } as unknown as Summary

describe('Copiar limites do mês anterior', () => {
  let root: Root
  let container: HTMLDivElement
  let previous: () => Promise<{ data: Budget[] }>
  const refresh = vi.fn()
  beforeEach(() => {
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
    HTMLDialogElement.prototype.showModal = function () {
      this.open = true
    }
    HTMLDialogElement.prototype.close = function () {
      this.open = false
    }
    previous = async () => ({ data: [limit('Mercado', 80000), limit('Lazer', 20000), limit('Casa', 150000)] })
    vi.spyOn(api, 'get').mockImplementation(((path: string, config: { params?: { ano: number; mes: number } }) => {
      if (path === '/metas' || path === '/financeiro/assinaturas') return Promise.resolve({ data: [] })
      return config.params?.ano === 2026 && config.params.mes === 12
        ? previous()
        : Promise.resolve({ data: [limit('Casa', 160000)] })
    }) as typeof api.get)
    container = document.createElement('div')
    document.body.append(container)
    root = createRoot(container)
  })
  afterEach(() => {
    act(() => root.unmount())
    container.remove()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
    refresh.mockReset()
  })
  const render = (readOnly = false) =>
    act(async () =>
      root.render(<Planning summary={summary} year={2027} month={1} refresh={refresh} readOnly={readOnly} />),
    )
  const button = (label: string) =>
    [...container.querySelectorAll('button')].find((b) => b.textContent!.includes(label))

  it('vira o ano, oferece só o que falta e envia as categorias marcadas', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: { copied: 1 } })
    await render()
    act(() => button('Copiar limites do mês anterior')!.click())
    const rows = [...container.querySelectorAll('.p-copy label')]
    expect(rows.map((row) => row.querySelector('span')!.textContent)).toEqual(['Lazer', 'Mercado'])
    expect(container.textContent).toContain('Copiar limites de dezembro')
    act(() => rows[0].querySelector('input')!.click())
    await act(async () => button('Copiar 1 limite')!.click())
    expect(post).toHaveBeenCalledWith(
      '/orcamentos/copiar',
      expect.objectContaining({ year: 2027, month: 1, categoryIds: ['Mercado'] }),
    )
    expect(container.querySelector('dialog')).toBeNull()
    expect(refresh).toHaveBeenCalledOnce()
  })

  it('exclui um limite somente depois da confirmação', async () => {
    const post = vi.spyOn(api, 'post').mockResolvedValue({ data: undefined })
    await render()
    act(() => container.querySelector<HTMLButtonElement>('[aria-label="Editar orçamento de Casa"]')!.click())
    act(() => button('Excluir limite')!.click())
    expect(post).not.toHaveBeenCalled()
    expect(container.textContent).toContain('Seus lançamentos não mudam')
    await act(async () => button('Confirmar exclusão')!.click())
    expect(post).toHaveBeenCalledWith(
      '/orcamentos/excluir',
      expect.objectContaining({ year: 2027, month: 1, categoryId: 'Casa', version: 1 }),
    )
    expect(container.querySelector('dialog')).toBeNull()
  })

  it('não oferece a cópia a leitores nem trava a tela se o mês anterior falhar', async () => {
    await render(true)
    expect(button('Copiar limites do mês anterior')).toBeUndefined()
    previous = () => Promise.reject(new Error('falha'))
    act(() => root.unmount())
    root = createRoot(container)
    await render()
    expect(button('Copiar limites do mês anterior')).toBeUndefined()
    expect(container.textContent).toContain('Orçamento mensal')
  })
})
