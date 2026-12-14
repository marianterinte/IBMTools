// Spec: Documentation/dev-prism-ai-specs/03_UI_UX_SPEC.md and 11_API_AND_EVENTS.md.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, lazy, Suspense, useEffect, useState } from 'react'
import { Link, Navigate, Route, Routes, useLocation, useMatch, useNavigate, useParams } from 'react-router'
import { AiSettings } from './AiSettings'
import { AdminDashboard } from './AdminDashboard'
import { AppPreview } from './AppPreview'
import { ProjectChat, ProjectChatLauncher } from './ProjectChat'
import { SyncHistory } from './SyncHistory'
import { FeatureWorkspace } from './FeatureWorkspace'
import { McpProfilesPanel } from './McpSettings'
import { Badge, ContextCard, CreateDialog, EmptyState, Icon, PageIntro, SourceContext, WorkspaceColumns, WorkspaceFrame, type ProjectOption, type WorkspaceHealth } from './WorkspaceUi'
import { projectReturn, rememberedProject, rememberProject } from './workspaceContext'
import { useWorkspaceSession } from './workspaceSessionContext'

import { ProjectDelivery, type DeliveryProject } from './ProjectDelivery'

type Project = DeliveryProject
type ProjectList = { items: Project[] }
const api = '/api/v1/projects'
const projectsKey = ['operator-projects'] as const
const FeatureWizard = lazy(() => import('./FeatureWizard').then(module => ({ default: module.FeatureWizard })))
const FeatureDesigner = lazy(() => import('./FeatureDesigner').then(module => ({ default: module.FeatureDesigner })))

async function readJson<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, { cache: 'no-store', ...init })
  if (response.status === 404) throw new Error('Project unavailable.')
  if (response.status === 409) throw new Error('A project already uses that slug.')
  if (response.status === 400) throw new Error('Check the project name and slug.')
  if (!response.ok) throw new Error('Local project data is unavailable. Check the database setup.')
  return response.json()
}

/** Keeps the active project separate from the current workspace page. */
export function ProjectWorkspace({ health }: { health: WorkspaceHealth }) {
  const session = useWorkspaceSession()
  const projects = useQuery({ queryKey: projectsKey, queryFn: ({ signal }) => readJson<ProjectList>(api, { signal }) })
  const frame = { health, projects: projects.data?.items, projectsLoading: projects.isPending }
  const routeProjectId = useMatch('/projects/:projectId/*')?.params.projectId
  const onProjectChat = !!useMatch('/projects/:projectId/chat')
  const onFeatureWizard = !!useMatch('/projects/:projectId/features/new')
  const onFeatureDesigner = !!useMatch('/projects/:projectId/features/design')
  const onProjectDirectory = !!useMatch('/projects')
  const location = useLocation()
  const onAdmin = location.pathname === '/admin'
  const keepProject = onProjectDirectory || location.pathname.startsWith('/settings/') || location.pathname === '/' || onAdmin
  const adminProjectId = onAdmin ? new URLSearchParams(location.search).get('project') : null
  const projectId = routeProjectId ?? adminProjectId ?? (keepProject ? rememberedProject() : undefined)
  const project = useQuery({ queryKey: ['project', projectId], enabled: !!projectId,
    queryFn: ({ signal }) => readJson<Project>(`${api}/${encodeURIComponent(projectId ?? '')}`, { signal }) })
  const active = project.data
  useEffect(() => {
    if (active?.id === routeProjectId && active) rememberProject(active.id, location.pathname, location.search)
  }, [active, routeProjectId, location.pathname, location.search])
  return <>
    <Routes>
      <Route path="/" element={projectId && project.isPending ? <WorkspaceFrame {...frame}><p role="status">Opening your workspace…</p></WorkspaceFrame>
        : <Navigate to={active ? projectReturn(active.id) : '/projects'} replace />} />
      <Route path="/projects" element={<WorkspaceFrame {...frame} project={active}>
        <ProjectPicker projects={projects} activeId={active?.id} canCreate={session?.account.canManageWorkstation === true} />
      </WorkspaceFrame>} />
      <Route path="/settings/mcp" element={<WorkspaceFrame {...frame} project={active}>
        {session?.account.canManageWorkstation ? <ConnectivityPage project={active} projects={frame.projects} projectsLoading={frame.projectsLoading} /> : <p role="status">Ask a manager to configure connections.</p>}
      </WorkspaceFrame>} />
      <Route path="/settings/ai" element={<Navigate to="/settings/mcp?tab=ai" replace />} />
      <Route path="/admin" element={session?.account.canManageWorkstation ? <WorkspaceFrame {...frame} project={active}>
        <AdminDashboard project={active} loading={!!projectId && project.isPending} />
      </WorkspaceFrame> : <Navigate to="/projects" replace />} />
      <Route path="/projects/:projectId/features/new" element={<ProjectView frame={frame} wizard />} />
      <Route path="/projects/:projectId/features/design" element={<ProjectView frame={frame} designer />} />
      <Route path="/projects/:projectId/features/:featureId" element={<ProjectView frame={frame} />} />
      <Route path="/projects/:projectId/:section?" element={<ProjectView frame={frame} />} />
      <Route path="*" element={<WorkspaceFrame {...frame}>
        <PageIntro eyebrow="Local workspace" title="Page unavailable" description="Return to the project directory to continue." action={<Link className="button button-secondary" to="/projects"><Icon name="back" /> All projects</Link>} />
      </WorkspaceFrame>} />
    </Routes>
    {!onProjectChat && !onFeatureWizard && !onFeatureDesigner ? <ProjectChatLauncher key={location.key} project={active} projects={frame.projects ?? []} /> : null}
  </>
}

