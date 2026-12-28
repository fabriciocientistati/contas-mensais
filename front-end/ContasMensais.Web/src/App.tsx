import { useState, useEffect, useCallback, useRef } from 'react'
import {
  ArrowLeftRight,
  Bell,
  ChartPie,
  ChevronDown,
  CreditCard,
  LayoutDashboard,
  LogOut,
  Menu,
  Plus,
  Settings,
  Wallet,
  WifiOff,
  FlaskConical,
  House,
  UserRound,
  Check,
  UsersRound,
} from 'lucide-react'
import {
  type Profile,
  type Space,
  type Entry,
  type Summary,
  type Budget,
  errorMessage,
  isoToday,
  ym,
} from './finance'
import api, { switchContext, resetView } from './services/api'
import { Loading, Modal, MonthPicker, Toasts } from './ui'
import ErrorBoundary from './components/ErrorBoundary'
import { notify } from './utils/notify'
import { Brand } from './components/Brand'
import Login from './components/Login'
import { Center } from './notifications/Center'
import { useInbox, needsAttention } from './notifications/inbox'
import { disablePushDevice } from './notifications/push-device'
import Dashboard from './components/Dashboard'
import ListaContas from './components/ListaContas'
import FormularioNovaConta from './components/FormularioNovaConta'
import Accounts, { AccountDialog } from './components/Accounts'
import GerenciadorUsuarios from './components/GerenciadorUsuarios'
import Planning from './planning/Planning'
import Cards from './planning/Cards'
const demo = import.meta.env.VITE_DEMO === 'true' && location.hostname === '127.0.0.1'
const lockKey = 'cm:locked'
const eventKey = 'cm:session'
const nav = [
  ['Visão geral', LayoutDashboard, 'Resumo das suas finanças'],
  ['Lançamentos', ArrowLeftRight, 'Receitas e despesas do período'],
  ['Planejamento', ChartPie, 'Orçamentos, metas e lembretes'],
  ['Contas financeiras', Wallet, 'Bancos, carteiras e reservas'],
  ['Cartões', CreditCard, 'Compras, limites e faturas'],
  ['Configurações', Settings, 'Perfil, segurança e privacidade'],
] as const
type Dialog = 'menu' | 'spaces' | 'wallet' | 'demo' | { entry?: Entry; quick?: boolean }
type Data = { owner: string; summary: Summary; budgets: Budget[]; period: string }
type WorkspaceProps = {
  profile: Profile
  setProfile: (p: Profile) => void
  end: () => void
  logout: () => void
  offline: boolean
}

