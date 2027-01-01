// ADR-42. Review project details and provider destinations before creation, then show confirmed results.
import { useMutation, useQuery } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { useGitHubStatus } from './githubProjectsApi'
import type { DeliveryProject } from './ProjectDelivery'
import { completeDeliverySetup } from './projectDeliverySetupApi'
import { ProjectIntegrationCard } from './ProjectIntegrationCard'
import { ProjectSetupLinks } from './ProjectSetupLinks'
import { TechnologyStackFields } from './TechnologyStackFields'
import { ToggleSwitch } from './ToggleSwitch'
import { BusyStatus, CreateDialog, Icon, Spinner } from './WorkspaceUi'
import { FeatureActivity } from './FeatureActivity'
import { useAppPreview } from './appPreviewApi'
import './NewProjectDialog.css'

type Setup = { gitHubOwner: string | null; penpotTeams: { id: string; name: string }[]; grafanaOrganization: number | null; grafanaStatus?: string }
type Provider = 'github' | 'penpot' | 'grafana'
type Draft = { name: string; slug: string; backend: string; frontend: string; initializeStarter: boolean; github: boolean; githubAutoSync: boolean; penpot: boolean; grafana: boolean; team: string; operation: string }
const draftKey = 'prism.new-project.setup'
const steps = ['Project details', 'Integrations', 'Summary']

/** Starts with the supported starter stack and preserves explicit choices across GitHub OAuth. */
function initialDraft(resuming: boolean, github: boolean): Draft {
  const defaults: Draft = { name: '', slug: '', backend: '.NET', frontend: 'React', initializeStarter: true,
    github, githubAutoSync: true, penpot: false, grafana: false, team: '', operation: crypto.randomUUID() }
  if (resuming) {
    try {
      const saved = sessionStorage.getItem(draftKey)
      if (saved) return { ...defaults, ...JSON.parse(saved) as Partial<Draft> }
    } catch { /* Browser storage is optional. */ }
  }
  return defaults
}

function suggestedSlug(name: string) {
  return name.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+/, '').slice(0, 80).replace(/-+$/, '')
}

/** Checks each selected provider independently so a slow service does not hide the others. */
function useSetup(provider: Provider, enabled: boolean) {
  return useQuery({ queryKey: ['new-project-setup', provider], enabled, retry: false, refetchOnWindowFocus: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Setup>(`/api/v1/projects/setup?provider=${provider}`, { signal }) })
}

const grafanaMessages: Record<string, string> = {
  TokenRequired: 'Save a service account token in Grafana settings.',
  TokenRejected: 'Grafana rejected the saved token. Replace it in Connectivity.',
  PermissionRequired: 'The saved token needs permission to create top-level folders.',
  TokenChanged: 'The saved token changed. Check permissions again.',
  Unavailable: 'Check that local Grafana is running and try again.',
}