/** Keeps the settings tabs linkable while leaving the MCP scope and PC-wide AI profiles independent. */
function ConnectivityPage({ project, projects, projectsLoading, scoped = false }: {
  project?: ProjectOption; projects?: ProjectOption[]; projectsLoading?: boolean; scoped?: boolean
}) {
  const location = useLocation()
  const params = new URLSearchParams(location.search)
  const ai = params.get('tab') === 'ai'
  const settingsPath = scoped && project ? `/projects/${project.id}/connections` : '/settings/mcp'
  const mcpQuery = scoped ? '?settings=1' : ''
  const aiQuery = scoped ? '?settings=1&tab=ai' : '?tab=ai'
  const back = project ? projectReturn(project.id) : undefined
  return <>
    <PageIntro eyebrow={ai ? 'Connectivity / Providers' : 'Workspace / Integrations'} title={ai ? 'AI settings' : 'Connectivity'} />
    <div className="connectivity-toolbar">
      <nav className="connectivity-tabs" aria-label="Connectivity tabs">
        <Link to={settingsPath + mcpQuery} aria-current={ai ? undefined : 'page'}>MCP</Link>
        <Link to={settingsPath + aiQuery} aria-current={ai ? 'page' : undefined}>AI settings</Link>
      </nav>
      {back && back.split('?')[0] !== settingsPath ? <Link className="button button-secondary" to={back}><Icon name="back" /> Back to project</Link> : null}
    </div>
    {ai ? <>
      <p className="connectivity-scope-note"><strong>This PC</strong> · AI settings apply across projects</p>
      <AiSettings />
    </> : <>
      <SettingsScope project={project} scoped={scoped} provider={params.get('provider')} />
    <WorkspaceColumns context={scoped && project ? <ContextCard title="Ce se aplică acestui proiect?" icon="info">
      <p>Linkurile sunt ale acestui proiect. Conturile GitHub Projects și Penpot sunt comune pe acest PC; deconectarea lor afectează toate proiectele, dar nu șterge linkurile.</p>
      <p>Un profil Figma Remote MCP sau Azure DevOps salvat aici are prioritate doar pentru acest proiect, fără să suprascrie setările globale.</p>
      <p>Conectarea contului nu confirmă accesul la fiecare fișier sau board. Pentru a folosi un board drept tracker, salvează linkul aici și activează-l în Features.</p>
      <div className="button-row"><Link className="text-link" to={`/projects/${project.id}/features?view=tracker`}>Set active tracker <Icon name="arrow" /></Link></div>
    </ContextCard> : <ContextCard title="Global sau pe proiect?" icon="info">
      <p><strong>GitHub Projects și Penpot:</strong> fiecare folosește un singur cont conectat pe acest PC. Un proiect nu înlocuiește contul; își salvează separat linkurile către boarduri sau fișiere.</p>
      <p><strong>Figma Remote MCP și Azure DevOps:</strong> setările globale sunt implicite. Un profil salvat în This project are prioritate doar acolo. Revenirea la setările moștenite nu modifică profilul global.</p>
    </ContextCard>}>
        <McpProfilesPanel key={`${scoped ? project?.id : 'global'}:${location.key}`} projectId={scoped ? project?.id : undefined}
          projects={scoped ? undefined : project ? [project] : projects} projectsLoading={projectsLoading} />
      </WorkspaceColumns>
    </>}
  </>
}

