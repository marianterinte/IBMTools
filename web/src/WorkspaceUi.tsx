import { createContext, useContext, useId, useLayoutEffect, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { Link, NavLink, useMatch, useNavigate, useSearchParams } from 'react-router'
import { githubCardStatus, useGitHubStatus } from './githubProjectsApi'
import { grafanaCardStatus, useGrafanaStatus } from './grafanaLocalApi'
import { isMcpConnected, useDesignProviders, useMcpProfiles } from './mcpConnectionStatus'
import { McpProviderIcon, type McpCardId } from './McpProviderIcon'
import { ThemeToggle } from './ThemeToggle'
import { useWorkspaceSession } from './workspaceSessionContext'

const icons = {
  profile: 'M16 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM4 21v-2a5 5 0 0 1 5-5h6a5 5 0 0 1 5 5v2',
  signOut: 'M14 8l4 4-4 4m4-4H8m3-8H5a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h6',
  monitoring: 'M3 3v18h18M6 15l4-5 4 3 6-7',
  prism: 'M12 2 3 7v10l9 5 9-5V7L12 2Z M3 7l9 5 9-5 M12 12v10 M7.5 4.5l9 5v10',
  grid: 'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',
  layers: 'm12 3 9 5-9 5-9-5 9-5Z M3 12l9 5 9-5 M3 16l9 5 9-5',
  sparkles: 'M10 2l1.9 5.1L17 9l-5.1 1.9L10 16l-1.9-5.1L3 9l5.1-1.9L10 2Zm8 11 1.1 2.9L22 17l-2.9 1.1L18 21l-1.1-2.9L14 17l2.9-1.1L18 13Z',
  plug: 'M9 3v5m6-5v5M7 8h10v3a5 5 0 0 1-10 0V8Zm5 8v5',
  history: 'M3 12a9 9 0 1 1 2.6 6.4M3 5v7h7m2-5v5l3 2',
  database: 'M4 6c0 1.7 3.6 3 8 3s8-1.3 8-3-3.6-3-8-3-8 1.3-8 3Zm0 0v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3',
  plus: 'M12 5v14M5 12h14',
  arrow: 'M5 12h14m-6-6 6 6-6 6',
  back: 'M19 12H5m6-6-6 6 6 6',
  search: 'M20 20l-4.5-4.5M17 11a6 6 0 1 1-12 0 6 6 0 0 1 12 0Z',
  book: 'M12 6v14M3 4c4-1 7 0 9 2 2-2 5-3 9-2v14c-4-1-7 0-9 2-2-2-5-3-9-2V4Z',
  boards: 'M4 6l7-3v18l-7-3V6Zm7-3 9 4v10l-9 4m3-13h3m-3 4h3',
  design: 'M12 3H8a3 3 0 0 0 0 6h4m0-6h4a3 3 0 0 1 0 6h-4m0-6v12m0-6H8a3 3 0 0 0 0 6h4m0-3a3 3 0 1 1 6 0 3 3 0 0 1-6 0Zm0 3v3a3 3 0 1 1-3-3h3Z',
  info: 'M12 11v5m0-8h.01M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0Z',
  refresh: 'M20 7v5h-5M4 17v-5h5m-4-3a8 8 0 0 1 13-3l2 6M4 12l2 6a8 8 0 0 0 13-3',
  chat: 'M4 4h16v13H9l-5 4V4Zm4 5h8m-8 4h6',
  send: 'm21 3-7 18-3.5-7.5L3 10 21 3ZM21 3l-10.5 10.5',
  chevron: 'm9 18 6-6-6-6',
  play: 'M7 4v16l13-8L7 4Z',
  check: 'm5 12 4 4L19 6',
  close: 'm6 6 12 12M18 6 6 18',
  code: 'm8 6-6 6 6 6m8-12 6 6-6 6m-3-16-2 20',
  file: 'M6 3h8l4 4v14H6Zm8 0v5h4M9 13h6m-6 4h6',
  folder: 'M3 7V5h7l2 2h9v13H3Z',
  branch: 'M6 9v6m0-6a2 2 0 1 0 0-4 2 2 0 0 0 0 4Zm0 10a2 2 0 1 0 0-4 2 2 0 0 0 0 4Zm12-9a2 2 0 1 0 0-4 2 2 0 0 0 0 4Zm0 0a7 7 0 0 1-7 7H8',
} as const

type IconName = keyof typeof icons
export function Icon({ name }: { name: IconName }) {
  return <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.65" strokeLinecap="round" strokeLinejoin="round"><path d={icons[name]} /></svg>
}

export type ProjectOption = { id: string; slug: string; name: string; canManage?: boolean }
export type WorkspaceHealth = { label: string; tone: 'good' | 'warning' | 'neutral'; checking: boolean; refresh: () => void }

const WorkspaceHeading = createContext<HTMLDivElement | null>(null)

const sections = [
  ['features', 'Features', 'layers'],
  ['code', 'Code', 'code'],
  ['preview', 'App preview', 'play'],
  ['chat', 'Ask Prism', 'chat'],
  ['delivery', 'Delivery settings', 'boards'],
  ['sync', 'Sync history', 'history'],
] as const

/** Shows the same project selector on directory, settings, and project pages. */
export function WorkspaceFrame({ health, projects = [], project, projectsLoading, children }: {
  health: WorkspaceHealth; projects?: ProjectOption[]; project?: ProjectOption; projectsLoading?: boolean; children: ReactNode
}) {
  const navigate = useNavigate()
  const session = useWorkspaceSession()
  const onAdmin = useMatch('/admin')
  const [, setSearchParams] = useSearchParams()
  const [heading, setHeading] = useState<HTMLDivElement | null>(null)
  const globalConnectivity = useMatch('/settings/mcp')
  // Keep Connectivity active in both scopes; enter the current project's view when coming from elsewhere.
  const connectivity = project && !globalConnectivity ? `/projects/${project.id}/connections?settings=1` : '/settings/mcp'
  const options = project && !projects.some((option) => option.id === project.id) ? [project, ...projects] : projects
  return (
    <div className="workspace-shell">
      <a className="skip-link" href="#workspace-main">Skip to workspace</a>
      <aside className="sidebar" aria-label="Workspace sidebar">
        <Link className="brand" to="/projects">
          <span className="brand-mark"><Icon name="prism" /></span>
          <span><span className="brand-ibm">IBM</span> DEV PRISM<span className="brand-ai">-AI</span><small>Project workspace</small></span>
        </Link>
        <div className="project-switch">
          <label className="eyebrow" htmlFor="project-switch">Project</label>
          <div className="select-wrap"><Icon name="grid" />
            <select id="project-switch" value={project?.id ?? ''} onChange={(event) => {
              const id = event.target.value
              if (id && onAdmin) setSearchParams({ project: id })
              else if (id) void navigate(`/projects/${encodeURIComponent(id)}/features`)
            }}>
              <option value="" disabled>{projectsLoading ? 'Loading projects…' : 'No project selected'}</option>
              {options.map((option) => <option key={option.id} value={option.id}>{option.name}</option>)}
            </select>
          </div>
        </div>
        <nav aria-label="Workspace" className="workspace-nav">
          <span className="eyebrow nav-label">Workspace</span>
          <NavLink to="/projects" end><Icon name="grid" /> Projects</NavLink>
          {project ? sections.filter(([section]) => section !== 'delivery' || project.canManage).map(([section, label, icon]) => (
            <NavLink key={section} to={`/projects/${project.id}/${section}`}><Icon name={icon} />{label}</NavLink>
          )) : null}
          {session?.account.canManageWorkstation ? <>
            <div className="connectivity-nav" role="group" aria-label="Connectivity">
              <NavLink to={connectivity} end><Icon name="plug" /> Connectivity</NavLink>
              {health.tone === 'good' && window.location.origin === 'https://localhost:5081'
                ? <ConnectedProviders to={connectivity} projectId={globalConnectivity ? undefined : project?.id}
                  figmaProjectId={project?.id ?? (globalConnectivity ? projects[0]?.id : undefined)} /> : null}
            </div>
           </> : null}
           {project ? <NavLink to={`/projects/${project.id}/monitoring`} end><Icon name="monitoring" /> Monitoring</NavLink> : null}
           {session?.account.canManageWorkstation ? <NavLink to={project ? `/admin?project=${encodeURIComponent(project.id)}` : '/admin'} end><Icon name="grid" /> Admin dashboard</NavLink> : null}
        </nav>
        <div className="sidebar-footer"><span className="marker" aria-hidden="true" /> <span>{session?.account.name ?? 'Local workspace'}<small>{session ? session.account.canManageWorkstation ? 'Manager' : 'Developer' : 'Local access'}</small></span></div>
      </aside>
      <div className="workspace-body">
        <header className="topbar">
          <div className="topbar-title">
            <span className="icon-tile"><Icon name={project ? 'layers' : 'grid'} /></span>
            <div><strong>{project?.name ?? 'Local workspace'}</strong><small>{project?.slug ?? 'IBM DEV PRISM-AI'}</small></div>
          </div>
          <div className="topbar-heading" ref={setHeading} />
          <div className="topbar-status">
            <ThemeToggle />
            <span className="workspace-status" role="status" title={workspaceStatus(health)}>
              <StatusLed tone={health.tone} />
              <span className="visually-hidden">Workspace: {workspaceStatus(health)}</span>
            </span>
            {session ? <ProfileMenu session={session} health={health} /> : null}
          </div>
        </header>
        <main id="workspace-main" tabIndex={-1} className="workspace-main">
          {session?.error ? <p role="alert" className="notice error">{session.error}</p> : null}
          <WorkspaceHeading.Provider value={heading}>{children}</WorkspaceHeading.Provider>
        </main>
      </div>
    </div>
  )
}

/** Keeps technical diagnostics on the setup screen while showing workspace availability in the header. */
function workspaceStatus(health: WorkspaceHealth) {
  if (health.tone === 'good') return 'Online'
  return health.checking ? 'Checking status…' : 'Offline'
}

/** Renders the color indicator; the caller provides the matching status text. */
function StatusLed({ tone }: { tone: WorkspaceHealth['tone'] }) {
  return <span className="workspace-status-led" data-tone={tone} aria-hidden="true" />
}

/** Uses the native popover for keyboard access, Escape and click-away dismissal. */
function ProfileMenu({ session, health }: { session: NonNullable<ReturnType<typeof useWorkspaceSession>>; health: WorkspaceHealth }) {
  const profileId = useId()
  return <>
    <button className="icon-button profile-trigger" type="button" popoverTarget={profileId} aria-label="Profile" title="Profile">
      <Icon name="profile" />
    </button>
    <div className="profile-menu" id={profileId} popover="auto" role="group" aria-label="Profile menu">
      <div className="profile-identity">
        <strong>{session.account.name}</strong>
        <small>{session.account.canManageWorkstation ? 'Manager' : 'Developer'}</small>
      </div>
      <div className="profile-availability">
        <span><StatusLed tone={health.tone} />{workspaceStatus(health)}</span>
        <button className="icon-button" type="button" aria-label="Refresh workspace status" title="Refresh workspace status"
          disabled={health.checking} onClick={health.refresh}><Icon name="refresh" /></button>
      </div>
      <button className="profile-sign-out" type="button" aria-busy={session.pending} disabled={session.pending} onClick={session.signOut}>
        <Icon name="signOut" />{session.pending ? 'Signing out…' : 'Sign out'}
      </button>
    </div>
  </>
}

/** Links to the verified method, using the same scoped status as the provider cards. */
function ConnectedProviders({ to, projectId, figmaProjectId }: { to: string; projectId?: string; figmaProjectId?: string }) {
  const profiles = useMcpProfiles(projectId)
  const github = useGitHubStatus()
  const grafana = useGrafanaStatus()
  const [figma, penpot] = useDesignProviders(projectId, figmaProjectId)
  const scoped = profiles.isSuccess ? profiles.data : []
  const githubStatus = githubCardStatus(github)
  const grafanaStatus = grafanaCardStatus(grafana)
  const tools: { id: McpCardId; name: string; provider: string; connected: boolean; label?: string }[] = [
    { id: 'GitHubProjects', name: 'GitHub', provider: 'github', connected: githubStatus.tone === 'good', label: githubStatus.label },
    penpot, figma,
    { id: 'GrafanaLocal', name: 'Grafana', provider: 'grafana', connected: grafanaStatus.tone === 'good', label: grafanaStatus.label },
    { id: 'AzureDevOpsBoards', name: 'Azure DevOps', provider: 'azure', connected: isMcpConnected(scoped.find(profile => profile.provider === 'AzureDevOpsBoards')) },
  ]
  return <ul className="connected-providers" aria-label="Provider shortcuts">
    {tools.filter(tool => tool.label || tool.connected).map(tool => <li key={tool.id}>
      <Link to={`${to}${to.includes('?') ? '&' : '?'}provider=${tool.provider}`} title={tool.label ?? 'Connected'}>
        <McpProviderIcon provider={tool.id} />
        <span>{tool.name}</span><span className="connection-led" data-unverified={!tool.connected || undefined} aria-hidden="true" />
        <span className="visually-hidden"> ({tool.label ?? 'connected'})</span>
      </Link>
    </li>)}
  </ul>
}

export function WorkspaceColumns({ children, context, inspector = false }: { children: ReactNode; context: ReactNode; inspector?: boolean }) {
  if (context == null) return <div className="workspace-content">{children}</div>
  if (inspector) return <div className="workspace-inspectable">
    <details className="workspace-inspector">
      <summary>Feature context</summary>
      <aside className="context-rail" aria-label="Feature context">{context}</aside>
    </details>
    <div className="workspace-content">{children}</div>
  </div>
  return <div className="workspace-columns"><div className="workspace-content">{children}</div><aside className="context-rail" aria-label="Workspace context">{context}</aside></div>
}

/** Places the route heading in the top bar and keeps contextual actions in the page. */
export function PageIntro({ eyebrow, title, accent, description, action }: {
  eyebrow: string; title: string; accent?: string; description?: string; action?: ReactNode
}) {
  const heading = useContext(WorkspaceHeading)
  return <>
    {heading ? createPortal(<>
      <h1>{title}{accent ? <> <span>{accent}</span></> : null}</h1>
      <p className="eyebrow">{eyebrow}</p>
    </>, heading) : null}
    {description || action ? <div className="page-tools">
      {description ? <p>{description}</p> : null}
      {action}
    </div> : null}
  </>
}

/** Decorative spinner; render it alongside a label or use BusyStatus for a live announcement. */
export function Spinner({ small = false }: { small?: boolean }) {
  return <span className={`prism-spinner${small ? ' prism-spinner-small' : ''}`} aria-hidden="true" />
}

/** Announces pending work without moving focus or hiding surrounding controls. */
export function BusyStatus({ children }: { children: ReactNode }) {
  return <div className="prism-busy-status secondary" role="status"><Spinner small /> <span>{children}</span></div>
}

/** A mounted form opens modally and uses the browser's focus and background isolation. */
export function CreateDialog({ title, description, submitLabel, cancelLabel = 'Cancel', pendingLabel, pending, error, onSubmit, onDismiss, children, destructive = false, submitDisabled = false, className, actions, submitIcon = 'plus' }: {
  title: string; description: string; submitLabel?: string; pendingLabel: string; pending: boolean; error: Error | null
  cancelLabel?: string; destructive?: boolean; submitDisabled?: boolean
  onSubmit: (event: FormEvent<HTMLFormElement>) => void; onDismiss: () => void; children: ReactNode
  className?: string; actions?: ReactNode; submitIcon?: IconName | false
}) {
  const dialogRef = useRef<HTMLDialogElement>(null)
  const titleId = useId()
  const descriptionId = useId()

  useLayoutEffect(() => {
    const dialog = dialogRef.current
    if (!dialog) return
    const trigger = document.activeElement
    dialog.showModal()
    return () => {
      dialog.close()
      if (trigger instanceof HTMLElement && trigger.isConnected && !dialog.contains(trigger)) trigger.focus({ preventScroll: true })
    }
  }, [])

  return (
    <dialog ref={dialogRef} className={`panel create-dialog${className ? ` ${className}` : ''}`} aria-labelledby={titleId} aria-describedby={descriptionId}
      onCancel={(event) => {
        event.preventDefault()
        if (!pending) onDismiss()
      }}>
      <div className="panel-heading">
        <span className="icon-tile"><Icon name={destructive ? 'info' : 'plus'} /></span>
        <div><h2 id={titleId}>{title}</h2><p id={descriptionId}>{description}</p></div>
      </div>
      <form onSubmit={(event) => {
        if (!submitLabel || pending || submitDisabled) event.preventDefault()
        else onSubmit(event)
      }}>
        {children}
        {error ? <p className="notice error" role="alert">{error.message}</p> : null}
        {pending ? <span className="visually-hidden" role="status">{pendingLabel}</span> : null}
        <div className="create-dialog-actions">
          <button type="button" className="button button-secondary" disabled={pending} onClick={onDismiss}>{cancelLabel}</button>
          {actions}
          {submitLabel ? <button type="submit" className={`button ${destructive ? 'button-danger' : 'button-primary'}`} aria-busy={pending} disabled={pending || submitDisabled}>
            {pending ? <Spinner small /> : !destructive && submitIcon ? <Icon name={submitIcon} /> : null}
            <span>{pending ? pendingLabel : submitLabel}</span>
          </button> : null}
        </div>
      </form>
    </dialog>
  )
}

export function Badge({ children, tone = 'neutral' }: { children: ReactNode; tone?: 'good' | 'warning' | 'neutral' | 'accent' }) {
  return <span className={`badge badge-${tone}`}><span aria-hidden="true" />{children}</span>
}

export function ContextCard({ title, icon, children }: { title: string; icon: IconName; children: ReactNode }) {
  return <section className="panel context-card"><h2><Icon name={icon} />{title}</h2>{children}</section>
}

export function EmptyState({ title, children, icon = 'layers' }: { title: string; children: ReactNode; icon?: IconName }) {
  return <div className="empty-state"><span className="icon-tile large"><Icon name={icon} /></span><strong>{title}</strong><p>{children}</p></div>
}
