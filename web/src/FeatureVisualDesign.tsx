// ADR-40. Generate and approve a new visual iteration from a saved feature.
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { featureDeliveryPath, featureDeliveryRequest } from './featureDeliveryApi'
import { useFeatureVisualActions, type useFeatureVisual, type VisualProvider, type VisualReview, type VisualRevision } from './featureVisualApi'
import { PenpotLayoutPreview, PenpotPreviewControls, type PenpotLayout } from './PenpotLayoutPreview'
import { VisualFrameReview } from './VisualFrameReview'
import { isMcpConnected, useMcpProfiles } from './mcpConnectionStatus'
import { penpotCardStatus, usePenpotStatus } from './penpotLocalApi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { FeatureDesignReference, type SavedDesignLink } from './FeatureDesignReference'

const reasons: Record<string, string> = {
  SignInRequired: 'Connect Figma Remote MCP. A saved REST token or Desktop MCP connection does not grant canvas access.',
  WriteToolUnavailable: 'The connected Figma session does not offer canvas writing.',
  AccessDenied: 'Confirm that the connected account can edit this Figma file.',
  PluginNotConnected: 'Open the destination page and connect the Penpot MCP plugin.',
  OutsideDesignSpace: 'Open a file in this project’s Penpot design space and connect the plugin there.',
  DifferentTarget: 'Open the selected Penpot file and page and connect the plugin there.',
  MultipleSessions: 'Leave only the destination tab connected to Penpot MCP.',
  ConnectPenpotAccount: 'Connect Penpot in Connectivity so Prism can identify the editor page.',
  McpUnavailable: 'The local Penpot MCP server is not responding. You can still regenerate a preview and check the destination again later.',
  RateLimited: 'Figma rate limited the request. Try checking again later.',
}

