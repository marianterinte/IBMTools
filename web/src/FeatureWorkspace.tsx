// Spec: Documentation/dev-prism-ai-specs/03_UI_UX_SPEC.md (local Feature Explorer).
// Opens local feature records and their verified delivery, with explicit reads for linked provider content.
import { useQuery } from '@tanstack/react-query'
import { type FormEvent, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { DecisionHighlights, DecisionMemory } from './DecisionMemory'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { FeatureBoardLinks } from './FeatureBoardLinks'
import { FeatureBrief, FeatureDeliveryView } from './FeatureDeliveryView'
import { FeatureDesign, FeatureIssue } from './FeatureSourceDetails'
import { useFeatureDelivery, useFeatureWizard } from './featureDeliveryApi'
import { IssueDelivery } from './IssueDelivery'
import { ProjectBoard, ProjectTrackerSettings } from './ProjectBoard'
import { useTrackerSettings } from './projectTrackerApi'
import { Badge, ContextCard, EmptyState, Icon, PageIntro, SourceContext, WorkspaceColumns } from './WorkspaceUi'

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
export function FeatureWorkspace({ projectId, featureId }: {
  projectId: string; featureId?: string
}) {
  const page = `/projects/${projectId}/features`
  const wizard = useFeatureWizard(projectId)
  const tracker = useTrackerSettings(projectId)
  const api = `/api/v1${page}`
  const [params] = useSearchParams()
  const view = params.get('view')
  if (featureId) return <FeatureDetail projectId={projectId} featureId={featureId} page={page} api={api} prismOnly={tracker.isSuccess && !tracker.data.active} />
  if (view === 'tracker') return <>
    <PageIntro eyebrow="Project / Features" title="Active tracker" description="Choose the source for this project's board." />
    <Link className="button button-secondary" to={page}><Icon name="back" /> Features</Link>
    <ProjectTrackerSettings key={projectId} projectId={projectId} />
  </>
  if (tracker.isSuccess && !tracker.data.active) return <FeatureListView key={projectId} projectId={projectId} page={page} api={api} />
  const source = tracker.data?.active
  return <>
    <PageIntro eyebrow="Project / Features" title="Features" description={source ? 'Work and status come from your active tracker. Open a linked feature for its details and decisions in Prism.' : 'See work and status from the active project tracker.'}
      action={<div className="button-row">
        {source ? <a className="button button-secondary" href={source.sourceUrl} target="_blank" rel="noreferrer">{source.provider === 'GitHubProjects' ? 'Open GitHub board' : 'Open Azure DevOps'}</a> : null}
        {source?.provider === 'GitHubProjects' && wizard.data?.enabled ? <Link className="button button-primary" to={`${page}/new`}><Icon name="plus" /> New feature</Link> : null}
        <Link className="button button-secondary" to={`${page}?view=tracker`}><Icon name="plug" /> Tracker settings</Link>
      </div>} />
    <ProjectBoard key={projectId} projectId={projectId} />
  </>
}

/** Lists the requested page of features and accepts an explicit local create request. */
function FeatureListView({ projectId, page, api }: {
  projectId: string; page: string; api: string
}) {
  const [params, setParams] = useSearchParams()
  const search = params.get('search') ?? ''
  const selectedKind = params.get('kind')
  const kind = selectedKind === 'feature' || selectedKind === 'user-story' ? selectedKind : null
  const after = params.get('after')
  const filter: RegistryFilter = { search, kind }
  const [creating, setCreating] = useState(false)
  const key = ['project', projectId, 'features'] as const
  const features = useQuery({
    queryKey: [...key, 'list', search, kind, after],
    queryFn: ({ signal }) => requestFeature<RegistryPage>(`${api}?${registryParams(filter, after)}`, { signal }),
  })

  function showLocal(params: URLSearchParams) {
    setParams(params)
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
      <PageIntro eyebrow="Project / Features" title="Features" description="This project tracks its features in Prism. You can connect a tracker in settings." hero
        action={<div className="button-row"><Link className="button button-secondary" to={`${page}?view=tracker`}><Icon name="plug" /> Tracker settings</Link>
        <button type="button" className="button button-primary" aria-haspopup="dialog" onClick={(event) => {
          event.currentTarget.focus()
          setCreating(true)
        }}><Icon name="plus" /> New feature</button></div>} />
      <WorkspaceColumns context={<>
        <SourceContext connectionPath={`${base}/connections`} />
        <ContextCard title="Decision memory" icon="book"><p>Open a feature to draft an operator decision, review its exact wording, and approve it locally.</p></ContextCard>
        <ContextCard title="Project activity" icon="history"><p>Review any attempts recorded in this project's local sync journal.</p><Link className="text-link" to={`${base}/sync`}>View sync history <Icon name="arrow" /></Link></ContextCard>
      </>}>
        <section className="panel" aria-labelledby="feature-list-title">
          <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="feature-list-title">Local features</h2><p>Features and user stories saved in this project.</p></div>
            {features.isSuccess ? <Badge tone="accent">{count} {countLabel}</Badge> : null}
          </div>
          <form key={`${search}:${kind ?? ''}`} className="search-form button-row" role="search" aria-label="Find local features" onSubmit={find}>
            <div className="search-input"><Icon name="search" /><label className="visually-hidden" htmlFor="feature-search">Search by name, key or description</label><input id="feature-search" type="search" name="search" maxLength={120} defaultValue={search} placeholder="Search by name, key or description" /></div>
            <label className="visually-hidden" htmlFor="feature-kind">Item type</label><select id="feature-kind" name="kind" defaultValue={kind ?? ''}>
              <option value="">All types</option><option value="feature">Feature</option><option value="user-story">User Story</option>
            </select>
            <button className="button button-secondary" type="submit">Search</button>
          </form>
          {features.isPending ? <p role="status">Loading features…</p> : null}
          {features.isError ? <p className="notice error" role="alert">{features.error.message}</p> : null}
          {features.isSuccess && features.data.items.length === 0 ? <EmptyState title={search ? 'No matching features' : 'No local features yet'}>{search ? 'Try a different name or key.' : 'Select New feature to start recording its decisions.'}</EmptyState> : null}
          {features.isSuccess && features.data.items.length > 0 ? <ul className="entity-list" aria-label="Local features">
            {features.data.items.map((feature) => <li key={feature.id}>
              <Link className="entity-link" to={`${page}/${feature.id}`}><span className="icon-tile"><Icon name="layers" /></span><span className="entity-label"><strong>{feature.name}</strong><small>{kindLabel(feature.kind)} · {feature.key}</small></span><Icon name="chevron" /></Link>
            </li>)}
          </ul> : null}
          {after || features.data?.nextCursor ? <nav className="button-row" aria-label="Registry pages">
            {after ? <button type="button" className="button button-secondary" onClick={() => showLocal(registryParams(filter))}>First page</button> : null}
            {features.data?.nextCursor ? <button type="button" className="button button-secondary" onClick={() => showLocal(registryParams(filter, features.data?.nextCursor))}>Next page</button> : null}
          </nav> : null}
        </section>
      </WorkspaceColumns>
      {creating ? <FeatureCreateDialog projectId={projectId} onDismiss={() => setCreating(false)} /> : null}
    </>
  )
}

/** Opens a persisted feature and distinguishes missing import support from an empty source. */
function FeatureDetail({ projectId, featureId, page, api, prismOnly }: {
  projectId: string; featureId: string; page: string; api: string; prismOnly: boolean
}) {
  const feature = useQuery({
    queryKey: ['project', projectId, 'features', 'detail', featureId],
    queryFn: ({ signal }) => requestFeature<Feature>(`${api}/${encodeURIComponent(featureId)}`, { signal }),
  })
  const featureData = feature.isSuccess ? feature.data : undefined
  const delivery = useFeatureDelivery(projectId, featureId)
  const [params] = useSearchParams()
  const deliveryTab = Boolean(delivery.data && !delivery.data.state.startsWith('Brief')) && params.get('tab') === 'delivery'
  const designTab = delivery.data?.hasDesign && params.get('tab') === 'design'
  return (
    <>
      <PageIntro eyebrow="Project / Features / Detail" title={featureData?.name ?? 'Feature details'} description="Feature brief, linked sources and decisions."
        action={<div className="button-row">
          {delivery.data?.publication?.issueUrl ? <a className="button button-primary" href={delivery.data.publication.issueUrl} target="_blank" rel="noreferrer">Open GitHub issue</a> : null}
          {delivery.data?.state === 'BriefPublished' ? <Link className="button button-secondary" to={`${page}/new?brief=${featureId}`}>Implement feature</Link> : null}
          {delivery.data && !delivery.data.state.startsWith('Brief') && !deliveryTab ? <Link className="button button-secondary" to={`${page}/${featureId}?tab=delivery`}>{delivery.data.state === 'ReadyToPublish' ? 'Review delivery' : 'View delivery'}</Link> : null}
          <Link className="button button-secondary" to={page}><Icon name="back" /> Features</Link>
        </div>} />
      <WorkspaceColumns context={<>
        {featureData ? <>
          <ContextCard title="Feature record" icon="layers"><dl className="record-fields"><div><dt>Type</dt><dd>{kindLabel(featureData.kind)}</dd></div><div><dt>Key</dt><dd>{featureData.key}</dd></div><div><dt>Local revision</dt><dd>{featureData.version}</dd></div></dl></ContextCard>
          <DecisionHighlights projectId={projectId} featureId={featureId} />
        </> : null}
        <SourceContext connectionPath={`/projects/${projectId}/connections`} />
      </>}>
        {feature.isPending ? <p className="panel" role="status">Loading feature…</p> : null}
        {feature.isError ? <p className="notice error" role="alert">{feature.error.message}</p> : null}
        {delivery.error ? <p className="notice error" role="alert">{delivery.error.message}</p> : null}
        {featureData ? <>
          {delivery.data && !delivery.data.state.startsWith('Brief') ? <nav className="explorer-views" aria-label="Feature views">
            <Link className={`button ${deliveryTab || designTab ? 'button-secondary' : 'button-primary'}`} aria-current={!deliveryTab && !designTab ? 'page' : undefined} to={`${page}/${featureId}`}>Overview</Link>
            <Link className={`button ${deliveryTab ? 'button-primary' : 'button-secondary'}`} aria-current={deliveryTab ? 'page' : undefined} to={`${page}/${featureId}?tab=delivery`}>Delivery</Link>
            {delivery.data.hasDesign ? <Link className={`button ${designTab ? 'button-primary' : 'button-secondary'}`} aria-current={designTab ? 'page' : undefined} to={`${page}/${featureId}?tab=design`}>Design</Link> : null}
          </nav> : null}
          {deliveryTab && delivery.data ? <FeatureDeliveryView key={featureId} projectId={projectId} featureId={featureId} delivery={delivery.data} /> : designTab ? <FeatureDesign key={featureId} projectId={projectId} featureId={featureId} /> : <>
            <section className="panel" aria-labelledby="feature-overview-title">
              <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="feature-overview-title">Feature overview</h2><p>Stored in this workspace.</p></div><Badge tone="accent">Local record</Badge></div>
              {delivery.data ? <FeatureBrief delivery={delivery.data} /> : <>
                <p className="record-text">{featureData.description || 'No description has been recorded.'}</p>
                {prismOnly && delivery.isSuccess ? <IssueDelivery key={featureId} item={featureData} projectId={projectId} /> : null}
              </>}
              {delivery.data?.state.startsWith('Brief') && delivery.data.publication?.issueUrl ? <FeatureIssue projectId={projectId} featureId={featureId} /> : null}
              {delivery.data?.state === 'BriefPending' ? <p className="notice">{delivery.data.publication?.message ?? 'GitHub publication is pending.'} <Link to={`/projects/${projectId}/chat`}>Return to Ask Prism</Link></p> : null}
            </section>
            <FeatureBoardLinks key={`board-links-${featureId}`} projectId={projectId} featureId={featureId} />
            <DecisionMemory key={featureId} projectId={projectId} featureId={featureId} />
          </>}
        </> : null}
      </WorkspaceColumns>
    </>
  )
}