/** Switches the MCP scope without carrying callback or authorization results to another scope. */
function SettingsScope({ project, scoped, provider }: { project?: ProjectOption; scoped: boolean; provider: string | null }) {
  const suffix = provider && ['azure', 'figma', 'figma-rest', 'figma-desktop', 'figma-mcp', 'github', 'penpot'].includes(provider)
    ? `provider=${encodeURIComponent(provider)}` : ''
  return <nav className="explorer-views" aria-label="MCP scope">
    <Link className={`button ${scoped ? 'button-secondary' : 'button-primary'}`} to={`/settings/mcp${suffix ? `?${suffix}` : ''}`} aria-current={scoped ? undefined : 'page'}>Global</Link>
    {project ? <Link className={`button ${scoped ? 'button-primary' : 'button-secondary'}`} to={`/projects/${project.id}/connections?settings=1${suffix ? `&${suffix}` : ''}`} aria-current={scoped ? 'page' : undefined}>This project</Link> : null}
  </nav>
}

/** Shows every available project and marks the one the operator is already working in. */
function ProjectPicker({ projects, activeId, canCreate }: { projects: { data?: ProjectList; isSuccess: boolean; isPending: boolean; error: Error | null }; activeId?: string; canCreate: boolean }) {
  const client = useQueryClient()
  const navigate = useNavigate()
  const [creating, setCreating] = useState(false)
  const create = useMutation({
    mutationFn: (fields: { name: string; slug: string }) => readJson<Project>(api, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields),
    }),
    onSuccess: async (project) => {
      await client.invalidateQueries({ queryKey: projectsKey })
      void navigate(`/projects/${project.id}/features`)
    },
  })

  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    create.mutate({ name: String(fields.get('name') ?? ''), slug: String(fields.get('slug') ?? '') })
  }

  return (
    <>
      <PageIntro eyebrow="Workspace / Projects" title="Project" accent="workspace"
        action={canCreate && projects.isSuccess ? <button type="button" className="button button-primary" aria-haspopup="dialog" onClick={(event) => {
          event.currentTarget.focus()
          create.reset()
          setCreating(true)
        }}><Icon name="plus" /> New project</button> : undefined} />
      <WorkspaceColumns context={<><SourceContext /><ContextCard title="Where data lives" icon="database"><p>Projects, features and decisions are saved in the configured PostgreSQL database. Creating a project does not contact Azure DevOps or Figma.</p></ContextCard></>}>
        <section className="panel" aria-labelledby="local-projects-title">
          <div className="panel-heading"><span className="icon-tile"><Icon name="grid" /></span><div><h2 id="local-projects-title">Projects</h2><p>Browse all projects or select one to open its workspace.</p></div></div>
          {projects.isPending ? <p role="status">Loading projects…</p> : null}
          {projects.error ? <p className="notice error" role="alert">{projects.error.message}</p> : null}
          {projects.isSuccess && !projects.data?.items.length ? <EmptyState title="No projects yet" icon="grid">Create your first project to start organizing local work.</EmptyState> : null}
          {projects.isSuccess && projects.data?.items.length ? <ul className="entity-list" aria-label="All projects">
            {projects.data.items.map((project) => {
              const current = project.id === activeId
              return <li key={project.id}>
                <Link className="entity-link" aria-current={current ? 'true' : undefined}
                  to={current ? projectReturn(project.id) : `/projects/${project.id}/features`}>
                  <span className="icon-tile"><Icon name="layers" /></span>
                  <span className="entity-label"><strong>{project.name}</strong><small>{project.slug}</small></span>
                  {current ? <Badge tone="accent">Active project</Badge> : null}<Icon name="chevron" />
                </Link>
              </li>
            })}
          </ul> : null}
        </section>
      </WorkspaceColumns>
      {creating ? <CreateDialog title="Create a project" description="Give the workspace a name and a short, unique slug."
        submitLabel="Create project" pendingLabel="Creating project…" pending={create.isPending} error={create.error}
        onSubmit={submit} onDismiss={() => setCreating(false)}>
        <div className="field-grid">
          <div className="form-field"><label htmlFor="project-name">Project name</label><input id="project-name" name="name" required maxLength={160} /></div>
          <div className="form-field"><label htmlFor="project-slug">Project slug</label><input id="project-slug" name="slug" required maxLength={80} placeholder="e.g. dishrate" /></div>
        </div>
      </CreateDialog> : null}
    </>
  )
}

