import { useState } from 'react'
import { brl, months, type Budget, type Category } from '../finance'
import { Modal } from '../ui'
import { useSubmission } from './useSubmission'

type Props = {
  /** Limites do mês anterior que ainda não existem no mês escolhido. */
  limits: Budget[]
  categories: Category[]
  year: number
  month: number
  onClose: () => void
  onCopied: () => void
}

export default function CopyBudgets({ limits, categories, year, month, onClose, onCopied }: Props) {
  const [skipped, setSkipped] = useState<string[]>([])
  const { pending, error, save } = useSubmission(onCopied)
  const source = months[(month + 10) % 12].toLowerCase()
  const rows = limits
    .map((limit) => ({ ...limit, category: categories.find((c) => c.id === limit.categoryId) }))
    .sort((a, b) => (a.category?.name ?? '').localeCompare(b.category?.name ?? '', 'pt-BR'))
  const chosen = rows.filter((row) => !skipped.includes(row.categoryId))
  const total = chosen.reduce((sum, row) => sum + row.limitCents, 0)
  const toggle = (id: string) =>
    setSkipped((ids) => (ids.includes(id) ? ids.filter((x) => x !== id) : [...ids, id]))
  return (
    <Modal
      title={'Copiar limites de ' + source}
      subtitle={
        'Para ' + months[month - 1].toLowerCase() + ' de ' + year + '. Limites já definidos não mudam.'
      }
      onClose={() => !pending && onClose()}
    >
      <form
        onSubmit={(event) => {
          event.preventDefault()
          if (!chosen.length || pending) return
          void save(
            '/orcamentos/copiar',
            { year, month, categoryIds: chosen.map((row) => row.categoryId) },
            chosen.length === 1 ? 'Limite copiado.' : 'Limites copiados.',
          )
        }}
      >
        <div className="p-copy">
          {rows.map((row) => (
            <label className="p-check" key={row.categoryId}>
              <input
                type="checkbox"
                checked={!skipped.includes(row.categoryId)}
                disabled={pending}
                onChange={() => toggle(row.categoryId)}
              />
              <span>{row.category?.name ?? 'Categoria'}</span>
              <strong>{brl(row.limitCents)}</strong>
            </label>
          ))}
        </div>
        <p className="p-line p-copy-total">
          <span>Total selecionado</span>
          <strong>{brl(total)}</strong>
        </p>
        {error && (
          <p role="alert" className="error-text">
            {error}
          </p>
        )}
        <div className="modal-footer">
          <button className="btn" type="button" disabled={pending} onClick={onClose}>
            Cancelar
          </button>
          <button className="btn primary" disabled={pending || !chosen.length}>
            {pending
              ? 'Copiando…'
              : chosen.length === 1
                ? 'Copiar 1 limite'
                : 'Copiar ' + chosen.length + ' limites'}
          </button>
        </div>
      </form>
    </Modal>
  )
}
