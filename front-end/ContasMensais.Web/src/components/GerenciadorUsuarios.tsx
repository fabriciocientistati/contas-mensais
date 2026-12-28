import AppearanceSettings from './AppearanceSettings'
import { useEffect, useState, type FormEvent } from 'react'
import {
  Archive,
  ArrowUpRight,
  Copy,
  Eye,
  EyeOff,
  Globe2,
  House,
  KeyRound,
  LockKeyhole,
  LogOut,
  Plus,
  RefreshCw,
  ShieldCheck,
  UserRound,
  UserRoundPlus,
  UsersRound,
  Trash2,
} from 'lucide-react'
import api from '../services/api'
import { dateLabel, errorMessage, ym, type Profile, type Space, type ViewProps } from '../finance'
import { Categories } from './Accounts'
import NoticeSettings from '../notifications/NoticeSettings'
import { Loading, Modal } from '../ui'
import { notify } from '../utils/notify'
import './users.css'

type Props = {
  profile: Profile
  year: number
  month: number
  end: () => void
  reloadProfile: () => void
  refreshSpaces: () => void
  spaces: Space[]
  currentOwner: string
  openSpace: (ownerId: string) => void
  startFamily?: boolean
  startNotices?: boolean
  finance?: ViewProps
  offline: boolean
}
type Member = {
  id: string
  email: string
  role: 'leitor' | 'editor'
  aceito: boolean
  expiresAt: string | null
}
type User = { id: string; nome: string; email: string; ativo: boolean; exclusaoSolicitada: boolean }
type ArchiveData = {
  contas: {
    id: string
    nome: string
    valorParcela: number
    quantidadeParcelas: number
    dataVencimento: string
    paga: boolean
  }[]
  receitas: { id: string; valorTotal: number; atualizadoEm: string }[]
}
type Panel = 'account' | 'family' | 'notices' | 'appearance' | 'categories' | 'users' | 'history' | 'privacy'
type Action =
  | { kind: 'zone' | 'password' | 'recover' | 'logout' | 'delete' | 'create' | 'accept' | 'invite' }
  | { kind: 'share'; space: Space }
  | { kind: 'revoke'; member: Member; space: Space }
  | { kind: 'access'; user: User }
type Secret = { codigo: string; expiresAt?: string }
const titles = {
  zone: 'Alterar fuso horário',
  password: 'Alterar senha',
  recover: 'Gerar código de recuperação',
  logout: 'Sair de todos os dispositivos',
  delete: 'Solicitar exclusão da conta',
  create: 'Criar espaço da casa',
  share: 'Convidar para o espaço',
  accept: 'Aceitar convite de compartilhamento',
  invite: 'Convidar para o aplicativo',
  revoke: 'Revogar compartilhamento',
  access: 'Alterar acesso',
}
const labels = {
  zone: 'Salvar fuso',
  password: 'Alterar senha e sair',
  recover: 'Gerar código',
  logout: 'Encerrar sessões',
  delete: 'Confirmar solicitação',
  create: 'Criar espaço',
  share: 'Criar convite',
  accept: 'Aceitar convite',
  invite: 'Criar convite',
  revoke: 'Revogar',
}
const zones = [
  'America/Cuiaba',
  'America/Sao_Paulo',
  'America/Manaus',
  'America/Rio_Branco',
  'America/Noronha',
  'America/Belem',
  'America/Fortaleza',
  'America/Recife',
  'America/Bahia',
  'America/Campo_Grande',
  'America/Porto_Velho',
  'Europe/Lisbon',
  'Etc/UTC',
]
const real = new Intl.NumberFormat('pt-BR', { style: 'currency', currency: 'BRL' })

function localTime(instant: string, zone: string) {
  return new Intl.DateTimeFormat('pt-BR', {
    timeZone: zone,
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  }).format(new Date(instant))
}