function ProjectView({ frame, wizard, designer }: { frame: { health: WorkspaceHealth; projects?: ProjectOption[]; projectsLoading: boolean }; wizard?: boolean; designer?: boolean }) {
  const session = useWorkspaceSession()
  const { projectId, featureId, section } = useParams()
  const project = useQuery({
    queryKey: ['project', projectId],
    queryFn: ({ signal }) => readJson<Project>(`${api}/${encodeURIComponent(projectId ?? '')}`, { signal }),
  })
  if (!project.isSuccess) return <WorkspaceFrame {...frame}>
    <PageIntro eyebrow="Workspace / Projects" title={project.isPending ? 'Opening project…' : 'Project unavailable'} description="Only projects stored in the local workspace can be opened here." />
    {project.isError ? <p className="notice error" role="alert">{project.error.message} <Link to="/projects">Back to projects</Link></p> : <p role="status">Loading project…</p>}
  </WorkspaceFrame>

  const base = `/projects/${project.data.id}`
  if ((wizard || designer || section === 'delivery') && !project.data.canManage) return <Navigate to={`${base}/features`} replace />
  if (wizard) return <Suspense fallback={<main className="workspace-main"><p role="status">Opening the feature wizard…</p></main>}>
    <FeatureWizard key={`${project.data.id}:${new URLSearchParams(location.search).get('brief') ?? 'new'}`} projectId={project.data.id} projectName={project.data.name} />
  </Suspense>
  const current = designer ? 'design-feature' : featureId ? 'features' : section
  if (!current) return <Navigate to={`${base}/features`} replace />
  return (
    <WorkspaceFrame {...frame} project={project.data}>
      {current === 'features' ? <FeatureWorkspace projectId={project.data.id} featureId={featureId} canManage={project.data.canManage === true} /> : null}
      {designer ? <Suspense fallback={<p role="status">Opening Design feature…</p>}>
        <FeatureDesigner key={project.data.id} projectId={project.data.id} />
      </Suspense> : null}
      {current === 'chat' ? <ProjectChat key={project.data.id} projectId={project.data.id} /> : null}
      {current === 'preview' ? <AppPreview key={project.data.id} projectId={project.data.id} canManage={project.data.canManage === true} /> : null}
      {current === 'delivery' ? <ProjectDelivery key={project.data.id} project={project.data} /> : null}
      {current === 'sync' ? <>
        <PageIntro eyebrow="Project / Activity" title="Sync" accent="history" />
        <WorkspaceColumns context={<><SourceContext connectionPath={`${base}/connections`} /><ContextCard title="About this history" icon="history"><p>This view reads the local attempt journal. Opening it does not start a provider operation.</p></ContextCard></>}>
          <section className="panel" aria-labelledby="sync-attempts-title"><div className="panel-heading"><span className="icon-tile"><Icon name="history" /></span><div><h2 id="sync-attempts-title">Synchronization attempts</h2><p>Run status and timestamps, from the local database.</p></div></div><SyncHistory projectId={project.data.id} /></section>
        </WorkspaceColumns>
      </> : null}
      {current === 'connections' ? session?.account.canManageWorkstation ? <ConnectivityPage project={project.data} scoped /> : <p>Ask a manager to configure connections.</p> : null}
      {!['features', 'design-feature', 'preview', 'chat', 'delivery', 'sync', 'connections'].includes(current) ? <PageIntro eyebrow="Project" title="Section unavailable" description="Use the workspace menu to continue." /> : null}
    </WorkspaceFrame>
  )
}
