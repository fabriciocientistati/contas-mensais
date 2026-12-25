import { useEffect, useRef, useState, type ReactNode } from 'react'
import {
  CircleCheck,
  CircleAlert,
  X,
  ChevronLeft,
  ChevronRight,
  CalendarDays,
  LoaderCircle,
} from 'lucide-react'
import { months } from './finance'

export function Modal({
  title,
  subtitle,
  onClose,
  children,
  wide = false,
  className = '',
  tools,
}: {
  title: string
  subtitle?: ReactNode
  className?: string
  tools?: ReactNode
  onClose: () => void
  children: ReactNode
  wide?: boolean
}) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const d = dialog.current!
    const before = document.activeElement
    d.showModal()
    d.querySelector<HTMLElement>(
      '[data-focus],input:not(:disabled):not([type=hidden]),select:not(:disabled)',
    )?.focus({ preventScroll: true })
    return () => {
      d.close()
      if (before instanceof HTMLElement) before.focus({ preventScroll: true })
    }
  }, [])
  return (
    <dialog
      className={'modal' + (wide ? ' wide' : '') + ' ' + className}
      aria-label={title}
      ref={dialog}
      onCancel={(event) => {
        event.preventDefault()
        onClose()
      }}
      onClick={(event) => {
        if (event.target === dialog.current) onClose()
      }}
    >
      <div className="modal-content">
        <div className="modal-head">
          <div>
            <h2>{title}</h2>
            {subtitle && <p className="muted">{subtitle}</p>}
          </div>
          {tools}
          <button type="button" className="icon-btn" aria-label="Fechar" onClick={onClose}>
            <X />
          </button>
        </div>
        {children}
      </div>
    </dialog>
  )
}
export function Toasts() {
  const [toast, setToast] = useState<{ text: string; kind: string } | null>(null)
  useEffect(() => {
    let timer = 0
    const show = (e: Event) => {
      setToast((e as CustomEvent).detail)
      clearTimeout(timer)
      timer = window.setTimeout(() => setToast(null), 4200)
    }
    window.addEventListener('toast', show)
    return () => {
      window.removeEventListener('toast', show)
      clearTimeout(timer)
    }
  }, [])
  return (
    toast && (
      <div className={'toast ' + toast.kind} role="status">
        {toast.kind === 'error' ? <CircleAlert /> : <CircleCheck />}
        {toast.text}
        <button aria-label="Fechar aviso" className="icon-btn" onClick={() => setToast(null)}>
          <X />
        </button>
      </div>
    )
  )
}
export function Loading({ label = 'Carregando dados…' }: { label?: string }) {
  return (
    <div role="status" className="loading">
      <LoaderCircle className="spin" />
      {label}
    </div>
  )
}
export function MonthPicker({
  year,
  month,
  change,
  today,
  disabled,
}: {
  year: number
  month: number
  change: (y: number, m: number) => void
  today: string
  disabled: boolean
}) {
  const [open, setOpen] = useState(false)
  const [yearChoice, setYearChoice] = useState(year)
  function choose(y: number, m: number) {
    if (m < 1) {
      y--
      m = 12
    }
    if (m > 12) {
      y++
      m = 1
    }
    if (y < 1900 || y > 2199) return
    change(y, m)
    setOpen(false)
  }
  return (
    <div className="month-picker">
      <button
        className="icon-btn"
        aria-label="Mês anterior"
        disabled={disabled || (month === 1 && year <= 1900)}
        onClick={() => choose(year, month - 1)}
      >
        <ChevronLeft />
      </button>
      <button
        className="month-label"
        disabled={disabled}
        onClick={() => {
          setYearChoice(year)
          setOpen(true)
        }}
      >
        <CalendarDays />
        {months[month - 1]} {year}
      </button>
      <button
        className="icon-btn"
        aria-label="Próximo mês"
        disabled={disabled || (month === 12 && year >= 2199)}
        onClick={() => choose(year, month + 1)}
      >
        <ChevronRight />
      </button>
      {open && (
        <Modal title="Escolha o período" onClose={() => setOpen(false)}>
          <div className="year-choice">
            <button
              className="icon-btn"
              aria-label="Ano anterior"
              disabled={yearChoice <= 1900}
              onClick={() => setYearChoice(yearChoice - 1)}
            >
              <ChevronLeft />
            </button>
            <strong>{yearChoice}</strong>
            <button
              className="icon-btn"
              aria-label="Próximo ano"
              disabled={yearChoice >= 2199}
              onClick={() => setYearChoice(yearChoice + 1)}
            >
              <ChevronRight />
            </button>
          </div>
          <div className="month-options">
            {months.map((m, i) => (
              <button
                className={'btn ' + (year === yearChoice && month === i + 1 ? 'primary' : '')}
                key={m}
                onClick={() => choose(yearChoice, i + 1)}
              >
                {m}
              </button>
            ))}
          </div>
          <div className="modal-footer">
            <button
              className="btn"
              onClick={() => choose(Number(today.slice(0, 4)), Number(today.slice(5, 7)))}
            >
              Mês atual
            </button>
          </div>
        </Modal>
      )}
    </div>
  )
}