function Records<T>({
  path,
  spaceId,
  children,
}: {
  path: string
  spaceId?: string
  children: (data: T) => React.ReactNode
}) {
  const [data, setData] = useState<T>()
  const [error, setError] = useState('')
  const [revision, setRevision] = useState(0)
  useEffect(() => {
    const controller = new AbortController()
    setError('')
    setData(undefined)
    api
      .get<T>(path, { params: spaceId ? { espacoId: spaceId } : undefined, signal: controller.signal })
      .then((result) => {
        if (!controller.signal.aborted) setData(result.data)
      })
      .catch((reason) => {
        if (!controller.signal.aborted) setError(errorMessage(reason))
      })
    return () => controller.abort()
  }, [path, spaceId, revision])
  if (error)
    return (
      <div className="u-row">
        <p className="error-text" role="alert">
          {error}
        </p>
        <button className="btn small" onClick={() => setRevision((r) => r + 1)}>
          Tentar novamente
        </button>
      </div>
    )
  return data === undefined ? <Loading /> : children(data)
}

function History({ year, month, profile }: Pick<Props, 'year' | 'month' | 'profile'>) {
  const [period, setPeriod] = useState(ym(year, month))
  const [y, m] = period.split('-')
  return (
    <section className="panel">
      <div className="panel-head">
        <h2>
          <Archive />
          Histórico anterior
        </h2>
        <label className="u-period">
          Período
          <input
            type="month"
            value={period}
            min="0001-01"
            max="9999-12"
            onChange={(event) => setPeriod(event.target.value)}
          />
        </label>
      </div>
      <div className="panel-body">
        <p className="muted">
          Consulta exclusiva do titular do histórico. Os valores antigos ficam separados dos saldos atuais. A
          receita mensal pode incluir valores transportados.
        </p>
        {period && (
          <Records<ArchiveData> key={period} path={'/legado?ano=' + y + '&mes=' + Number(m)}>
            {(archive) => (
              <>
                {archive.receitas.map((income) => (
                  <div className="u-row" key={income.id}>
                    <div>
                      <strong>Receita registrada no mês</strong>
                      <p className="muted">
                        Atualizada em {localTime(income.atualizadoEm, profile.timeZone)}
                      </p>
                    </div>
                    <strong>{real.format(income.valorTotal)}</strong>
                  </div>
                ))}
                {!!archive.contas.length && (
                  <div className="table-wrap" role="region" aria-label="Histórico de contas" tabIndex={0}>
                    <table>
                      <thead>
                        <tr>
                          <th>Descrição</th>
                          <th>Vencimento</th>
                          <th>Parcela</th>
                          <th>Qtd. registrada</th>
                          <th>Situação</th>
                        </tr>
                      </thead>
                      <tbody>
                        {archive.contas.map((item) => (
                          <tr key={item.id}>
                            <td>{item.nome}</td>
                            <td>{dateLabel(item.dataVencimento)}</td>
                            <td>{real.format(item.valorParcela)}</td>
                            <td>{item.quantidadeParcelas}</td>
                            <td>{item.paga ? 'Paga' : 'Em aberto'}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
                {!archive.receitas.length && !archive.contas.length && (
                  <div className="empty">Nenhum registro antigo neste mês.</div>
                )}
              </>
            )}
          </Records>
        )}
      </div>
    </section>
  )
}

function spaceName(space: Space) {
  return space.isHousehold ? space.nome : 'Meu espaço pessoal'
}

function Members({
  space,
  members,
  zone,
  act,
}: {
  space: Space
  members: Member[]
  zone: string
  act: (action: Action) => void
}) {
  const active = members.some((member) => member.aceito)
  return (
    <div className="u-members">
      {!active && (
        <p className="muted">
          <LockKeyhole aria-hidden /> Só você tem acesso a este espaço.
        </p>
      )}
      {members.map((member) => {
        const expired = !member.aceito && member.expiresAt && Date.parse(member.expiresAt) <= Date.now()
        return (
          <div className="u-row" key={member.id}>
            <div>
              <strong>{member.email}</strong>
              <p className="muted">
                {member.role === 'editor' ? 'Editor' : 'Leitor'} ·{' '}
                {member.aceito
                  ? 'Acesso ativo'
                  : expired
                    ? 'Convite expirado. Revogue para convidar de novo.'
                    : member.expiresAt && 'Convite válido até ' + localTime(member.expiresAt, zone)}
              </p>
            </div>
            <button className="btn small" onClick={() => act({ kind: 'revoke', member, space })}>
              Revogar {member.aceito ? 'acesso' : 'convite'}
            </button>
          </div>
        )
      })}
    </div>
  )
}

function FamilyPanel({
  profile,
  spaces,
  currentOwner,
  openSpace,
  refreshSpaces,
  revision,
  act,
}: Pick<Props, 'profile' | 'spaces' | 'currentOwner' | 'openSpace' | 'refreshSpaces'> & {
  revision: number
  act: (action: Action) => void
}) {
  const personal = spaces.find((space) => space.ownerId === profile.id)
  const home = spaces.find((space) => space.isHousehold && space.role === 'proprietario')
  const shared = spaces.filter((space) => space.role !== 'proprietario')
  const [refreshCount, setRefreshCount] = useState(0)
  const members = (space: Space) => (
    <Records<Member[]>
      key={space.ownerId + ':' + (revision + refreshCount)}
      path="/familia"
      spaceId={space.ownerId}
    >
      {(data) => <Members space={space} members={data} zone={profile.timeZone} act={act} />}
    </Records>
  )
  const enter = (space: Space) => (
    <button className="btn small" onClick={() => openSpace(space.ownerId)}>
      {currentOwner === space.ownerId ? 'Ver painel' : 'Abrir espaço'}
      <ArrowUpRight aria-hidden />
    </button>
  )
  const createButton = (
    <button className="btn primary" onClick={() => act({ kind: 'create' })}>
      <Plus />
      Criar espaço da casa
    </button>
  )
  return (
    <div className="stack u-family">
      <section className="panel">
        <div className="panel-head">
          <h2>
            <UsersRound aria-hidden />
            Compartilhamento familiar
          </h2>
          <div className="u-actions">
            <button
              className="icon-btn"
              title="Atualizar convites e acessos"
              aria-label="Atualizar convites e acessos"
              onClick={() => {
                refreshSpaces()
                setRefreshCount((value) => value + 1)
              }}
            >
              <RefreshCw />
            </button>
            <button className="btn small" onClick={() => act({ kind: 'accept' })}>
              <KeyRound aria-hidden />
              Aceitar convite
            </button>
          </div>
        </div>
        <div className="panel-body">
          {shared.map((space) => (
            <div className="u-row" key={space.ownerId}>
              <div className="u-space">
                <span className="u-space-icon">{space.isHousehold ? <House /> : <UserRound />}</span>
                <div>
                  <h3>{space.nome}</h3>
                  <p className="muted">
                    {space.isHousehold ? 'Casa compartilhada' : 'Espaço pessoal compartilhado'} ·{' '}
                    {space.role === 'editor' ? 'Você pode editar e pagar' : 'Somente leitura e exportação'}
                  </p>
                </div>
              </div>
              {enter(space)}
            </div>
          ))}
          {!personal ? (
            <p className="muted" role="status">
              Aguardando a lista de espaços…
            </p>
          ) : home ? (
            <>
              <div className="u-row">
                <div className="u-space">
                  <span className="u-space-icon">
                    <House />
                  </span>
                  <div>
                    <h3>{home.nome}</h3>
                    <p className="muted">Casa · Você é o titular</p>
                  </div>
                </div>
                <div className="u-actions">
                  {enter(home)}
                  <button className="btn small" onClick={() => act({ kind: 'share', space: home })}>
                    <UserRoundPlus />
                    Convidar para a casa
                  </button>
                </div>
              </div>
              {members(home)}
            </>
          ) : shared.some((space) => space.isHousehold) ? (
            <details className="u-registration">
              <summary>Criar uma casa separada</summary>
              <p className="muted">
                Você já tem acesso a uma casa. Para cuidar das mesmas contas, abra o espaço compartilhado
                acima. Se criar outra casa, ela terá lançamentos e convites próprios.
              </p>
              {createButton}
            </details>
          ) : (
            <div className="u-house-invite">
              <div className="u-space">
                <span className="u-space-icon">
                  <House />
                </span>
                <div>
                  <h3>Contas da casa em conjunto</h3>
                  <p className="muted">
                    Organizem as contas juntos, cada um com seu login. Seus lançamentos pessoais ficam
                    separados.
                  </p>
                </div>
              </div>
              {createButton}
            </div>
          )}
          <p className="u-tip muted">
            Quem tem permissão de edição pode registrar pagamentos. No sino, cada pessoa acompanha quem pagou
            e marca seus próprios avisos como lidos.
          </p>
          <details className="u-registration">
            <summary>A outra pessoa ainda não tem login?</summary>
            <p className="muted">
              {profile.podeGerenciarUsuarios
                ? 'Gere o convite de cadastro abaixo.'
                : 'Peça um convite de cadastro ao administrador do aplicativo.'}{' '}
              A pessoa deve usar o código em “Tenho um convite” na tela de entrada. Depois, convide-a para a
              casa com o mesmo e-mail. São dois códigos diferentes.
            </p>
            {profile.podeGerenciarUsuarios && (
              <button className="btn small" onClick={() => act({ kind: 'invite' })}>
                <UserRoundPlus />
                Criar convite de cadastro
              </button>
            )}
          </details>
        </div>
      </section>
      {personal && (
        <section className="panel">
          <div className="panel-head">
            <h2>
              <UserRound aria-hidden />
              Meu espaço pessoal
            </h2>
          </div>
          <div className="panel-body">
            {members(personal)}
            <details className="u-registration">
              <summary>Compartilhar também minhas finanças pessoais</summary>
              <p className="muted">
                Este convite dá acesso aos lançamentos e relatórios pessoais. Para dividir só as contas da
                casa, use o convite da casa.
              </p>
              <button className="btn small" onClick={() => act({ kind: 'share', space: personal })}>
                Convidar para o espaço pessoal
              </button>
            </details>
          </div>
        </section>
      )}
    </div>
  )
}

function Code({
  secret,
  action,
  zone,
  close,
}: {
  secret: Secret
  action: Action
  zone: string
  close: () => void
}) {
  const [visible, setVisible] = useState(false)
  const [message, setMessage] = useState('')
  async function copy() {
    try {
      await navigator.clipboard.writeText(secret.codigo)
      setMessage('Código copiado. Evite deixá-lo na área de transferência de um dispositivo compartilhado.')
    } catch {
      setMessage('Cópia indisponível. Revele o código para copiá-lo manualmente.')
    }
  }
  return (
    <Modal
      title={
        action.kind === 'recover'
          ? 'Código de recuperação'
          : action.kind === 'share'
            ? 'Convite de compartilhamento'
            : 'Convite de cadastro'
      }
      onClose={close}
    >
      {action.kind === 'recover' ? (
        <p className="muted">
          Guarde este código de uso único em local seguro. Use-o com seu e-mail em “Esqueci a senha”. Nunca o
          compartilhe.
        </p>
      ) : (
        <div className="u-fields">
          <p>
            {action.kind === 'share' ? (
              <>
                Para acessar <strong>{spaceName(action.space)}</strong>, a pessoa deve entrar com o e-mail
                convidado e usar este código em{' '}
                <strong>Configurações → Compartilhamento → Aceitar convite</strong>.
              </>
            ) : (
              <>
                A pessoa deve usar este código em <strong>Tenho um convite</strong> na tela de entrada. Para
                acessar a casa, ela precisará de um convite de compartilhamento separado.
              </>
            )}
          </p>
          <p className="muted">Entregue o código em particular. Não há envio automático por e-mail.</p>
        </div>
      )}
      {secret.expiresAt && <p>Válido até {localTime(secret.expiresAt, zone)}.</p>}
      <p>Depois que fechar esta janela, não será possível consultar este código.</p>
      <div className="u-code" aria-live="polite">
        {visible ? secret.codigo : 'Código oculto'}
      </div>
      <div className="u-actions">
        <button className="btn small" onClick={() => setVisible(!visible)}>
          {visible ? <EyeOff /> : <Eye />}
          {visible ? 'Ocultar' : 'Revelar'}
        </button>
        <button className="btn small" onClick={copy}>
          <Copy />
          Copiar código
        </button>
      </div>
      <p className="muted" role="status">
        {message}
      </p>
      <div className="modal-footer">
        <button className="btn primary" onClick={close}>
          Concluir
        </button>
      </div>
    </Modal>
  )
}

function SettingsForm({
  profile,
  action,
  close,
  success,
}: {
  profile: Profile
  action: Action
  close: () => void
  success: (secret?: Secret) => void
}) {
  const [error, setError] = useState('')
  const [pending, setPending] = useState(false)
  const kind = action.kind
  const dangerous = kind === 'delete' || kind === 'revoke' || (action.kind === 'access' && action.user.ativo)
  const label =
    action.kind === 'access'
      ? action.user.ativo
        ? 'Suspender acesso'
        : 'Reativar acesso'
      : labels[action.kind]
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending) return
    const form = new FormData(event.currentTarget)
    const value = (name: string) => String(form.get(name) ?? '')
    setError('')
    setPending(true)
    try {
      let secret: Secret | undefined
      switch (action.kind) {
        case 'zone':
          await api.put('/auth/fuso', { timeZone: value('timeZone').trim() })
          break
        case 'password':
          if (value('newPassword') !== value('repeat')) {
            setError('As novas senhas não coincidem.')
            return
          }
          await api.post('/auth/senha', { password: value('password'), newPassword: value('newPassword') })
          break
        case 'recover':
          secret = (await api.post<Secret>('/auth/codigo-recuperacao', { password: value('password') })).data
          break
        case 'logout':
          await api.post('/auth/logout-all')
          break
        case 'delete':
          await api.post('/auth/exclusao', { password: value('password') })
          break
        case 'invite':
          secret = (await api.post<Secret>('/usuarios/convites', { email: value('email').trim() })).data
          break
        case 'create':
          await api.post('/espacos', { nome: value('nome').trim() })
          break
        case 'share':
          secret = (
            await api.post<Secret>('/familia', {
              email: value('email').trim(),
              role: value('role'),
              espacoId: action.space.ownerId,
            })
          ).data
          break
        case 'accept':
          await api.post('/familia/aceitar', { codigo: value('codigo').trim() })
          break
        case 'revoke':
          await api.delete('/familia/' + action.member.id)
          break
        case 'access':
          await api.put('/usuarios/' + action.user.id + '/acesso', { ativo: !action.user.ativo })
          break
      }
      success(secret)
    } catch (reason) {
      setError(errorMessage(reason))
    } finally {
      setPending(false)
    }
  }
  return (
    <Modal title={titles[kind]} onClose={() => !pending && close()}>
      <form onSubmit={submit}>
        <div className="u-fields">
          {kind === 'zone' && (
            <label className="field">
              Fuso horário do meu espaço
              <input list="u-zones" name="timeZone" required maxLength={80} defaultValue={profile.timeZone} />
              <datalist id="u-zones">
                {zones.map((zone) => (
                  <option key={zone} value={zone} />
                ))}
              </datalist>
              <span className="muted">Escolha ou digite um identificador IANA, como America/Cuiaba.</span>
            </label>
          )}
          {kind === 'recover' && <p>O novo código substituirá imediatamente o anterior.</p>}
          {kind === 'password' && (
            <p>Ao alterar a senha, todas as sessões e o código de recuperação serão invalidados.</p>
          )}
          {kind === 'logout' && (
            <p>Você precisará entrar novamente em todos os dispositivos, inclusive neste.</p>
          )}
          {kind === 'delete' && (
            <>
              <p>
                A conta será desativada, as sessões serão encerradas e os compartilhamentos serão removidos. A
                solicitação ficará pendente de análise. Os dados permanecem armazenados até a conclusão da
                exclusão.
              </p>
              <label className="u-checkbox">
                <input type="checkbox" required />
                Entendo que perderei o acesso imediatamente.
              </label>
            </>
          )}
          {(kind === 'recover' || kind === 'password' || kind === 'delete') && (
            <label className="field">
              Senha atual
              <input
                type="password"
                name="password"
                autoComplete="current-password"
                required
                maxLength={1024}
              />
            </label>
          )}
          {kind === 'password' && (
            <>
              <label className="field">
                Nova senha
                <input
                  type="password"
                  name="newPassword"
                  autoComplete="new-password"
                  required
                  minLength={12}
                  maxLength={128}
                  placeholder="12 a 128 caracteres"
                />
              </label>
              <label className="field">
                Confirmar nova senha
                <input
                  type="password"
                  name="repeat"
                  autoComplete="new-password"
                  required
                  minLength={12}
                  maxLength={128}
                />
              </label>
            </>
          )}
          {kind === 'accept' && (
            <>
              <p>
                Use o código de uma pessoa conhecida, destinado a <strong>{profile.email}</strong>. Ao
                aceitar, você acessa o espaço compartilhado e mantém suas finanças pessoais separadas.
              </p>
              <label className="field">
                Código de compartilhamento
                <input
                  name="codigo"
                  autoComplete="one-time-code"
                  autoCapitalize="none"
                  spellCheck={false}
                  required
                />
              </label>
            </>
          )}
          {kind === 'create' && (
            <>
              <p>
                A casa começa sem lançamentos e só você tem acesso. Convide outra pessoa depois de criar o
                espaço. Cada titular pode criar uma casa.
              </p>
              <label className="field">
                Nome da casa
                <input name="nome" defaultValue="Nossa casa" maxLength={60} required pattern=".*\S.*" />
              </label>
            </>
          )}
          {kind === 'invite' && (
            <p>
              A pessoa usará “Tenho um convite” na tela de entrada para criar um acesso independente. Um novo
              convite substitui o anterior para o mesmo e-mail.
            </p>
          )}
          {action.kind === 'share' && (
            <p className="u-message">
              <strong>{spaceName(action.space)}</strong>
              <br />
              {action.space.isHousehold
                ? 'A pessoa verá os dados da casa, inclusive o histórico de atividades. Seu espaço pessoal continua separado.'
                : 'A pessoa terá acesso a todos os seus dados financeiros pessoais, incluindo o histórico de atividades.'}
            </p>
          )}
          {(kind === 'invite' || kind === 'share') && (
            <label className="field">
              E-mail da pessoa convidada
              <input name="email" type="email" maxLength={254} required autoComplete="off" />
            </label>
          )}
          {action.kind === 'share' && (
            <>
              <fieldset className="u-permissions">
                <legend>Permissão</legend>
                <label>
                  <input type="radio" name="role" value="leitor" defaultChecked />
                  <span>
                    <strong>Leitor</strong>
                    Pode consultar e exportar os dados.
                  </span>
                </label>
                <label>
                  <input type="radio" name="role" value="editor" />
                  <span>
                    <strong>Editor</strong>
                    Também pode alterar lançamentos, registrar pagamentos e estornar.
                  </span>
                </label>
              </fieldset>
              <p className="muted">
                Use o mesmo e-mail do cadastro no aplicativo. O convite de compartilhamento vale por 48 horas.
              </p>
              {!action.space.isHousehold && (
                <label className="u-checkbox">
                  <input type="checkbox" required />
                  Quero compartilhar todas as minhas finanças pessoais.
                </label>
              )}
            </>
          )}
          {action.kind === 'revoke' && (
            <p>
              Revogar o {action.member.aceito ? 'acesso' : 'convite'} de{' '}
              <strong>{action.member.email}</strong> em <strong>{spaceName(action.space)}</strong>? A pessoa
              precisará de um novo convite para acessar esse espaço.
            </p>
          )}
          {action.kind === 'access' && (
            <p>
              {action.user.ativo ? 'Suspender o acesso e encerrar as sessões' : 'Reativar o acesso'} de{' '}
              <strong>{action.user.email}</strong>?
            </p>
          )}
        </div>
        {error && (
          <p className="error-text" role="alert">
            {error}
          </p>
        )}
        <div className="modal-footer">
          <button type="button" className="btn" disabled={pending} onClick={close}>
            Cancelar
          </button>
          <button className={'btn ' + (dangerous ? 'danger' : 'primary')} disabled={pending}>
            {pending ? 'Aguarde…' : label}
          </button>
        </div>
      </form>
    </Modal>
  )
}

export default function GerenciadorUsuarios({
  profile,
  year,
  month,
  end,
  reloadProfile,
  refreshSpaces,
  spaces,
  currentOwner,
  openSpace,
  startFamily = false,
  startNotices = false,
  finance,
  offline,
}: Props) {
  const [section, setSection] = useState<Panel>(startFamily ? 'family' : startNotices ? 'notices' : 'account')
  const [action, setAction] = useState<Action>()
  const [secret, setSecret] = useState<Secret>()
  const [revision, setRevision] = useState(0)
  useEffect(() => {
    if (offline) {
      setAction(undefined)
      setSecret(undefined)
    }
  }, [offline])

  function close() {
    setSecret(undefined)
    setAction(undefined)
  }
  function success(code?: Secret) {
    if (!action) return
    if (code) setSecret(code)
    else close()
    if (action.kind === 'password' || action.kind === 'logout' || action.kind === 'delete') {
      end()
      return
    }
    if (action.kind === 'zone') reloadProfile()
    if (action.kind === 'accept' || action.kind === 'create' || action.kind === 'revoke') refreshSpaces()
    if (action.kind === 'accept') notify('Convite aceito. Abra o espaço compartilhado para começar.')
    else if (action.kind === 'create') notify('Espaço criado. Agora você pode convidar outra pessoa.')
    else if (!code) notify('Alteração salva.')
    setRevision((r) => r + 1)
  }
  const sections: [Panel, string][] = [
    ['account', 'Conta e segurança'],
    ['notices', 'Avisos'],
    ['appearance', 'Aparência'],
    ['categories', 'Categorias'],
    ['family', 'Compartilhamento'],
  ]
  if (profile.podeGerenciarUsuarios) sections.push(['users', 'Gestão de acesso'])
  if (profile.podeAcessarLegado) sections.push(['history', 'Histórico anterior'])
  sections.push(['privacy', 'Privacidade'])
  const current = sections.some(([key]) => key === section) ? section : 'account'

  return (
    <div className="u-settings">
      <nav className="u-nav" aria-label="Configurações pessoais">
        {sections.map(([key, label]) => (
          <button
            className="btn small"
            key={key}
            aria-current={current === key ? 'page' : undefined}
            onClick={() => setSection(key)}
          >
            {label}
          </button>
        ))}
      </nav>
      {offline && (
        <p className="u-message" role="status">
          Conecte-se à internet para consultar os acessos e alterar as configurações.
        </p>
      )}
      {current === 'appearance' && <AppearanceSettings />}
      {current === 'notices' && !offline && (finance ? <NoticeSettings {...finance} /> : <Loading />)}
      {current === 'categories' && (finance ? <Categories {...finance} /> : <Loading />)}
      {current === 'account' && (
        <div className="u-grid">
          <section className="panel">
            <div className="panel-head">
              <h2>
                <UserRound />
                Meu perfil
              </h2>
            </div>
            <div className="panel-body">
              <div className="u-person">
                <div className="u-avatar" aria-hidden>
                  {(profile.nome || profile.email).slice(0, 1).toUpperCase()}
                </div>
                <div>
                  <h3>{profile.nome || 'Minha conta'}</h3>
                  <p className="muted">{profile.email}</p>
                </div>
              </div>
              <div className="u-row">
                <div>
                  <strong>Fuso horário</strong>
                  <p className="muted">{profile.timeZone}</p>
                </div>
                <button className="btn small" disabled={offline} onClick={() => setAction({ kind: 'zone' })}>
                  <Globe2 />
                  Alterar
                </button>
              </div>
              <div className="u-row">
                <div>
                  <strong>Fim da sessão atual</strong>
                  <p className="muted">{localTime(profile.expiresAt, profile.timeZone)}</p>
                </div>
              </div>
              <p className="u-message">
                Estas configurações pertencem à sua conta, inclusive ao consultar um espaço compartilhado.
              </p>
            </div>
          </section>
          <section className="panel">
            <div className="panel-head">
              <h2>
                <LockKeyhole />
                Segurança
              </h2>
            </div>
            <div className="panel-body">
              <div className="u-row">
                <div>
                  <strong>Senha de acesso</strong>
                  <p className="muted">Use uma senha exclusiva para o aplicativo.</p>
                </div>
                <button
                  className="btn small"
                  disabled={offline}
                  onClick={() => setAction({ kind: 'password' })}
                >
                  Alterar senha
                </button>
              </div>
              <div className="u-row">
                <div>
                  <strong>Recuperação de acesso</strong>
                  <p className="muted">Guarde o código antes de precisar redefinir a senha.</p>
                </div>
                <button
                  className="btn small"
                  disabled={offline}
                  onClick={() => setAction({ kind: 'recover' })}
                >
                  <KeyRound />
                  Gerar código
                </button>
              </div>
              <div className="u-row">
                <div>
                  <strong>Dispositivos conectados</strong>
                  <p className="muted">Encerre também esta sessão.</p>
                </div>
                <button
                  className="btn small"
                  disabled={offline}
                  onClick={() => setAction({ kind: 'logout' })}
                >
                  <LogOut />
                  Sair de todos
                </button>
              </div>
            </div>
          </section>
        </div>
      )}
      {current === 'family' && !offline && (
        <FamilyPanel
          profile={profile}
          spaces={spaces}
          currentOwner={currentOwner}
          openSpace={openSpace}
          refreshSpaces={refreshSpaces}
          revision={revision}
          act={setAction}
        />
      )}
      {current === 'users' && profile.podeGerenciarUsuarios && !offline && (
        <section className="panel">
          <div className="panel-head">
            <h2>
              <ShieldCheck />
              Gestão de acesso
            </h2>
            <button className="btn primary small" onClick={() => setAction({ kind: 'invite' })}>
              <UserRoundPlus />
              Convidar para o aplicativo
            </button>
          </div>
          <div className="panel-body">
            <p className="muted">
              Cada pessoa começa com um espaço privado. O convite de cadastro vale por 48 horas e não
              compartilha suas finanças.
            </p>
            <Records<User[]> key={revision} path="/usuarios">
              {(users) =>
                users.map((user) => (
                  <div className="u-row" key={user.id}>
                    <div>
                      <strong>
                        {user.nome || user.email}
                        {user.id === profile.id ? ' (você)' : ''}
                      </strong>
                      {user.nome && <p className="muted">{user.email}</p>}
                    </div>
                    <div className="u-actions">
                      <span className={'tag ' + (user.ativo ? 'green' : 'amber')}>
                        {user.exclusaoSolicitada ? 'Exclusão pendente' : user.ativo ? 'Ativo' : 'Suspenso'}
                      </span>
                      {user.id !== profile.id && !user.exclusaoSolicitada && (
                        <button className="btn small" onClick={() => setAction({ kind: 'access', user })}>
                          {user.ativo ? 'Suspender' : 'Reativar'}
                        </button>
                      )}
                    </div>
                  </div>
                ))
              }
            </Records>
          </div>
        </section>
      )}
      {current === 'history' && profile.podeAcessarLegado && !offline && (
        <History profile={profile} key={ym(year, month)} year={year} month={month} />
      )}
      {current === 'privacy' && (
        <section className="panel">
          <div className="panel-head">
            <h2>
              <ShieldCheck />
              Privacidade e retenção
            </h2>
          </div>
          <div className="panel-body u-privacy">
            <h3>Dados da sua conta</h3>
            <p>
              O aplicativo usa seu nome, e-mail, fuso e registros financeiros para identificar sua sessão,
              organizar lançamentos e calcular os saldos. O administrador de acesso vê seu cadastro e sua
              situação. Essa função não dá acesso às suas finanças.
            </p>
            <h3>Vencimentos por e-mail</h3>
            <p>
              A ativação é opcional em Planejamento. O Gmail processa o envio para o seu endereço confirmado.
              O resumo contém descrições, datas e valores de despesas. Quem tem acesso à caixa remetente ou à
              sua caixa de entrada pode ler as mensagens. Desativar os avisos interrompe os próximos envios e
              preserva as cópias já enviadas.
            </p>
            <h3>Compartilhar e exportar</h3>
            <p>
              Cada espaço tem seus próprios lançamentos. Os participantes veem as atividades do espaço,
              inclusive o nome de quem cadastrou, alterou ou pagou uma conta. A leitura dos avisos e as
              preferências de notificação são individuais.
            </p>
            <p>
              Você escolhe quem pode acessar seu espaço em Compartilhamento. Revogar um acesso impede novas
              consultas. Arquivos já exportados continuam com quem os recebeu. Para guardar uma cópia dos
              lançamentos, selecione seu espaço e exporte cada mês em CSV ou PDF na área Lançamentos.
            </p>
            <h3>Solicitação de exclusão</h3>
            <p>
              Os registros permanecem armazenados enquanto a conta está ativa. Ao solicitar exclusão, você
              perde o acesso e os compartilhamentos são revogados. Os registros ficam retidos para análise e
              remoção manual. Ainda não há prazo automático de eliminação dos dados ou das cópias de
              segurança.
            </p>
            <button className="btn danger" disabled={offline} onClick={() => setAction({ kind: 'delete' })}>
              <Trash2 />
              Solicitar exclusão da conta
            </button>
          </div>
        </section>
      )}
      {action &&
        !offline &&
        (secret ? (
          <Code secret={secret} action={action} zone={profile.timeZone} close={close} />
        ) : (
          <SettingsForm profile={profile} action={action} close={close} success={success} />
        ))}
    </div>
  )
}
