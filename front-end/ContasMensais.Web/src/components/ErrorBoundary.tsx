import { Component, type ReactNode } from 'react'

export default class ErrorBoundary extends Component<
  { children: ReactNode; root?: boolean },
  { failed: boolean }
> {
  state = { failed: false }

  static getDerivedStateFromError() {
    return { failed: true }
  }

  render() {
    if (!this.state.failed) return this.props.children

    return (
      <section
        className={'panel empty error-recovery' + (this.props.root ? ' error-recovery-root' : '')}
        role="alert"
      >
        <h2>Algo deu errado</h2>
        <p className="muted">Recarregue para tentar abrir esta tela novamente.</p>
        <button
          className="btn primary"
          onClick={() => {
            if (this.props.root) window.location.reload()
            else this.setState({ failed: false })
          }}
        >
          Recarregar
        </button>
      </section>
    )
  }
}