function Workspace({ profile, setProfile, end, logout, offline }: WorkspaceProps) {
  const [spaces, setSpaces] = useState<Space[]>([])
  const [owner, setOwner] = useState(profile.id)
  const space = spaces.find((s) => s.ownerId === owner)
  const [centerOpen, setCenterOpen] = useState(false)
  const [targetCard, setTargetCard] = useState<string>()
  const [startFamily, setStartFamily] = useState(false)
  const [startNotices, setStartNotices] = useState(false)
  const [settingsKey, setSettingsKey] = useState(0)
  const firstLoad = useRef(demo)
  const [page, setPage] = useState(0)
  const [category, setCategory] = useState<string>()
  const [dialog, setDialog] = useState<Dialog>()
  const [data, setData] = useState<Data>()
  const [error, setError] = useState('')
  const [revision, setRevision] = useState(0)
  const refresh = useCallback(() => setRevision((r) => r + 1), [])
  const today = isoToday(profile.timeZone)
  const [[year, month], choose] = useState([Number(today.slice(0, 4)), Number(today.slice(5, 7))])
  const period = ym(year, month)
  const readOnly = offline || (owner !== profile.id && (!space || space.role === 'leitor'))
  const current = data?.period === period && data.owner === owner ? data : undefined
  const reloadProfile = useCallback(() => {
    api
      .get<Profile>('/auth/me')
      .then(({ data: p }) => {
        if (p.id !== profile.id || p.csrfToken !== profile.csrfToken) return resetView('changed')
        setProfile(p)
        refresh()
      })
      .catch(() => {})
  }, [profile.id, profile.csrfToken, setProfile, refresh])
  const refreshSpaces = useCallback(() => {
    api
      .get<Space[]>('/espacos')
      .then((r) => {
        if (!r.data.some((s) => s.ownerId === owner)) return resetView('revoked')
        setSpaces(r.data)
        if (firstLoad.current) {
          firstLoad.current = false
          const house = r.data.find((s) => s.isHousehold)
          if (house) {
            switchContext(profile, house.ownerId)
            setOwner(house.ownerId)
          }
        }
      })
      .catch((e) => {
        if (e.code !== 'ERR_CANCELED') notify(errorMessage(e), 'error')
      })
  }, [owner, profile])
  const digests = useInbox(spaces, owner, offline, revision, refresh, refreshSpaces)
  const digest = digests[owner]
  const unread = spaces.reduce((total, s) => total + (digests[s.ownerId]?.unread ?? 0), 0)
  const personal = profile.id === owner
  const spaceTitle = personal ? 'Meu espaço' : (space?.nome ?? 'Compartilhado')
  const SpaceIcon = personal ? UserRound : space?.isHousehold ? House : UsersRound
  const elsewhere = spaces.some((s) => s.ownerId !== owner && needsAttention(digests[s.ownerId]))
  const openAgenda = () => {
    if (offline) notify('Conecte-se para consultar as notificações.', 'error')
    else setCenterOpen(true)
  }
  useEffect(() => {
    if (offline) return
    refreshSpaces()
    function visible() {
      if (!document.hidden) {
        reloadProfile()
        refreshSpaces()
      }
    }
    document.addEventListener('visibilitychange', visible)
    window.addEventListener('pageshow', visible)
    const timer = setInterval(visible, 300000)
    return () => {
      document.removeEventListener('visibilitychange', visible)
      window.removeEventListener('pageshow', visible)
      clearInterval(timer)
    }
  }, [offline, refreshSpaces, reloadProfile])
  useEffect(() => {
    if (offline) return
    let active = true
    const params = { ano: year, mes: month }
    Promise.all([
      api.get<Summary>('/financeiro/resumo', { params }),
      api.get<Budget[]>('/orcamentos', { params }),
    ])
      .then(([s, b]) => {
        if (active) {
          setData({ owner, summary: s.data, budgets: b.data, period })
          setError('')
        }
      })
      .catch((e) => {
        if (active && e.code !== 'ERR_CANCELED') setError(errorMessage(e))
      })
    return () => {
      active = false
    }
  }, [period, year, month, owner, revision, offline])
  function go(n: number, cat?: string) {
    setStartFamily(false)
    setStartNotices(false)
    setTargetCard(undefined)
    setCenterOpen(false)
    setCategory(cat)
    setPage(n)
    setDialog(undefined)
    window.scrollTo(0, 0)
  }
  function change(y: number, m: number) {
    if (offline) return
    choose([y, m])
    setError('')
  }
  function switchSpace(next: string) {
    if (offline) return
    if (next === owner) return go(0)
    if (!spaces.some((s) => s.ownerId === next)) {
      refreshSpaces()
      notify('Atualizando os espaços. Tente de novo em instantes.')
      return
    }
    switchContext(profile, next)
    setData(undefined)
    setOwner(next)
    setError('')
    go(0)
  }
  function inspect(entry: Entry, quick = false) {
    if (offline) {
      notify('Conecte-se para abrir os detalhes completos.', 'error')
      return
    }
    if (quick && entry.cardId) {
      viewInvoice(entry.cardId, entry.dueDate)
      return
    }
    setDialog({ entry, quick })
  }
  function viewInvoice(cardId: string, dueDate: string) {
    change(+dueDate.slice(0, 4), +dueDate.slice(5, 7))
    go(4)
    setTargetCard(cardId)
  }
  const create = () => setDialog({})
  const wallet = () => setDialog('wallet')
  const goOnline = (n: number, cat?: string) => {
    if (offline) notify('Conecte-se para abrir esta seção.', 'error')
    else go(n, cat)
  }
  const close = () => setDialog(undefined)
  const config = (
    <GerenciadorUsuarios
      key={owner + (startFamily ? 'family' + settingsKey : startNotices ? 'notices' : 'settings')}
      startFamily={startFamily}
      startNotices={startNotices}
      finance={current && { summary: current.summary, year, month, refresh, readOnly }}
      spaces={spaces}
      currentOwner={owner}
      openSpace={switchSpace}
      profile={profile}
      year={year}
      month={month}
      end={end}
      reloadProfile={reloadProfile}
      refreshSpaces={refreshSpaces}
      offline={offline}
    />
  )
  const name = demo ? profile.nome || 'Visitante' : profile.nome || profile.email.split('@')[0]
  const sidebar = (
    <>
      <nav className="navigation" aria-label="Menu principal">
        {nav.map(([title, Icon], i) => (
          <button
            key={title}
            aria-current={page === i ? 'page' : undefined}
            title={title}
            aria-label={title}
            disabled={offline && i !== 0 && page !== i}
            onClick={() => go(i)}
          >
            <Icon />
            <span>{title}</span>
          </button>
        ))}
      </nav>
      <div className="sidebar-foot">
        {demo && (
          <button className="demo-link" onClick={() => setDialog('demo')} title="Demonstração local">
            <FlaskConical />
            <span>Prévia local</span>
            <ChevronDown />
          </button>
        )}
        <div className="profile">
          <span className="avatar">
            {name
              .split(' ')
              .slice(0, 2)
              .map((n) => n[0])
              .join('')
              .toUpperCase()}
          </span>
          <span>
            <b>{name}</b>
            <small>{profile.podeGerenciarUsuarios ? 'Administrador' : 'Conta pessoal'}</small>
          </span>
          <button className="icon-btn" title="Sair" aria-label="Sair" onClick={logout}>
            <LogOut />
          </button>
        </div>
      </div>
    </>
  )
  const props = current && { summary: current.summary, year, month, refresh, readOnly }
  return (
    <div className="workspace">
      <a href="#conteudo" className="skip">
        Pular para o conteúdo
      </a>
      <aside className="sidebar">
        <Brand />
        {sidebar}
      </aside>
      <main id="conteudo" className="content">
        <div className="wrap">
          <header className="top">
            <button className="mobile-btn icon-btn" onClick={() => setDialog('menu')} aria-label="Abrir menu">
              <Menu />
            </button>
            <div className="page-title">
              <h1>{nav[page][0]}</h1>
              <button
                className="current-space"
                aria-label={'Trocar espaço financeiro · ' + spaceTitle}
                aria-haspopup="dialog"
                onClick={() => {
                  refreshSpaces()
                  setDialog('spaces')
                }}
                disabled={offline}
              >
                <SpaceIcon />
                <span>{spaceTitle}</span>
                {space?.role === 'leitor' && <small>Leitura</small>}
                <ChevronDown />
                {elsewhere && <i title="Há avisos em outro espaço" />}
              </button>
            </div>
            {page !== 5 && (
              <MonthPicker
                year={year}
                month={month}
                change={change}
                today={current?.summary.today ?? today}
                disabled={offline}
              />
            )}
            <button
              className="icon-btn bell"
              disabled={!current || offline}
              onClick={openAgenda}
              aria-label={
                'Notificações de ' +
                spaceTitle +
                ' · ' +
                unread +
                (unread === 1 ? ' atividade não lida' : ' atividades não lidas') +
                ' no total'
              }
              title="Notificações e vencimentos"
            >
              <Bell />
              {unread ? (
                <b>{unread > 99 ? '99+' : unread}</b>
              ) : (
                (needsAttention(digest) || elsewhere || !!current?.summary.overdueCount) && <i />
              )}
            </button>
            {!readOnly && page < 4 && (
              <button
                className={'btn add' + (page < 2 ? ' primary' : '')}
                aria-label="Novo lançamento"
                onClick={create}
                disabled={!current}
              >
                <Plus />
                <span>Novo lançamento</span>
              </button>
            )}
          </header>
          {offline && (
            <p role="status" className="notice banner">
              <WifiOff />
              Sem conexão. Consulta dos últimos dados em memória, sem gravações nem fila de envio.
            </p>
          )}
          <ErrorBoundary key={owner + page}>
            {page === 5 ? (
              config
            ) : error ? (
              <div role="alert" className="panel empty">
                {error}
                <button className="btn" onClick={refresh}>
                  Tentar de novo
                </button>
              </div>
            ) : !props || !current ? (
              <Loading />
            ) : (
              <div key={owner}>
                {page === 0 && (
                  <Dashboard
                    {...props}
                    openAgenda={openAgenda}
                    offline={offline}
                    viewInvoice={viewInvoice}
                    budgets={current.budgets}
                    changeMonth={(m) => {
                      if (offline) notify('Conecte-se para mudar o mês.', 'error')
                      else change(year, m)
                    }}
                    viewList={(cat) => goOnline(1, cat)}
                    planning={() => goOnline(2)}
                    inspect={inspect}
                    newWallet={wallet}
                  />
                )}
                {page === 1 && (
                  <ListaContas
                    {...props}
                    key={period + (category ?? '')}
                    offline={offline}
                    initialCategory={category}
                    inspect={inspect}
                    create={create}
                  />
                )}
                {page === 2 && <Planning key={period} {...props} />}
                {page === 3 && <Accounts {...props} />}
                {page === 4 && (
                  <Cards key={period} {...props} targetCard={targetCard} viewInvoice={viewInvoice} />
                )}
              </div>
            )}
          </ErrorBoundary>
        </div>
      </main>
      <div className="mobile-nav">
        {[0, 1, 2, 4].map((i) => {
          const [name, Icon] = nav[i]
          return (
            <button
              key={i}
              aria-current={page === i ? 'page' : undefined}
              onClick={() => go(i)}
              disabled={offline && i !== 0}
            >
              <Icon />
              <span>{name}</span>
            </button>
          )
        })}
        <button onClick={() => setDialog('menu')}>
          <Menu />
          <span>Mais</span>
        </button>
      </div>
      {dialog === 'menu' && (
        <Modal title="Menu" onClose={close}>
          <div className="mobile-menu">{sidebar}</div>
        </Modal>
      )}
      {dialog === 'demo' && (
        <Modal
          title="Demonstração local"
          subtitle="Administrador e Marina dividem o espaço da casa. Visitante tem acesso apenas ao próprio espaço. Use dados fictícios."
          onClose={close}
        >
          <div className="actions">
            <a href="/_local/titular" className="btn primary">
              Administrador
            </a>
            <a href="/_local/parceira" className="btn">
              Marina
            </a>
            <a href="/_local/visitante" className="btn">
              Visitante
            </a>
          </div>
        </Modal>
      )}
      {dialog === 'spaces' && (
        <Modal
          title="Espaços financeiros"
          onClose={close}
          subtitle="Escolha quais contas você quer acompanhar."
        >
          <div className="space-list">
            {spaces.map((s) => {
              const mine = s.ownerId === profile.id
              const Icon = mine ? UserRound : s.isHousehold ? House : UsersRound
              const counters = digests[s.ownerId]
              const active = s.ownerId === owner
              return (
                <button
                  key={s.ownerId}
                  onClick={() => {
                    if (active) close()
                    else {
                      switchSpace(s.ownerId)
                      if (centerOpen) setCenterOpen(true)
                    }
                  }}
                  disabled={offline}
                  aria-pressed={active}
                >
                  <span className="space-icon">
                    <Icon />
                  </span>
                  <span>
                    <strong>{mine ? 'Meu espaço' : s.nome}</strong>
                    <small>
                      {mine
                        ? 'Pessoal'
                        : s.role === 'leitor'
                          ? 'Somente leitura'
                          : s.role === 'editor'
                            ? 'Edição compartilhada'
                            : 'Titular da casa'}
                    </small>
                  </span>
                  {counters?.unread ? (
                    <b className="count-pill">
                      {counters.unread} {counters.unread === 1 ? 'nova' : 'novas'}
                    </b>
                  ) : (
                    needsAttention(counters) && <span className="tag amber">Prazos</span>
                  )}
                  {active && <Check />}
                </button>
              )
            })}
            <button
              className="link"
              disabled={offline}
              onClick={() => {
                go(5)
                setSettingsKey((v) => v + 1)
                setStartFamily(true)
              }}
            >
              <UsersRound />
              {spaces.some((s) => s.isHousehold)
                ? 'Gerenciar compartilhamento'
                : 'Criar ou entrar em uma casa'}
            </button>
          </div>
        </Modal>
      )}
      {props && centerOpen && (
        <Center
          key={owner}
          {...props}
          name={spaceTitle}
          chooseSpace={
            spaces.length > 1
              ? () => {
                  refreshSpaces()
                  setDialog('spaces')
                }
              : undefined
          }
          otherUnread={Math.max(0, unread - (digest?.unread ?? 0))}
          household={!!space?.isHousehold}
          stamp={digest?.stamp}
          revision={revision}
          offline={offline}
          zone={profile.timeZone}
          inspect={inspect}
          viewInvoice={viewInvoice}
          manageNotices={() => {
            go(5)
            setStartNotices(true)
          }}
          onClose={() => setCenterOpen(false)}
        />
      )}
      {props && dialog === 'wallet' && !readOnly && (
        <AccountDialog {...props} edit={{ type: 'carteiras' }} onClose={close} />
      )}
      {props && typeof dialog === 'object' && (
        <FormularioNovaConta
          {...props}
          {...dialog}
          household={!!space?.isHousehold}
          timeZone={profile.timeZone}
          onClose={close}
          cards={() => {
            const due = dialog.entry?.dueDate
            if (due) change(+due.slice(0, 4), +due.slice(5, 7))
            go(4)
            setTargetCard(dialog.entry?.cardId ?? undefined)
          }}
          newWallet={wallet}
        />
      )}
    </div>
  )
}
function signalChange() {
  localStorage.setItem(eventKey, crypto.randomUUID())
}
export default function App() {
  const [profile, setProfile] = useState<Profile | null>(null)
  const [ready, setReady] = useState(false)
  const [closing, setClosing] = useState(false)
  const [update, setUpdate] = useState<() => Promise<void>>()
  useEffect(() => {
    function ready(event: Event) {
      const install = (event as CustomEvent).detail
      setUpdate(() => () => install(true))
    }
    window.addEventListener('app:update', ready)
    return () => window.removeEventListener('app:update', ready)
  }, [])
  const [message, setMessage] = useState('')
  const [offline, setOffline] = useState(!navigator.onLine)
  function enter(p: Profile) {
    localStorage.removeItem(lockKey)
    switchContext(p)
    setProfile(p)
    setMessage('')
    signalChange()
  }
  const end = useCallback(() => {
    switchContext(null)
    setProfile(null)
    setMessage('Sessão encerrada.')
    signalChange()
  }, [])
  useEffect(() => {
    let active = true
    for (const storage of [sessionStorage, localStorage]) {
      for (const suffix of ['token', 'email', 'expires_at', 'unlocked'])
        storage.removeItem('contas_mensais_auth_' + suffix)
    }
    function reset(ev: Event) {
      setProfile(null)
      setReady(true)
      setMessage(
        (ev as CustomEvent).detail === 'expired'
          ? 'Sua sessão expirou. Entre novamente.'
          : 'O acesso mudou. Entre novamente.',
      )
    }
    function changed(ev: StorageEvent) {
      if (ev.key === eventKey || ev.key === lockKey) resetView('changed')
    }
    function network() {
      setOffline(!navigator.onLine)
    }
    window.addEventListener('session:reset', reset)
    window.addEventListener('storage', changed)
    window.addEventListener('online', network)
    window.addEventListener('offline', network)
    if (localStorage.getItem(lockKey) && !demo) setReady(true)
    else
      api
        .get<Profile>('/auth/me')
        .then(({ data }) => {
          if (active) {
            switchContext(data)
            setProfile(data)
            if (demo) signalChange()
          }
        })
        .catch((e) => {
          if (active && e.response?.status !== 401) setMessage(errorMessage(e))
        })
        .finally(() => {
          if (active) setReady(true)
        })
    return () => {
      active = false
      window.removeEventListener('session:reset', reset)
      window.removeEventListener('storage', changed)
      window.removeEventListener('online', network)
      window.removeEventListener('offline', network)
    }
  }, [])
  useEffect(() => {
    if (!profile) return
    const timer = setTimeout(
      () => resetView('expired'),
      Math.max(0, Date.parse(profile.expiresAt) - Date.now()),
    )
    return () => clearTimeout(timer)
  }, [profile])
  async function logout() {
    setClosing(true)
    localStorage.setItem(lockKey, '1')
    setProfile(null)
    signalChange()
    try {
      await disablePushDevice().catch(() => {})
      await api.post('/auth/logout', {}, { timeout: 4000 })
      setMessage('Sessão encerrada.')
      localStorage.removeItem(lockKey)
    } catch {
      setMessage(
        'Acesso bloqueado neste aparelho. Entre novamente para encerrar todas as sessões em Configurações.',
      )
    } finally {
      switchContext(null)
      setClosing(false)
    }
  }
  return (
    <>
      <Toasts />
      {update && (
        <div className="toast" role="status">
          Uma nova versão está disponível.
          <button className="btn small" onClick={update}>
            Atualizar
          </button>
          <button onClick={() => setUpdate(undefined)}>Depois</button>
        </div>
      )}
      {closing ? (
        <Loading label="Encerrando sessão…" />
      ) : !ready ? (
        <Loading label="Abrindo seu espaço…" />
      ) : profile ? (
        <Workspace
          key={profile.id}
          profile={profile}
          setProfile={setProfile}
          offline={offline}
          end={end}
          logout={logout}
        />
      ) : (
        <Login localDemo={demo} start={enter} message={message} />
      )}
    </>
  )
}
