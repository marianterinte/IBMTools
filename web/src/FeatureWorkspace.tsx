// Spec: Documentation/dev-prism-ai-specs/03_UI_UX_SPEC.md (local Feature Explorer).
// Opens local feature records and their verified delivery, with current state for linked GitHub artifacts.
import { useQuery } from '@tanstack/react-query'
import { type FormEvent, useState } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router'
import { DecisionHighlights, DecisionMemory } from './DecisionMemory'
import { FeatureCollaboration } from './FeatureCollaboration'
import { FeatureDeleteDialog } from './FeatureDeleteDialog'
import { FeatureBoardLinks } from './FeatureBoardLinks'
import { FeatureBriefPublication } from './FeatureBriefPublication'
import { useDesignProviders } from './mcpConnectionStatus'
import { McpProviderIcon } from './McpProviderIcon'
import { FeatureBrief, FeatureDeliveryView } from './FeatureDeliveryView'
import { FeatureDesign, FeatureIssue } from './FeatureSourceDetails'
import { useFeatureDelivery } from './featureDeliveryApi'
import { IssueDelivery } from './IssueDelivery'
import { ProjectBoard, ProjectTrackerSettings } from './ProjectBoard'
import { OpenPullRequests } from './OpenPullRequests'
import { useTrackerSettings } from './projectTrackerApi'
import { Badge, ContextCard, EmptyState, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

import { kindLabel, registryParams, type Feature, type RegistryFilter, type RegistryPage } from './featureRegistry'

/** Reads the feature API without treating failures as empty project content. */
async function requestFeature<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, { cache: 'no-store', ...init })
  if (response.status === 404) throw new Error('Feature unavailable.')
  if (response.status === 400) throw new Error('Enter a search term of at most 120 characters.')
  if (!response.ok) throw new Error('Local feature data is unavailable.')
  return response.json()
}

/** Opens the project board, tracker settings, local registry, or a feature detail. */
export function FeatureWorkspace({ projectId, featureId, canManage }: {
  projectId: string; featureId?: string; canManage: boolean
}) {
  const page = `/projects/${projectId}/features`
  const tracker = useTrackerSettings(projectId)
  const api = `/api/v1${page}`
  const [params] = useSearchParams()
  const view = params.get('view')
  if (featureId) return <FeatureDetail key={`${projectId}:${featureId}`} projectId={projectId} featureId={featureId} page={page} api={api} canManage={canManage} prismOnly={tracker.isSuccess && !tracker.data.active} />
  if (view === 'pulls') return <OpenPullRequests key={projectId} projectId={projectId} page={page} />
  if (view === 'tracker' && canManage) return <>
    <PageIntro eyebrow="Project / Features" title="Active tracker" description="Choose the source for this project's board." />
    <Link className="button button-secondary" to={page}><Icon name="back" /> Features</Link>
    <ProjectTrackerSettings key={projectId} projectId={projectId} />
  </>
  if (view === 'prism' || (tracker.isSuccess && !tracker.data.active))
    return <FeatureListView key={projectId} projectId={projectId} page={page} api={api} canManage={canManage} showBoard={Boolean(tracker.data?.active)} />
  const source = tracker.data?.active
  return <>
    <PageIntro eyebrow="Project / Features" title="Features" description={source ? 'Work and status come from your active tracker. Open a linked feature for its details and decisions in Prism.' : 'See work and status from the active project tracker.'}
      action={<div className="button-row">
          {canManage ? <FeatureEntryActions page={page} projectId={projectId} /> : null}
         {source?.provider === 'GitHubProjects' ? <Link className="button button-secondary" to={`${page}?view=pulls`}>Open pull requests</Link> : null}
        {source ? <a className="button button-secondary" href={source.sourceUrl} target="_blank" rel="noreferrer">{source.provider === 'GitHubProjects' ? 'Open GitHub board' : 'Open Azure DevOps'}</a> : null}
        <Link className="button button-secondary" to={`${page}?view=prism`}>Prism features</Link>
        {canManage ? <Link className="button button-secondary" to={`${page}?view=tracker`}><Icon name="plug" /> Tracker settings</Link> : null}
      </div>} />
    <ProjectBoard key={projectId} projectId={projectId} canManage={canManage} />
  </>
}

