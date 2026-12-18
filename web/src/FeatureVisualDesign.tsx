// ADR-40. Generate and approve a new visual iteration from a saved feature.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { PenpotLayoutPreview, PenpotPreviewControls, type PenpotLayout } from './PenpotLayoutPreview'
import { CreateDialog } from './WorkspaceUi'
import { isMcpConnected, useMcpProfiles } from './mcpConnectionStatus'
import { penpotCardStatus, usePenpotStatus } from './penpotLocalApi'
import { useWorkspaceSession } from './workspaceSessionContext'

type Provider = 'PenpotLocal' | 'Figma'
type Frame = { provider: Provider; url: string }
type Visual = { version: number; lifecycleRevision: number; operation?: string; frame?: Frame; layout?: PenpotLayout }
type Destination = { status: string; url?: string; pageId?: string; name?: string; fileName?: string }
type Review = { operation: string; provider: Provider; url: string; pageId?: string; layout: PenpotLayout
  version: number; lifecycleRevision: number; previousOperation?: string }

const reasons: Record<string, string> = {
  SignInRequired: 'Connect Figma Remote MCP. A saved REST token or Desktop MCP connection does not grant canvas access.',
  WriteToolUnavailable: 'The connected Figma session does not offer canvas writing.',
  AccessDenied: 'Confirm that the connected account can edit this Figma file.',
  PluginNotConnected: 'Open the destination page and connect the Penpot MCP plugin.',
  MultipleSessions: 'Leave only the destination tab connected to Penpot MCP.',
  ConnectPenpotAccount: 'Connect Penpot in Connectivity so Prism can identify the editor page.',
  RateLimited: 'Figma rate limited the request. Try checking again later.',
}