/** The review is independent from the delivery and stays bound to the displayed feature revision. */
export function FeatureVisualDesign({ projectId, featureId, source, canManage, hasLegacyDesign, penpotSpaceUrl }: {
  projectId: string; featureId: string; source: ReturnType<typeof useFeatureVisual>; canManage: boolean; hasLegacyDesign: boolean; penpotSpaceUrl?: string
}) {
  const account = useWorkspaceSession()
  const canEdit = canManage && account?.account.canManageWorkstation === true
  const profiles = useMcpProfiles(projectId, canEdit)
  const penpot = usePenpotStatus(canEdit)
  const figmaConnected = profiles.isSuccess && isMcpConnected(profiles.data.find(profile => profile.provider === 'Figma'))
  const penpotConnected = canEdit && penpotCardStatus(penpot).tone === 'good'
  const visual = source.query
  const recoveryKey = `${source.path}:${account?.account.id ?? 'signed-out'}`
  const [review, setReview] = useState<VisualReview | undefined>(() => {
    if (!canEdit) return undefined
    try { return JSON.parse(sessionStorage.getItem(recoveryKey) ?? 'null') ?? undefined }
    catch { return undefined }
  })
  const [dialog, setDialog] = useState(false)
  const [chosen, setChosen] = useState<VisualProvider>()
  const [figmaUrl, setFigmaUrl] = useState<string>()
  const [penpotUrl, setPenpotUrl] = useState<string>()
  const [notes, setNotes] = useState('')
  const earlier = useQuery({ queryKey: ['project', projectId, 'design-link', featureId], enabled: canEdit && hasLegacyDesign, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ url: string }>(`${featureDeliveryPath(projectId, featureId)}/design`, { signal }) })
  const sources = useQuery({ queryKey: ['project', projectId, 'source-selections'], enabled: canManage, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ items: SavedDesignLink[]; truncated: boolean }>(`/api/v1/projects/${projectId}/source-selections`, { signal }) })
  const saved = sources.data?.items.filter(item => item.provider === 'Figma' || item.provider === 'PenpotLocal') ?? []
  const current = visual.isError ? undefined : visual.data
  const earlierUrl = earlier.data?.url
  const penpotFile = current?.reference?.provider === 'PenpotLocal' ? current.reference.url : undefined
  const penpotFrame = current?.implementationPenpotUrl ?? (current?.frame?.provider === 'PenpotLocal' ? current.frame.url : undefined)
  const penpotTarget = penpotFrame ?? penpotFile ?? (earlierUrl?.startsWith('http://127.0.0.1:9001/') ? earlierUrl : undefined)
  const previousProvider = current?.frame?.provider ?? current?.reference?.provider
    ?? (earlierUrl?.startsWith('https://www.figma.com/') ? 'Figma' : undefined)
  const provider = chosen ?? previousProvider ?? (figmaConnected && !penpotConnected && !penpotSpaceUrl && !current?.layout ? 'Figma' : 'PenpotLocal')
  const savedTarget = provider === 'PenpotLocal' ? penpotTarget ?? ''
    : current?.frame?.provider === 'Figma' ? current.frame.url
      : current?.reference?.provider === 'Figma' ? current.reference.url
        : earlierUrl?.startsWith('https://www.figma.com/') ? earlierUrl : ''
  const url = provider === 'Figma' ? figmaUrl ?? (savedTarget || saved.find(link => link.provider === 'Figma')?.sourceUrl || '')
    : penpotUrl ?? savedTarget
  const providerTargets = [...new Set([savedTarget, ...saved.filter(link => link.provider === provider).map(link => link.sourceUrl)].filter(Boolean))]
  const [draft, setDraft] = useState<{ layout: PenpotLayout; revision: VisualRevision }>()
  const { check, generate, create } = useFeatureVisualActions(source, {
    onGenerated: (layout, revision) => setDraft({ layout, revision }),
    onCreated: () => {
      clearRecovery()
      setDialog(false)
      setDraft(undefined)
    },
  })
  const busy = check.isPending || generate.isPending || create.isPending
  const destination = check.data?.status === 'Ready' && check.variables?.provider === provider && check.variables.url === url ? check.data : undefined
  const stale = draft && (draft.revision.version !== current?.version || draft.revision.lifecycleRevision !== current?.lifecycleRevision
    || draft.revision.operation !== current?.operation)
  const reusable = !draft && !current?.frame && current?.layout ? current.layout : undefined
  const penpotUrlToOpen = (provider === 'PenpotLocal' ? destination?.url ?? (url || undefined) : undefined) ?? penpotTarget
  const hasVisual = Boolean(current?.layout || current?.frame || current?.reference || hasLegacyDesign)
  const previewOnly = Boolean(current?.layout && !current.frame && !penpotFrame)

  /** Leaves the saved frame alone when dismissing an approved or ambiguous write. */
  function clearRecovery() {
    try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
    setReview(undefined)
  }

  /** Pins the checked destination to the draft's original revision. */
  function prepareReview() {
    const revision = draft?.revision ?? current
    const layout = draft?.layout ?? reusable
    if (!layout || !revision || !destination?.url || stale) return
    setReview({ operation: crypto.randomUUID(), provider, url: destination.url, pageId: destination.pageId, layout,
      version: revision.version, lifecycleRevision: revision.lifecycleRevision, previousOperation: revision.operation })
    create.reset()
    setDialog(true)
  }

  return <section className="panel" aria-label="Visual design iterations">
    <div className="panel-heading">
      <div><h2>Visual design</h2>
        {previewOnly ? <p>Preview saved in Prism. To get a Penpot frame link, use the saved preview or regenerate the design, then confirm its creation.</p> : null}
      </div>
      <a className="button button-secondary" href={penpotUrlToOpen ?? penpotSpaceUrl ?? 'http://127.0.0.1:9001/'} target="_blank" rel="noreferrer">
        {penpotFrame && penpotUrlToOpen === penpotFrame ? 'Open frame in Penpot'
          : penpotUrlToOpen ? 'Open destination in Penpot' : penpotSpaceUrl ? 'Open project in Penpot' : 'Open Penpot'}</a>
    </div>
    {visual.error ? <p className="notice error" role="alert">{visual.error.message}</p> : null}
    {current?.reference ? <p>Attached reference: <a href={current.reference.url} target="_blank" rel="noreferrer">
      Open in {current.reference.provider === 'Figma' ? 'Figma' : 'Penpot'}</a></p> : null}
    {canManage && current && !review ? <FeatureDesignReference key={current.operation ?? 'unattached'} source={source} revision={current}
      saved={saved} loading={sources.isPending} unavailable={sources.isError} projectId={projectId} disabled={busy} /> : null}
    {canEdit ? <>
      <p>Generate a visual draft from the saved feature and the available Prism records and committed code. Creating a new frame keeps earlier frames available in their editor.</p>
      {review ? <div className="button-row">
        <button type="button" className="button button-primary" onClick={() => setDialog(true)}>Review or recheck frame</button>
        <button type="button" className="button button-secondary" onClick={() => {
          if (!window.confirm('Discard this review? Any frame already created will remain in its editor.')) return
          clearRecovery()
          create.reset()
        }}>Discard review</button>
      </div> : <div className="feature-design-fields">
        <div className="form-field"><label htmlFor="feature-visual-provider">Design provider</label>
          <select id="feature-visual-provider" value={provider} disabled={busy} onChange={event => {
            setChosen(event.target.value === 'Figma' ? 'Figma' : 'PenpotLocal')
            check.reset()
            generate.reset()
            setDraft(undefined)
          }}>
            <option value="PenpotLocal">Penpot MCP{penpotConnected ? ' · account connected' : ''}</option>
            <option value="Figma">Figma Remote MCP{figmaConnected ? ' · connected' : ''}</option>
          </select></div>
         {providerTargets.length ? <div className="form-field"><label htmlFor="feature-visual-saved-target">Saved {provider === 'Figma' ? 'Figma' : 'Penpot'} destination</label>
           <select id="feature-visual-saved-target" value={providerTargets.includes(url) ? url : ''} disabled={busy} onChange={event => {
             if (provider === 'Figma') setFigmaUrl(event.target.value)
             else setPenpotUrl(event.target.value)
             check.reset()
           }}>
             <option value="">{provider === 'Figma' ? 'Use another link' : 'Use the connected Penpot page'}</option>
             {providerTargets.map(target => <option key={target} value={target}>{target}</option>)}
           </select></div> : null}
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
          <small>Generation sends these notes, the saved feature, and limited relevant registry and repository context to IBM.</small></div>
        {provider === 'PenpotLocal' ? <p className="secondary">{destination?.url
           ? 'Generation also sends IBM available color tokens and references to components and images from the checked Penpot page.'
          : 'Check the Penpot destination before generating to include its color tokens, components and images.'}</p> : null}
        <div className="button-row"><button type="button" className="button button-primary" disabled={busy || !current}
           onClick={() => { if (current) { setChosen(provider); generate.mutate({ revision: current, provider, notes,
             penpotUrl: provider === 'PenpotLocal' ? destination?.url : undefined }) } }}>{generate.isPending ? 'Generating…' : draft || hasVisual ? 'Regenerate design' : 'Generate design'}</button></div>
        {generate.error ? <p className="notice error" role="alert">{generate.error.message}</p> : null}
         {stale ? <p className="notice">The feature changed. Generate a new draft from the current version.</p> : null}
         {reusable ? <div className="button-row"><button type="button" className="button button-primary" disabled={busy || !destination?.url}
           onClick={prepareReview}>Use saved preview</button>{!destination ? <small>Check the destination first.</small> : null}</div> : null}
        {draft && !stale ? <>
          <p>Draft preview</p><PenpotLayoutPreview layout={draft.layout} label="Proposed feature design" />
          <div className="button-row"><PenpotPreviewControls layout={draft.layout} title="Proposed feature design" />
            <button type="button" className="button button-primary" disabled={busy || !destination?.url}
              onClick={prepareReview}>Review frame creation</button></div>
        </> : null}
      </div>}
    </> : null}
    {current?.frame ? <>
      <p><a href={current.frame.url} target="_blank" rel="noreferrer">Open latest frame in {current.frame.provider === 'Figma' ? 'Figma' : 'Penpot'}</a></p>
      {current.layout ? <PenpotPreviewControls layout={current.layout} title="Latest visual design" url={current.frame.url}
        provider={current.frame.provider === 'Figma' ? 'Figma' : 'Penpot'} /> : null}
    </> : current?.layout ? <>
      <h3>Saved preview</h3>
      <PenpotLayoutPreview layout={current.layout} label="Design preview saved in Prism" />
      <PenpotPreviewControls layout={current.layout} title="Design preview saved in Prism" saved />
    </> : !current?.reference ? <p>{visual.isPending ? 'Loading visual design…' : hasLegacyDesign ? 'The earlier design is shown with the saved reference.' : 'No visual design has been saved yet.'}</p> : null}
    {canEdit && review && dialog ? <VisualFrameReview review={review} pending={create.isPending} error={create.error}
      onDismiss={() => setDialog(false)} onApprove={() => {
        try { sessionStorage.setItem(recoveryKey, JSON.stringify(review)) } catch { /* Optional browser storage. */ }
        create.mutate(review)
      }} /> : null}
  </section>
}