/** Keeps design and delivery entry points together on the board and local registry. */
function FeatureEntryActions({ page, projectId }: { page: string; projectId: string }) {
  const { search } = useLocation()
  const providers = useDesignProviders(projectId)
  const connected = providers.filter(item => item.connected)
  return <>
    <Link className="button button-primary" to={`${page}/new`} state={{ featureListSearch: search }}><Icon name="plus" /> New feature</Link>
    <span className="design-entry"><Link className="button button-secondary" to={`${page}/design`} state={{ featureListSearch: search }}><Icon name="layers" /> Design feature</Link>
      <span className="design-providers" role="group" aria-label="Design provider connections">
        {(connected.length ? connected : providers).map(item => {
          const status = item.connected ? 'Connected' : 'Not verified'
          const detail = item.connected ? item.id === 'PenpotLocal' ? 'Penpot API account verified. The editor MCP connection is checked separately.'
            : 'Read connection verified.' : 'Connection not verified.'
          return <Link key={item.id} className="design-provider" data-connected={item.connected} title={`${item.name}: ${status}. ${detail}`} aria-label={`${item.name}: ${status}`}
            to={`/projects/${projectId}/connections?settings=1&provider=${item.provider}`}>
            <span className="design-provider-mark" aria-hidden="true"><McpProviderIcon provider={item.id} />
              <span className="connection-led" /></span>
            <span>{status}</span>
          </Link>
        })}
      </span></span>
  </>
}

/** Lists the PostgreSQL registry and provides explicitly confirmed work item actions. */
function FeatureListView({ projectId, page, api, showBoard, canManage }: {
  projectId: string; page: string; api: string; showBoard: boolean; canManage: boolean
}) {
  const [params, setParams] = useSearchParams()
  const search = params.get('search') ?? ''
  const selectedKind = params.get('kind')
  const kind = selectedKind === 'feature' || selectedKind === 'user-story' ? selectedKind : null
  const after = params.get('after')
  const filter: RegistryFilter = { search, kind }
  const [deleting, setDeleting] = useState<Feature>()
  const [deleted, setDeleted] = useState<string>()
  const key = ['project', projectId, 'features'] as const
  const features = useQuery({
    queryKey: [...key, 'list', search, kind, after],
    queryFn: ({ signal }) => requestFeature<RegistryPage>(`${api}?${registryParams(filter, after)}`, { signal }),
  })

  /** Keeps search and pagination inside the Prism registry, including when a remote tracker is active. */
  function showLocal(next: URLSearchParams) {
    if (params.get('view') === 'prism') next.set('view', 'prism')
    setParams(next)
  }

  /** Searches only on form submission, avoiding requests for incomplete input. */
  function find(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    const value = data.get('kind')
    showLocal(registryParams({ search: String(data.get('search') ?? '').trim(),
      kind: value === 'feature' || value === 'user-story' ? value : null }))
  }

  const base = `/projects/${projectId}`
  const count = features.data?.items.length ?? 0
  const countLabel = count === 1 ? 'item on this page' : 'items on this page'
  return (
    <>
      <PageIntro eyebrow="Project / Features" title="Features" description="Manage Prism work items independently of your remote tracker."
        action={<div className="button-row">{canManage ? <FeatureEntryActions page={page} projectId={projectId} /> : null}
        {showBoard ? <Link className="button button-secondary" to={page}>Back to tracker</Link> : null}
        {canManage ? <Link className="button button-secondary" to={`${page}?view=tracker`}><Icon name="plug" /> Tracker settings</Link> : null}</div>} />
      <WorkspaceColumns context={<>
        <ContextCard title="Decision memory" icon="book"><p>Open a feature to draft an operator decision, review its exact wording, and approve it locally.</p></ContextCard>
        <ContextCard title="Project activity" icon="history"><p>Review any attempts recorded in this project's local sync journal.</p><Link className="text-link" to={`${base}/sync`}>View sync history <Icon name="arrow" /></Link></ContextCard>
      </>}>
        <section className="panel" aria-labelledby="feature-list-title">
          <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="feature-list-title">Prism features</h2><p>Features and user stories stored in this workspace’s PostgreSQL database, not in your browser.</p></div>
            {features.isSuccess ? <Badge tone="accent">{count} {countLabel}</Badge> : null}
          </div>
          <form key={`${search}:${kind ?? ''}`} className="search-form button-row" role="search" aria-label="Find Prism features" onSubmit={find}>
            <div className="search-input"><Icon name="search" /><label className="visually-hidden" htmlFor="feature-search">Search by name, key or description</label><input id="feature-search" type="search" name="search" maxLength={120} defaultValue={search} placeholder="Search by name, key or description" /></div>
            <label className="visually-hidden" htmlFor="feature-kind">Item type</label><select id="feature-kind" name="kind" defaultValue={kind ?? ''}>
              <option value="">All types</option><option value="feature">Feature</option><option value="user-story">User Story</option>
            </select>
            <button className="button button-secondary" type="submit">Search</button>
          </form>
          {features.isPending ? <p role="status">Loading features…</p> : null}
          {features.isError ? <p className="notice error" role="alert">{features.error.message}</p> : null}
          {deleted ? <p className="notice" role="status">{deleted} was deleted from Prism.</p> : null}
          {features.isSuccess && features.data.items.length === 0 ? <EmptyState title={search || kind || after ? 'No matching work items on this page' : 'No Prism work items yet'}>{after ? 'Return to the first page.' : search || kind ? 'Try a different filter.' : 'Open New feature to save a record or plan implementation.'}</EmptyState> : null}
          {features.isSuccess && features.data.items.length > 0 ? <ul className="entity-list" aria-label="Prism features">
            {features.data.items.map((feature) => <li className="feature-registry-row" key={feature.id}>
              <Link className="entity-link" to={`${page}/${feature.id}`}><span className="icon-tile"><Icon name="layers" /></span><span className="entity-label"><strong>{feature.name}</strong><small>{kindLabel(feature.kind)} · {feature.key}</small></span><Icon name="chevron" /></Link>
              {canManage ? <button type="button" className="button button-secondary" aria-haspopup="dialog"
                aria-label={`Delete ${feature.kind === 'user-story' ? 'user story' : 'feature'}: ${feature.name}`}
                onClick={event => { event.currentTarget.focus(); setDeleted(undefined); setDeleting(feature) }}>Delete</button> : null}
            </li>)}
          </ul> : null}
          {after || features.data?.nextCursor ? <nav className="button-row" aria-label="Registry pages">
            {after ? <button type="button" className="button button-secondary" onClick={() => showLocal(registryParams(filter))}>First page</button> : null}
            {features.data?.nextCursor ? <button type="button" className="button button-secondary" onClick={() => showLocal(registryParams(filter, features.data?.nextCursor))}>Next page</button> : null}
          </nav> : null}
        </section>
      </WorkspaceColumns>
      {deleting ? <FeatureDeleteDialog projectId={projectId} item={deleting} onDismiss={() => setDeleting(undefined)}
        onDeleted={() => { setDeleted(deleting.name); setDeleting(undefined) }} /> : null}
    </>
  )
}