/** The review is independent from the delivery and stays bound to the displayed feature revision. */
export function FeatureVisualDesign({ projectId, featureId, canManage, hasLegacyDesign }: {
  projectId: string; featureId: string; canManage: boolean; hasLegacyDesign: boolean
}) {
  const account = useWorkspaceSession()
  const canEdit = canManage && account?.account.canManageWorkstation === true
  const profiles = useMcpProfiles(projectId, canEdit)
  const penpot = usePenpotStatus(canEdit)
  const figmaConnected = profiles.isSuccess && isMcpConnected(profiles.data.find(profile => profile.provider === 'Figma'))
  const penpotConnected = canEdit && penpotCardStatus(penpot).tone === 'good'
  const cache = useQueryClient()
  const key = ['project', projectId, 'feature-visual', featureId] as const
  const path = `/api/v1/projects/${projectId}/features/${featureId}/visual-design`
  const recoveryKey = `${path}:${account?.account.id ?? 'signed-out'}`
  const [review, setReview] = useState<Review | undefined>(() => {
    if (!canManage || !account?.account.canManageWorkstation) return undefined
    try { return JSON.parse(sessionStorage.getItem(recoveryKey) ?? 'null') ?? undefined }
    catch { return undefined }
  })
  const [dialog, setDialog] = useState(false)
  const [chosen, setChosen] = useState<Provider>()
  const [figmaUrl, setFigmaUrl] = useState<string>()
  const [notes, setNotes] = useState('')
  const visual = useQuery({ queryKey: key, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Visual>(path, { signal }) })
  const earlier = useQuery({ queryKey: ['project', projectId, 'design-link', featureId], enabled: canEdit && hasLegacyDesign, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ url: string }>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/design`, { signal }) })
  const previousUrl = earlier.data?.url
  const provider = chosen ?? (figmaConnected && (!penpotConnected || visual.data?.frame?.provider === 'Figma'
    || previousUrl?.startsWith('https://www.figma.com/')) ? 'Figma' : 'PenpotLocal')
  const url = figmaUrl ?? (visual.data?.frame?.provider === 'Figma' ? visual.data.frame.url
    : previousUrl?.startsWith('https://www.figma.com/') ? previousUrl : '')
  const check = useMutation({ mutationFn: (target: { provider: Provider; url: string }) =>
    featureDeliveryRequest<Destination>(`${path}/destination`, deliveryPost(target)) })
  const generate = useMutation({ mutationFn: (revision: Visual) => featureDeliveryRequest<PenpotLayout>(`${path}/generate`, deliveryPost({
    allowIbm: true, provider, notes, version: revision.version, lifecycleRevision: revision.lifecycleRevision, previousOperation: revision.operation,
  })), onSuccess: (layout, revision) => setDraft({ layout, revision }) })
  const [draft, setDraft] = useState<{ layout: PenpotLayout; revision: Visual }>()
  const create = useMutation({ mutationFn: (approved: Review) => featureDeliveryRequest<Frame>(`${path}/create`, deliveryPost({ ...approved, approved: true })),
    onSuccess: async () => {
      try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
      setReview(undefined); setDialog(false); setDraft(undefined)
      await cache.invalidateQueries({ queryKey: key })
    },
  })
  const busy = check.isPending || generate.isPending || create.isPending
  const current = visual.data
  const destination = check.data?.status === 'Ready' && check.variables?.provider === provider && check.variables.url === url ? check.data : undefined
  const stale = draft && (draft.revision.version !== current?.version || draft.revision.lifecycleRevision !== current?.lifecycleRevision
    || draft.revision.operation !== current?.operation)

  function prepareReview() {
    if (!draft || !destination?.url || stale) return
    setReview({ operation: crypto.randomUUID(), provider, url: destination.url, pageId: destination.pageId, layout: draft.layout,
      version: draft.revision.version, lifecycleRevision: draft.revision.lifecycleRevision, previousOperation: draft.revision.operation })
    create.reset()
    setDialog(true)
  }

  return <section className="panel" aria-label="Visual design iterations">
    <h2>Visual design</h2>
    {visual.error ? <p className="notice error" role="alert">{visual.error.message}</p> : null}
    {current?.frame ? <>
      <p><a href={current.frame.url} target="_blank" rel="noreferrer">Open latest frame in {current.frame.provider === 'Figma' ? 'Figma' : 'Penpot'}</a></p>
      {current.layout ? <PenpotPreviewControls layout={current.layout} title="Latest visual design" url={current.frame.url}
        provider={current.frame.provider === 'Figma' ? 'Figma' : 'Penpot'} /> : null}
    </> : <p>{visual.isPending ? 'Loading visual design…' : hasLegacyDesign ? 'The earlier design is shown with the saved reference.' : 'No visual design has been saved yet.'}</p>}
    {canEdit ? <>
      <p>Generate a visual draft from the saved feature description and acceptance criteria. Creating a new frame keeps earlier frames available in their editor.</p>
      {review ? <div className="button-row">
        <button type="button" className="button button-primary" onClick={() => setDialog(true)}>Review or recheck frame</button>
        <button type="button" className="button button-secondary" onClick={() => {
          if (!window.confirm('Discard this review? Any frame already created will remain in its editor.')) return
          try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
          setReview(undefined); create.reset()
        }}>Discard review</button>
      </div> : <div className="feature-design-fields">
        <div className="form-field"><label htmlFor="feature-visual-provider">Design provider</label>
          <select id="feature-visual-provider" value={provider} disabled={busy} onChange={event => {
            setChosen(event.target.value as Provider); check.reset(); generate.reset(); setDraft(undefined)
          }}>
            <option value="PenpotLocal">Penpot MCP{penpotConnected ? ' · account connected' : ''}</option>
            <option value="Figma">Figma Remote MCP{figmaConnected ? ' · connected' : ''}</option>
          </select></div>
        {provider === 'Figma' ? <div className="form-field"><label htmlFor="feature-figma-file">Figma Design file URL</label>
          <input id="feature-figma-file" type="url" value={url} maxLength={2048} disabled={busy} onChange={event => { setFigmaUrl(event.target.value); check.reset() }} />
          <small>Paste a file or frame link. Prism checks the linked page, or the first page for a plain file link.</small></div> :
          <small>Open the destination page in Penpot and connect its MCP plugin. Leave only that editor tab connected.</small>}
        <div className="button-row"><button type="button" className="button button-secondary" disabled={busy || provider === 'Figma' && !url.trim()}
          onClick={() => { setChosen(provider); check.mutate({ provider, url }) }}>{check.isPending ? 'Checking…' : 'Check destination'}</button>
          <Link to={`/projects/${projectId}/connections?settings=1&provider=${provider === 'Figma' ? 'figma-mcp' : 'penpot'}`}>Connectivity</Link></div>
        {check.error ? <p className="notice error" role="alert">{check.error.message}</p> : null}
        {check.data && !destination ? <p className="notice" role="status">{reasons[check.data.status] ?? `Could not confirm a destination (${check.data.status}).`}</p> : null}
        {destination ? <p role="status">Destination: <a href={destination.url} target="_blank" rel="noreferrer">{[destination.fileName, destination.name].filter(Boolean).join(' / ') || 'Reviewed canvas page'}</a></p> : null}
        <div className="form-field"><label htmlFor="feature-visual-notes">Design notes (optional)</label>
          <textarea id="feature-visual-notes" rows={3} maxLength={1000} value={notes} disabled={busy}
            onChange={event => { setNotes(event.target.value); setDraft(undefined) }} />
          <small>These notes and the saved feature details are sent to IBM when you generate a draft.</small></div>
        <div className="button-row"><button type="button" className="button button-primary" disabled={busy || !current}
          onClick={() => { if (current) { setChosen(provider); generate.mutate(current) } }}>{generate.isPending ? 'Generating…' : draft || current?.frame || hasLegacyDesign ? 'Regenerate design' : 'Generate design'}</button></div>
        {generate.error ? <p className="notice error" role="alert">{generate.error.message}</p> : null}
        {stale ? <p className="notice">The feature changed. Generate a new draft from the current version.</p> : null}
        {draft && !stale ? <>
          <p>Draft preview</p><PenpotLayoutPreview layout={draft.layout} label="Proposed feature design" />
          <div className="button-row"><PenpotPreviewControls layout={draft.layout} title="Proposed feature design" />
            <button type="button" className="button button-primary" disabled={busy || !destination?.url}
              onClick={prepareReview}>Review frame creation</button></div>
        </> : null}
      </div>}
    </> : null}
    {canEdit && review && dialog ? <CreateDialog title={`Create frame in ${review.provider === 'Figma' ? 'Figma' : 'Penpot'}?`}
      description="Confirm the destination and the new editable frame. The feature's saved delivery is kept."
      submitLabel="Create or confirm frame" pendingLabel="Confirming frame…" pending={create.isPending} error={create.error}
      onDismiss={() => setDialog(false)} onSubmit={event => {
        event.preventDefault()
        try { sessionStorage.setItem(recoveryKey, JSON.stringify(review)) } catch { /* Optional browser storage. */ }
        create.mutate(review)
      }}>
      <p><a href={review.url} target="_blank" rel="noreferrer">Open reviewed destination</a></p>
      <PenpotLayoutPreview layout={review.layout} label="Reviewed frame" />
    </CreateDialog> : null}
  </section>
}
