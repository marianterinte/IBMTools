// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. Reviews associations without writing to the tracker.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router'
import { featureLinksKey, saveBoardLink } from './boardLinkApi'
import { CreateDialog, Icon } from './WorkspaceUi'
import { kindLabel, registryParams, type RegistryPage } from './featureRegistry'
import { FeatureBoardStatus } from './FeatureSourceDetails'
import { useTrackerSettings } from './projectTrackerApi'
type LinkList = { items: { id: string; itemId: string; title: string; sourceUrl: string | null; observedAt: string }[]; truncated: boolean }

/** Loads the scoped read model, not the external board. */
async function read<T>(url: string, signal: AbortSignal): Promise<T> {
  const response = await fetch(url, { signal, cache: 'no-store' })
  if (!response.ok) throw new Error('Local feature or link data is unavailable.')
  return response.json()
}

/** Approves an association to a named existing feature without changing its fields. */
export function LinkExistingFeatureDialog({ projectId, proof, title, blocked, onDismiss }: {
  projectId: string; proof: string; title: string; blocked?: boolean; onDismiss: () => void
}) {
  const id = useId()
  const cache = useQueryClient()
  const navigate = useNavigate()
  const page = `/projects/${projectId}/features`
  const [after, setAfter] = useState<string | null>(null)
  const features = useQuery({ queryKey: ['project', projectId, 'features', 'board-link-picker', after],
    queryFn: ({ signal }) => read<RegistryPage>(`/api/v1${page}?${registryParams({ search: '' }, after)}`, signal), retry: false })
  const save = useMutation({
    mutationFn: (featureId: string) => saveBoardLink(projectId, proof, { featureId }),
    onSuccess: async (result) => {
      await cache.invalidateQueries({ queryKey: featureLinksKey(projectId, result.featureId) })
      void navigate(`${page}/${result.featureId}`)
    },
  })

  /** Uses the existing feature selected by the operator, never an implicit match. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const featureId = new FormData(event.currentTarget).get('featureId')
    if (typeof featureId === 'string' && features.data?.items.some((feature) => feature.id === featureId)) save.mutate(featureId)
  }

  return <CreateDialog title="Link to feature" description="Review the card and choose its local feature. This does not edit the feature or the tracker."
    submitLabel="Save local link" pendingLabel="Saving link…" pending={save.isPending} submitDisabled={blocked} error={save.error ?? features.error} onSubmit={submit} onDismiss={onDismiss}>
    <p className="record-text">Card: {title}</p>
    {blocked ? <p className="notice" role="status">Refresh the board before saving this link.</p> : null}
    {features.isPending ? <p role="status">Loading local features…</p> : null}
    {after || features.data?.nextCursor ? <div className="button-row">
      {after ? <button type="button" className="button button-secondary" disabled={save.isPending} onClick={() => setAfter(null)}>First page</button> : null}
      {features.data?.nextCursor ? <button type="button" className="button button-secondary" disabled={save.isPending}
        onClick={() => setAfter(features.data?.nextCursor ?? null)}>Next page</button> : null}
    </div> : null}
    <div className="form-field"><label htmlFor={id}>Local item</label><select key={after ?? ''} id={id} name="featureId" required defaultValue="" disabled={save.isPending}>
      <option value="">{features.data?.items.length ? 'Choose a feature' : 'No features available'}</option>
      {features.data?.items.map((feature) => <option value={feature.id} key={feature.id}>{feature.name} ({kindLabel(feature.kind)} · {feature.key})</option>)}
    </select></div>
  </CreateDialog>
}

/** Shows immutable source provenance and a deliberate local-only unlink. */
export function FeatureBoardLinks({ projectId, featureId, canManage }: { projectId: string; featureId: string; canManage: boolean }) {
  const id = useId()
  const cache = useQueryClient()
  const url = `/api/v1/projects/${projectId}/features/${featureId}/board-links`
  const key = featureLinksKey(projectId, featureId)
  const links = useQuery({ queryKey: key, queryFn: ({ signal }) => read<LinkList>(url, signal), retry: false })
  const tracker = useTrackerSettings(projectId)
  const remove = useMutation({
    mutationFn: async (linkId: string) => {
      const response = await fetch(`${url}/${linkId}`, { method: 'DELETE', cache: 'no-store' })
      if (!response.ok && response.status !== 404) throw new Error('The local link could not be removed.')
    },
    onSuccess: async () => { await cache.invalidateQueries({ queryKey: key }) },
  })
  return <section className="panel" aria-labelledby={id}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="boards" /></span><div><h2 id={id}>Linked board cards</h2><p>Local links to cards observed in GitHub Projects. Titles are snapshots, not live status.</p></div></div>
    {links.isPending ? <p role="status">Loading local links…</p> : null}
    {links.error || remove.error ? <p className="notice error" role="alert">{(remove.error ?? links.error)?.message}</p> : null}
    {links.data?.items.length === 0 ? <p>No board cards linked.</p> : null}
    {links.data?.items.length === 1 && tracker.data?.active?.provider === 'GitHubProjects' ? <FeatureBoardStatus projectId={projectId} featureId={featureId} /> : null}
    {links.data?.items.length ? <ul className="compact-list saved-source-links">
      {links.data.items.map((link) => <li key={link.id}>
        <strong className="record-text">{link.title}</strong>
        <small>Card {link.itemId} · observed {new Date(link.observedAt).toLocaleString()}</small>
        {link.sourceUrl ? <a className="button button-secondary" href={link.sourceUrl} target="_blank" rel="noopener noreferrer">Open source <Icon name="arrow" /></a> : null}
          {canManage ? <button className="button button-secondary" type="button" aria-busy={remove.isPending && remove.variables === link.id} disabled={remove.isPending} aria-label={`Unlink ${link.title}`}
           onClick={() => { if (window.confirm('Remove the local link? The remote card and local feature will not change.')) remove.mutate(link.id) }}>Unlink</button> : null}
      </li>)}
    </ul> : null}
    {links.data?.truncated ? <p className="notice">Showing the first 100 links.</p> : null}
  </section>
}