/** Opens a persisted feature and distinguishes missing import support from an empty source. */
function FeatureDetail({ projectId, featureId, page, api, prismOnly, canManage }: {
  projectId: string; featureId: string; page: string; api: string; prismOnly: boolean; canManage: boolean
}) {
  const feature = useQuery({
    queryKey: ['project', projectId, 'features', 'detail', featureId],
    queryFn: ({ signal }) => requestFeature<Feature>(`${api}/${encodeURIComponent(featureId)}`, { signal }),
  })
  const featureData = feature.isSuccess ? feature.data : undefined
  const navigate = useNavigate()
  const [deleting, setDeleting] = useState<Feature>()
  const delivery = useFeatureDelivery(projectId, featureId)
  const [params] = useSearchParams()
  const { state } = useLocation()
  const selectedTab = params.get('tab')
  const isBrief = delivery.data?.state.startsWith('Brief') ?? false
  const awaitingReconciliation = delivery.data?.manualBrief && ['BriefWriteStarted', 'IssueUnconfirmed'].includes(delivery.data.publication?.status ?? '')
  const deliveryTab = Boolean(delivery.data && !delivery.data.state.startsWith('Brief'))
    && (selectedTab === 'delivery' || (!selectedTab && Boolean(delivery.data?.publication?.pullRequest)))
  const designTab = delivery.data?.hasDesign && params.get('tab') === 'design'
  return (
    <>
      <PageIntro eyebrow="Project / Features / Detail" title={featureData?.name ?? 'Feature details'} description="Feature brief, linked sources and decisions."
        action={<div className="button-row">
          {featureData ? <Link className="button button-secondary" to={`/projects/${projectId}/chat?feature=${featureId}`}><Icon name="chat" /> Ask about this feature</Link> : null}
          {delivery.data?.state.startsWith('Brief') && delivery.data.publication?.issueUrl ? <a className="text-link" href={delivery.data.publication.issueUrl} target="_blank" rel="noreferrer">Open original issue</a> : null}
          {canManage && isBrief && !awaitingReconciliation ? <Link className="button button-primary" to={`${page}/new?brief=${featureId}`}>Implement feature <Icon name="arrow" /></Link> : null}
          {delivery.data && !delivery.data.state.startsWith('Brief') && !deliveryTab ? <Link className={`button ${delivery.data.state === 'ReadyToPublish' ? 'button-primary' : 'button-secondary'}`} to={`${page}/${featureId}?tab=delivery`}>{delivery.data.state === 'ReadyToPublish' ? 'Review delivery' : 'View delivery'}</Link> : null}
          {canManage && deliveryTab ? <Link className="button button-secondary" to={`${page}/new`}><Icon name="plus" /> New feature</Link> : null}
          {canManage && featureData && !delivery.data?.manualBrief ? <button type="button" className="button button-secondary" aria-haspopup="dialog"
            onClick={event => { event.currentTarget.focus(); setDeleting(featureData) }}>Delete {featureData.kind === 'user-story' ? 'user story' : 'feature'}</button> : null}
          <Link className="button button-secondary" to={delivery.data?.manualBrief && isBrief ? `${page}?view=prism` : page}><Icon name="back" /> Features</Link>
        </div>} />
      <WorkspaceColumns context={<>
        {featureData ? <>
          <ContextCard title="Feature record" icon="layers"><dl className="record-fields"><div><dt>Type</dt><dd>{kindLabel(featureData.kind)}</dd></div><div><dt>Key</dt><dd>{featureData.key}</dd></div><div><dt>Local revision</dt><dd>{featureData.version}</dd></div></dl></ContextCard>
          <DecisionHighlights projectId={projectId} featureId={featureId} />
        </> : null}
      </>}>
        {feature.isPending ? <p className="panel" role="status">Loading feature…</p> : null}
        {feature.isError ? <p className="notice error" role="alert">{feature.error.message}</p> : null}
        {delivery.error ? <p className="notice error" role="alert">{delivery.error.message} <button type="button" className="button button-secondary" onClick={() => void delivery.refetch()}>Retry loading delivery</button></p> : null}
        {featureData ? <>
          {delivery.data && (!isBrief || delivery.data.hasDesign) ? <nav className="explorer-views" aria-label="Feature views">
            <Link className={`button ${deliveryTab || designTab ? 'button-secondary' : 'button-primary'}`} aria-current={!deliveryTab && !designTab ? 'page' : undefined} to={`${page}/${featureId}?tab=overview`}>Overview</Link>
            {!isBrief ? <Link className={`button ${deliveryTab ? 'button-primary' : 'button-secondary'}`} aria-current={deliveryTab ? 'page' : undefined} to={`${page}/${featureId}?tab=delivery`}>Delivery</Link> : null}
            {delivery.data.hasDesign ? <Link className={`button ${designTab ? 'button-primary' : 'button-secondary'}`} aria-current={designTab ? 'page' : undefined} to={`${page}/${featureId}?tab=design`}>Design</Link> : null}
          </nav> : null}
          {deliveryTab && delivery.data ? <FeatureDeliveryView key={featureId} projectId={projectId} featureId={featureId} delivery={delivery.data} canManage={canManage} /> : designTab ? <FeatureDesign key={featureId} projectId={projectId} featureId={featureId} canManage={canManage} /> : <>
            <section className="panel" aria-labelledby="feature-overview-title">
              <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="feature-overview-title">{isBrief ? 'Feature brief' : 'Feature overview'}</h2><p>Stored in this workspace.</p></div><Badge tone="accent">{isBrief ? 'Saved brief' : 'Local record'}</Badge></div>
              {isBrief && state?.featureBriefSaved ? <p className="notice" role="status">Brief saved in Prism. No implementation was started.</p> : null}
              {delivery.data ? <FeatureBrief delivery={delivery.data} /> : <>
                <p className="record-text">{featureData.description || 'No description has been recorded.'}</p>
                {canManage && prismOnly && delivery.isSuccess ? <IssueDelivery key={featureId} item={featureData} projectId={projectId} /> : null}
              </>}
               {canManage && isBrief && delivery.data?.manualBrief ? <FeatureBriefPublication projectId={projectId} featureId={featureId} delivery={delivery.data}
                 openReview={state?.reviewBriefPublication === true} /> : null}
              {awaitingReconciliation ? <p className="notice">Reconcile the earlier GitHub attempt before preparing implementation.</p> : null}
              {isBrief && delivery.data?.publication?.issueUrl ? <FeatureIssue projectId={projectId} featureId={featureId} /> : null}
              {delivery.data?.state === 'BriefPending' && !delivery.data.manualBrief ? <p className="notice">{delivery.data.publication?.message ?? 'The earlier issue publication was not confirmed.'} Open the wizard to continue with this feature; publication will verify the existing issue separately.</p> : null}
            </section>
            <FeatureBoardLinks key={`board-links-${featureId}`} projectId={projectId} featureId={featureId} canManage={canManage} />
            <DecisionMemory key={featureId} projectId={projectId} featureId={featureId} canManage={canManage} />
            <FeatureCollaboration projectId={projectId} featureId={featureId} />
          </>}
        </> : null}
      </WorkspaceColumns>
      {deleting ? <FeatureDeleteDialog projectId={projectId} item={deleting} onDismiss={() => setDeleting(undefined)}
        onDeleted={() => navigate(prismOnly ? page : `${page}?view=prism`, { replace: true })} /> : null}
    </>
  )
}
