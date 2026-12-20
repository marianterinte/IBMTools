// Spec: 03_UI_UX_SPEC and Documentation V2.0/01-workspace.md. Local registry search, pagination and lifecycle controls.
import { type FormEvent, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { FeatureEntryActions } from './FeatureEntryActions'
import { FeatureLifecycleActions, FeatureLifecycleDialog, FeatureStatus, type LifecycleAction } from './FeatureLifecycle'
import { useFeatureList } from './featureRegistryApi'
import { kindLabel, registryParams, type Feature, type RegistryFilter, type RegistryStatus } from './featureRegistry'
import { Badge, ContextCard, EmptyState, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

/** Lists the PostgreSQL registry and provides explicitly confirmed work item actions. */
export function FeatureListView({ projectId, page, showBoard, canManage }: {
  projectId: string; page: string; showBoard: boolean; canManage: boolean
}) {
  const [params, setParams] = useSearchParams()
  const search = params.get('search') ?? ''
  const selectedKind = params.get('kind')
  const kind = selectedKind === 'feature' || selectedKind === 'user-story' ? selectedKind : null
  const after = params.get('after')
  const selectedStatus = params.get('status')
  const status: RegistryStatus | undefined = selectedStatus === 'open' || selectedStatus === 'done' || selectedStatus === 'archived' ? selectedStatus : undefined
  const mine = params.get('mine') === 'true'
  const filter: RegistryFilter = { search, kind, status, mine }
  const [changing, setChanging] = useState<{ item: Feature; action: LifecycleAction }>()
  const features = useFeatureList(projectId, filter, after)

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
    showLocal(registryParams({ search: String(data.get('search') ?? '').trim(), status, mine,
      kind: value === 'feature' || value === 'user-story' ? value : null }))
  }

  const base = `/projects/${projectId}`
  const count = features.data?.items.length ?? 0
  const countLabel = count === 1 ? 'item on this page' : 'items on this page'
  return (
    <>
      <PageIntro eyebrow="Project / Features" title="Features" description="Manage Prism work items independently of your remote tracker."
        action={<div className="button-row"><FeatureEntryActions page={page} projectId={projectId} canManage={canManage} />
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
          <nav className="button-row" aria-label="Registry status">
            {([['All current', undefined], ['Open', 'open'], ['Done', 'done'], ['Archived', 'archived']] as const).map(([label, value]) =>
              <button key={label} type="button" className={`button ${status === value ? 'button-primary' : 'button-secondary'}`}
                 aria-pressed={status === value} onClick={() => showLocal(registryParams({ ...filter, status: value }))}>{label}</button>)}
            <button type="button" className={`button ${mine ? 'button-primary' : 'button-secondary'}`} aria-pressed={mine}
              onClick={() => showLocal(registryParams({ ...filter, mine: !mine }))}>My proposals</button>
          </nav>
          <form key={`${search}:${kind ?? ''}`} className="search-form button-row" role="search" aria-label="Find Prism features" onSubmit={find}>
            <div className="search-input"><Icon name="search" /><label className="visually-hidden" htmlFor="feature-search">Search by name, key or description</label><input id="feature-search" type="search" name="search" maxLength={120} defaultValue={search} placeholder="Search by name, key or description" /></div>
            <label className="visually-hidden" htmlFor="feature-kind">Item type</label><select id="feature-kind" name="kind" defaultValue={kind ?? ''}>
              <option value="">All types</option><option value="feature">Feature</option><option value="user-story">User Story</option>
            </select>
            <button className="button button-secondary" type="submit">Search</button>
          </form>
          {features.isPending ? <p role="status">Loading features…</p> : null}
          {features.isError ? <p className="notice error" role="alert">{features.error.message}</p> : null}
          {features.isSuccess && features.data.items.length === 0 ? <EmptyState title={search || kind || after || status ? 'No matching work items on this page' : 'No Prism work items yet'}>{after ? 'Return to the first page.' : search || kind || status ? 'Try a different filter.' : 'Open New feature to save a record or plan implementation.'}</EmptyState> : null}
          {features.isSuccess && features.data.items.length > 0 ? <ul className="entity-list" aria-label="Prism features">
            {features.data.items.map((feature) => <li className="feature-registry-row" key={feature.id}>
               <Link className="entity-link" to={`${page}/${feature.id}`} state={{ featureListSearch: params.toString() }}><span className="icon-tile"><Icon name="layers" /></span><span className="entity-label"><strong>{feature.name}</strong><small>{kindLabel(feature.kind)} · {feature.key}</small></span><Icon name="chevron" /></Link>
              <div className="button-row"><FeatureStatus item={feature} />
                {canManage ? <FeatureLifecycleActions item={feature} onAction={action => setChanging({ item: feature, action })} /> : null}</div>
            </li>)}
          </ul> : null}
          {after || features.data?.nextCursor ? <nav className="button-row" aria-label="Registry pages">
            {after ? <button type="button" className="button button-secondary" onClick={() => showLocal(registryParams(filter))}>First page</button> : null}
            {features.data?.nextCursor ? <button type="button" className="button button-secondary" onClick={() => showLocal(registryParams(filter, features.data?.nextCursor))}>Next page</button> : null}
          </nav> : null}
        </section>
      </WorkspaceColumns>
      {changing ? <FeatureLifecycleDialog projectId={projectId} {...changing} onDismiss={() => setChanging(undefined)}
        onChanged={() => setChanging(undefined)} /> : null}
    </>
  )
}
