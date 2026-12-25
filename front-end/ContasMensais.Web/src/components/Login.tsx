import { useState, type FormEvent } from 'react'
import { ArrowRight, Eye, EyeOff, LockKeyhole, ShieldCheck } from 'lucide-react'
import api from '../services/api'
import { errorMessage, type Profile } from '../finance'
import { Brand } from './Brand'

type Mode = 'login' | 'invite' | 'recover'
const info = {
  login: ['Entrar na sua conta', 'Use seu e-mail e senha para acessar seu espaço.', 'Entrar'],
  invite: ['Aceitar convite', 'Informe o código que você recebeu e escolha uma senha.', 'Ativar meu acesso'],
  recover: [
    'Recuperar acesso',
    'Use o código de recuperação que você guardou nas configurações.',
    'Alterar senha',
  ],
}
export default function Login({
  start,
  message,
  localDemo,
}: {
  start: (u: Profile) => void
  message: string
  localDemo: boolean
}) {
  const [mode, setMode] = useState<Mode>('login')
  const [error, setError] = useState('')
  const [show, setShow] = useState(false)
  const [busy, setBusy] = useState(false)
  const [title, subtitle, label] = info[mode]
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const data = Object.fromEntries(new FormData(event.currentTarget))
    setBusy(true)
    setError('')
    try {
      if (mode === 'invite') await api.post('/auth/aceitar-convite', data)
      if (mode === 'recover') await api.post('/auth/recuperar', { ...data, newPassword: data.password })
      start((await api.post<Profile>('/auth/login', { email: data.email, password: data.password })).data)
    } catch (e) {
      setError(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }
  function go(next: Mode) {
    setMode(next)
    setShow(false)
    setError('')
  }
  return (
    <main className="auth-screen">
      <section className="auth-side">
        <Brand />
        <div className="welcome">
          <span className="eyebrow">Finanças pessoais</span>
          <h1>
            Seu mês,
            <br />
            em perspectiva.
          </h1>
          <p>Acompanhe o que já entrou, o que falta pagar e quanto vai sobrar.</p>
        </div>
        <span className="auth-foot">
          <ShieldCheck /> Compartilhamento somente por convite
        </span>
      </section>
      <section className="auth-content">
        <div className="auth-box">
          <div className="mobile-brand">
            <Brand />
          </div>
          <h1>{title}</h1>
          <p className="muted">{subtitle}</p>
          {message && <p className="notice">{message}</p>}
          <form key={mode} onSubmit={submit}>
            {mode === 'invite' && (
              <label className="field">
                Seu nome
                <input name="nome" required autoComplete="name" />
              </label>
            )}
            <label className="field">
              E-mail
              <input name="email" type="email" autoComplete="username" required placeholder="seu@email.com" />
            </label>
            {mode !== 'login' && (
              <label className="field">
                Código de {mode === 'invite' ? 'convite' : 'recuperação'}
                <input name="codigo" required autoComplete="one-time-code" />
              </label>
            )}
            <label className="field">
              {mode === 'login' ? 'Senha' : 'Nova senha'}
              <span className="input-action">
                <input
                  name="password"
                  type={show ? 'text' : 'password'}
                  minLength={mode === 'login' ? 1 : 12}
                  maxLength={128}
                  required
                  autoComplete={mode === 'login' ? 'current-password' : 'new-password'}
                  placeholder={mode === 'login' ? 'Digite sua senha' : 'Pelo menos 12 caracteres'}
                />
                <button
                  type="button"
                  className="icon-btn"
                  aria-label={show ? 'Ocultar senha' : 'Mostrar senha'}
                  onClick={() => setShow(!show)}
                >
                  {show ? <EyeOff /> : <Eye />}
                </button>
              </span>
            </label>
            {error && (
              <p role="alert" className="error-text">
                {error}
              </p>
            )}
            <button className="btn primary" disabled={busy}>
              {busy ? 'Aguarde…' : label}
              <ArrowRight />
            </button>
          </form>
          <div className="auth-links">
            {mode === 'login' ? (
              <>
                <button onClick={() => go('recover')}>Esqueci a senha</button>
                <button onClick={() => go('invite')}>Tenho um convite</button>
              </>
            ) : (
              <button onClick={() => go('login')}>Voltar para a entrada</button>
            )}
          </div>
          {localDemo && (
            <div className="demo-login">
              <span>
                <LockKeyhole /> Prévia local com dados fictícios
              </span>
              <a className="btn" href="/_local/titular">
                Entrar na demonstração
              </a>
            </div>
          )}
        </div>
      </section>
    </main>
  )
}