/** Keeps both navigation and provider authorization separate from the final creation command. */
export function NewProjectDialog({ onDismiss, onCreated }: { onDismiss: () => void; onCreated: (project: DeliveryProject) => void }) {
  const { search } = useLocation()
  const navigate = useNavigate()
  const params = new URLSearchParams(search)
  const callback = params.get('repositoryAuth')
  const githubRequested = params.get('github') === '1'
  const [draft, setDraft] = useState(() => initialDraft(callback !== null, githubRequested))
  const [editingSlug, setEditingSlug] = useState(Boolean(draft.slug))
  const [step, setStep] = useState(callback !== null || githubRequested ? 1 : 0)
  const [result, setResult] = useState<DeliveryProject>()
  const integrationHeading = useRef<HTMLHeadingElement>(null)
  const summaryHeading = useRef<HTMLHeadingElement>(null)
  const nameInput = useRef<HTMLInputElement>(null)
  useEffect(() => {
    if (step === 0) nameInput.current?.focus()
    if (step === 1) integrationHeading.current?.focus()
    if (step === 2) summaryHeading.current?.focus()
  }, [step])
  const configuring = step === 1
  const github = useSetup('github', configuring && draft.github)
  const penpot = useSetup('penpot', configuring && draft.penpot)
  const grafana = useSetup('grafana', configuring && draft.grafana)
  const githubConnection = useGitHubStatus(configuring && draft.github)
  const owner = github.isSuccess ? github.data.gitHubOwner : null
  const teams = penpot.isSuccess ? penpot.data.penpotTeams : []
  const team = teams.find(item => item.id === draft.team) ?? (draft.team === '' && teams.length === 1 ? teams[0] : undefined)
  const organization = grafana.isSuccess ? grafana.data.grafanaOrganization : null
  const external = draft.github || draft.penpot || draft.grafana
  const supportsStarter = draft.backend === '.NET' && draft.frontend === 'React'
  const initializeStarter = supportsStarter && draft.initializeStarter
  const fullSetup = initializeStarter && draft.github
  const slug = draft.slug.trim().toLowerCase()
  const validIdentity = Boolean(draft.name.trim()) && /^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug)
  const blockers = [draft.github && (!owner || github.isFetching) ? 'GitHub authorization' : null,
    draft.penpot && (!team || penpot.isFetching) ? 'Penpot team' : null,
    draft.grafana && (!organization || grafana.isFetching) ? 'Grafana folder permission' : null].filter(Boolean)
  const finish = useMutation({ mutationFn: completeDeliverySetup })
  const codePublished = finish.data?.status === 'CodePublished' || result?.deliverySetup?.status === 'CodePublished'
  const preview = useAppPreview(result?.id ?? '', Boolean(result && fullSetup && codePublished))
  const previewStarting = codePublished && (preview.status.isPending || preview.active)
  const create = useMutation({ mutationFn: () => featureDeliveryRequest<DeliveryProject>('/api/v1/projects', deliveryPost({
    name: draft.name, slug, backendStack: draft.backend || null, frontendStack: draft.frontend || null,
    initializeStarter, operation: external || initializeStarter ? draft.operation : undefined,
    setup: external ? { gitHubOwner: draft.github ? owner : null, penpotTeam: draft.penpot ? team?.id : null,
       grafanaOrganization: draft.grafana ? organization : null, gitHubAutoSync: draft.github ? draft.githubAutoSync : undefined } : undefined,
  })), onSuccess: project => {
    clearDraft()
    setResult(project)
    setStep(2)
    onCreated(project)
    if (fullSetup && project.deliverySetup && project.deliverySetup.status !== 'CodePublished') finish.mutate(project)
  } })
  const authorize = useMutation({ mutationFn: async () => {
    const response = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect', deliveryPost({ createRepository: true }))
    const url = new URL(response.authorizationUrl)
    if (url.origin !== 'https://github.com' || url.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    try { sessionStorage.setItem(draftKey, JSON.stringify(draft)) } catch { /* OAuth still works without browser storage. */ }
    window.location.assign(url.href)
  } })
  const busy = create.isPending || authorize.isPending

  function clearDraft() {
    try { sessionStorage.removeItem(draftKey) } catch { /* Browser storage is optional. */ }
  }
  function update(fields: Partial<Draft>) {
    setDraft(current => ({ ...current, ...fields }))
    if (create.isError) create.reset()
  }
  function openProject(section: 'features' | 'delivery' | 'preview') {
    if (result) void navigate(`/projects/${result.id}/${section}`)
  }

  const connected = githubConnection.isSuccess && githubConnection.data.connected
  const gitHubSettings = <Link className="text-link" to="/settings/mcp?provider=github" target="_blank" rel="noopener">GitHub settings</Link>
  const loadingGitHub = github.isFetching || (githubConnection.isPending && githubConnection.isFetching)
  const checkingConnections = loadingGitHub || penpot.isFetching || grafana.isFetching

  return <CreateDialog className="new-project-dialog" title={result ? 'Project created' : 'Create a project'}
    description={result ? 'Your workspace is saved. Open any confirmed resource or continue in Prism.' : 'Set up your workspace in three short steps.'}
    submitIcon="arrow" submitLabel={result ? 'Open project' : step === 0 ? 'Continue to integrations' : 'Create project'}
    cancelLabel={result ? 'Close' : 'Cancel'} pendingLabel={authorize.isPending ? 'Opening GitHub…' : 'Creating project…'} pending={busy}
    submitDisabled={!result && (!validIdentity || (configuring && blockers.length > 0))}
    actions={result ? <>{result.starterTemplate ? <button type="button" className="button button-secondary" onClick={() => openProject('preview')}>
        <Icon name="play" /> App preview</button> : null}
        <button type="button" className="button button-secondary" onClick={() => openProject('delivery')}>Delivery settings</button></>
      : configuring ? <button type="button" className="button button-secondary" disabled={busy} onClick={() => setStep(0)}><Icon name="back" /> Back</button> : null}
    error={configuring ? create.error ?? authorize.error : null} onDismiss={() => { clearDraft(); onDismiss() }}
    onSubmit={event => {
      event.preventDefault()
      if (busy) return
      if (result) openProject('features')
      else if (validIdentity && step === 0) setStep(1)
      else if (validIdentity && blockers.length === 0) create.mutate()
    }}>
    <ol className="project-setup-steps" aria-label="Project setup progress">{steps.map((label, index) => <li key={label}
      aria-current={step === index ? 'step' : undefined} data-complete={step > index}>
      <span className="project-setup-step-number" aria-hidden="true">{step > index ? '✓' : index + 1}</span>
      <span>{label}{step > index ? <span className="visually-hidden"> completed</span> : null}</span>
    </li>)}</ol>

    {step === 0 ? <div className="project-setup-step">
      <section className="project-setup-section" aria-labelledby="project-details-heading">
        <h3 id="project-details-heading">Project identity</h3>
        <div className="field-grid">
          <div className="form-field">
            <label htmlFor="project-name">Project name</label>
            <input id="project-name" required maxLength={160} ref={nameInput} aria-describedby="project-name-note"
              value={draft.name} onChange={event => {
                const name = event.target.value
                update({ name, ...(!editingSlug ? { slug: suggestedSlug(name) } : {}) })
              }} placeholder="e.g. DishRate" />
            <small id="project-name-note">Shown in your Prism workspace.</small>
          </div>
          <div className="form-field">
            <label htmlFor="project-slug">Project slug</label>
            <input id="project-slug" required maxLength={80} aria-describedby="project-slug-note"
              value={draft.slug} onChange={event => { setEditingSlug(true); update({ slug: event.target.value }) }} placeholder="e.g. dish-rate" />
            <small id="project-slug-note">Letters, numbers, hyphens. Also the GitHub repo name.</small>
          </div>
        </div>
      </section>
      <section className="project-setup-section" aria-labelledby="project-stack-heading">
        <div className="project-setup-section-heading">
          <h3 id="project-stack-heading">Technology stack</h3>
          <p className="secondary">Change or clear these defaults as needed. Your choices carry over to Delivery settings.</p>
        </div>
        <TechnologyStackFields backend={draft.backend} frontend={draft.frontend}
          onBackend={backend => update({ backend, ...(backend === '.NET' ? {} : { initializeStarter: false }) })}
          onFrontend={frontend => update({ frontend, ...(frontend === 'React' ? {} : { initializeStarter: false }) })} />
        <div className="project-integration-card" data-selected={initializeStarter}>
          <ToggleSwitch checked={initializeStarter} disabled={!supportsStarter} describedBy="project-starter-note"
            onChange={value => update({ initializeStarter: value })}>Initialize starter app</ToggleSwitch>
          <p id="project-starter-note" className="secondary project-starter-note">{supportsStarter
            ? 'Create a minimal ASP.NET Core API and React frontend for local App preview. You can download the source from Prism.'
            : 'Select .NET and React to initialize a starter app. Other stacks can be saved without a starter.'}</p>
        </div>
      </section>
    </div> : null}

    {configuring ? <section className="project-setup-step" aria-labelledby="project-integrations-title">
      <div className="project-setup-section-heading">
        <h3 id="project-integrations-title" ref={integrationHeading} tabIndex={-1}>Project integrations</h3>
        <p className="secondary">Choose the services to set up for this project. All integrations are optional.</p>
      </div>
      {busy ? <FeatureActivity title={authorize.isPending ? 'Opening GitHub authorization' : 'Creating your project'}
        detail={authorize.isPending ? 'Prism is preparing GitHub’s consent page.'
          : external ? 'Prism is saving the project and verifying the selected integrations. Confirmed results will be shown separately.'
          : 'Prism is saving your project to the workspace.'}
        waitingHint="Keep this dialog open until Prism confirms what was created." /> : null}
      <fieldset className="project-setup-providers" aria-label="Integration options" disabled={busy}>
      <ProjectIntegrationCard provider="GitHubProjects" title="GitHub" summary="Private repository and Projects board" toggleLabel="Create private GitHub repo and board"
        selected={draft.github} onSelect={github => update({ github })}
        connection={owner || connected ? 'Connected' : undefined}
        checking={loadingGitHub}
        status={loadingGitHub ? undefined : owner ? { label: 'Ready to create', tone: 'good' }
          : { label: 'Authorization required', tone: 'warning' }}
         action={!loadingGitHub && !owner ? <>{gitHubSettings}<button className="button button-secondary" type="button" aria-busy={authorize.isPending} disabled={authorize.isPending} onClick={() => authorize.mutate()}>Authorize GitHub setup</button></> : undefined}>
        {owner ? <p className="secondary">Repository to create: <code>{owner}/{slug || 'project-slug'}</code>. The linked board becomes the active tracker.</p>
          : <p className="secondary">GitHub asks for permission to create the repository and its board.</p>}
        <ToggleSwitch checked={draft.githubAutoSync} onChange={githubAutoSync => update({ githubAutoSync })} describedBy="new-project-github-sync-note">
          Automatically sync Prism features to GitHub Projects
        </ToggleSwitch>
        <p id="new-project-github-sync-note" className="secondary">New features share their title and brief with this board. Mark done and Reopen update the linked card.</p>
        {callback && callback !== 'connected' && !owner ? <p role="status">GitHub authorization did not complete. Check the account and try again.</p> : null}
      </ProjectIntegrationCard>
      <ProjectIntegrationCard provider="PenpotLocal" title="Penpot" summary="Design space and default file for feature frames" toggleLabel="Create Penpot design space"
        selected={draft.penpot} onSelect={penpot => update({ penpot })}
        checking={penpot.isFetching}
        status={penpot.isFetching ? undefined : team ? { label: 'Ready to create', tone: 'good' }
          : { label: teams.length ? 'Choose a team' : 'Editable team required', tone: 'warning' }}
        action={!penpot.isFetching && !teams.length ? <Link className="text-link" to="/settings/mcp?provider=penpot" target="_blank" rel="noopener">Connect Penpot</Link> : undefined}>
        {teams.length ? <div className="form-field"><label htmlFor="new-project-penpot-team">Penpot team</label>
          <select id="new-project-penpot-team" value={team?.id ?? ''} onChange={event => update({ team: event.target.value })}>
            <option value="">Select an editable team</option>{teams.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}
          </select></div> : null}
      </ProjectIntegrationCard>
      <ProjectIntegrationCard provider="GrafanaLocal" title="Grafana" summary="Dashboard folder for this project" toggleLabel="Create Grafana folder"
        selected={draft.grafana} onSelect={grafana => update({ grafana })}
        checking={grafana.isFetching}
        status={grafana.isFetching ? undefined : organization ? { label: 'Ready to create', tone: 'good' }
          : { label: 'Folder access required', tone: 'warning' }}
        action={!grafana.isFetching && !organization ? <Link className="text-link" to="/settings/mcp?provider=grafana" target="_blank" rel="noopener">Grafana settings</Link> : undefined}>
        <p className="secondary">{organization ? `Organization #${organization}` : grafanaMessages[grafana.data?.grafanaStatus ?? 'Unavailable'] ?? grafanaMessages.Unavailable}</p>
      </ProjectIntegrationCard>
      <div className="project-setup-note">
        {!busy && !checkingConnections ? <p className="secondary" role="status">{!validIdentity ? 'Complete the project name and slug in Project details.' : blockers.length ? `Still required: ${blockers.join(', ')}.`
          : fullSetup ? `Complete .NET + React setup: create the selected resources, test and publish the initial app to ${owner}/${slug} on main, prepare the local runner, and start App preview. Setup does not publish a feature or PR.`
          : external ? `The selected resources${initializeStarter ? ' and local starter' : ''} will be created when you confirm.`
            : initializeStarter ? 'Create a local Prism workspace with a .NET + React starter.' : 'Continue with a local Prism workspace.'}</p> : null}
        {external ? <button className="button button-secondary" type="button" aria-busy={checkingConnections} disabled={checkingConnections || busy}
          onClick={() => {
            if (draft.github) { void github.refetch(); void githubConnection.refetch() }
            if (draft.penpot) void penpot.refetch()
            if (draft.grafana) void grafana.refetch()
          }}>{checkingConnections ? <><Spinner small /> Checking connections…</> : <><Icon name="refresh" /> Check connections</>}</button> : null}
      </div>
      </fieldset>
    </section> : null}

    {result ? <div className="project-setup-step">
      <section className="project-setup-section" aria-labelledby="project-summary-heading">
        <h3 id="project-summary-heading" ref={summaryHeading} tabIndex={-1}>{result.name}</h3>
        <dl className="project-setup-summary">
          <div><dt>Project slug</dt><dd><code>{result.slug}</code></dd></div>
          <div><dt>Backend</dt><dd>{result.backendStack || 'Not configured'}</dd></div>
          <div><dt>Frontend</dt><dd>{result.frontendStack || 'Not configured'}</dd></div>
          <div><dt>Delivery repository</dt><dd>{result.gitHubRepository ? <code>{result.gitHubRepository}</code> : 'Not configured'}</dd></div>
        </dl>
        {finish.isPending ? <FeatureActivity title="Preparing the local runner and starter"
          detail="Prism verifies the repository, builds and tests the starter in Podman, then publishes the initial code."
          waitingHint="Your project is saved. Keep this dialog open to see whether the starter was published." />
          : fullSetup ? <div className="notice">
            {codePublished ? <>
              <p>The initial code is confirmed on GitHub.</p>
              {previewStarting ? <BusyStatus>{preview.data?.message ?? 'Checking whether App preview is starting…'}</BusyStatus>
                : <p role="status">{preview.appUrl ? 'App preview is ready.' : preview.data?.message ?? 'Open App preview to check the runtime.'}</p>}
              <Link className="text-link" to={`/projects/${result.id}/features/new`}>New feature</Link>
            </> : <>
              <p role="status">{finish.data?.message ?? 'Delivery setup is incomplete. Your project and confirmed integrations are saved.'}</p>
              {finish.error ? <p role="alert">{finish.error.message}</p> : null}
              <Link className="text-link" to={`/projects/${result.id}/details`}>Open delivery setup</Link>
            </>}
          </div> : result.starterTemplate ? <p className="notice">Your .NET + React starter is initialized. Open <strong>App preview</strong> to run it or download the source.</p> : null}
      </section>
      <ProjectSetupLinks project={result} canRecheck inline onUpdated={setResult} />
    </div> : null}
  </CreateDialog>
}
