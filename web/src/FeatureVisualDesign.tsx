// ADR-40. Generate and approve a new visual iteration from a saved feature.
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { deliveryPost, featureDeliveryPath, featureDeliveryRequest } from './featureDeliveryApi'
import { useFeatureVisualActions, type useFeatureVisual, type VisualDestination, type VisualProvider, type VisualReview, type VisualRevision } from './featureVisualApi'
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
  PluginNotConnected: 'Penpot MCP is running, but no editor is connected. Open the design file in Penpot, then choose Plugins → Penpot MCP Plugin → Open → Connect MCP Server. Return here and retry.',
  EditorRequired: 'Open a design file in the connected Penpot editor.',
  OutsideDesignSpace: 'Open a file in this project’s Penpot design space and connect the plugin there.',
  DifferentTarget: 'Open the selected Penpot file and page and connect the plugin there.',
  MultipleSessions: 'Leave only the destination tab connected to Penpot MCP.',
  ConnectPenpotAccount: 'Connect Penpot in Connectivity so Prism can identify the editor page.',
  McpUnavailable: 'The local Penpot MCP server is not responding. Retry after the server is running.',
  RateLimited: 'Figma rate limited the request. Try checking again later.',
}

/** The review is independent from the delivery and stays bound to the displayed feature revision. */
export function FeatureVisualDesign({ projectId, featureId, source, canManage, hasLegacyDesign, penpotSpaceUrl, penpotCanvasUrl }: {
  projectId: string; featureId: string; source: ReturnType<typeof useFeatureVisual>; canManage: boolean; hasLegacyDesign: boolean; penpotSpaceUrl?: string; penpotCanvasUrl?: string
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
  const [submitted, setSubmitted] = useState(Boolean(review))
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
  const savedTarget = provider === 'PenpotLocal' ? penpotTarget ?? penpotCanvasUrl ?? ''
    : current?.frame?.provider === 'Figma' ? current.frame.url
      : current?.reference?.provider === 'Figma' ? current.reference.url
        : earlierUrl?.startsWith('https://www.figma.com/') ? earlierUrl : ''
  const url = provider === 'Figma' ? figmaUrl ?? (savedTarget || saved.find(link => link.provider === 'Figma')?.sourceUrl || '')
    : penpotUrl ?? savedTarget
  const providerTargets = [...new Set([savedTarget, ...saved.filter(link => link.provider === provider).map(link => link.sourceUrl)].filter(Boolean))]
  const [draft, setDraft] = useState<{ layout: PenpotLayout; revision: VisualRevision }>()
  const { check, generate, savePreview, create } = useFeatureVisualActions(source, {
    onGenerated: (layout, revision) => setDraft({ layout, revision }),
    onPreviewSaved: () => setDraft(undefined),
    onCreated: () => {
      clearRecovery()
      setDialog(false)
      setDraft(undefined)
    },
  })
  const autoCheck = useQuery({ queryKey: [source.path, 'penpot-destination', url],
    enabled: canEdit && provider === 'PenpotLocal' && Boolean(penpotCanvasUrl) && !review && !check.isPending,
    retry: false, refetchOnWindowFocus: true,
    queryFn: ({ signal }) => featureDeliveryRequest<VisualDestination>(
      `${source.path}/destination`, { ...deliveryPost({ provider: 'PenpotLocal', url }), signal }),
  })
  const busy = check.isPending || generate.isPending || savePreview.isPending || create.isPending
  const useAutoCheck = provider === 'PenpotLocal' && Boolean(penpotCanvasUrl)
  const checked = useAutoCheck ? autoCheck.isError ? undefined : autoCheck.data
    : check.variables?.provider === provider && check.variables.url === url ? check.data : undefined
  const destination = checked?.status === 'Ready' ? checked : undefined
  const checking = check.isPending || useAutoCheck && autoCheck.isFetching
  const checkError = useAutoCheck ? autoCheck.error : check.error
  const stale = draft && (draft.revision.version !== current?.version || draft.revision.lifecycleRevision !== current?.lifecycleRevision
    || draft.revision.operation !== current?.operation)
  const savedPreview = current?.savedPreview ?? (!current?.frame ? current?.layout : undefined)
  const reusable = !draft ? savedPreview : undefined
  const showSave = Boolean(reusable || draft && !stale)
  const penpotUrlToOpen = (provider === 'PenpotLocal' ? destination?.url ?? (url || undefined) : undefined) ?? penpotTarget
  const hasVisual = Boolean(current?.layout || current?.frame || current?.reference || hasLegacyDesign)
  const destinationProblem = checkError ? <p className="notice error" role="alert">{checkError.message}</p>
    : checked && !destination ? <p className="notice" role="status">{reasons[checked.status] ?? `Could not confirm a destination (${checked.status}).`}
      {provider === 'PenpotLocal' && (checked.status === 'PluginNotConnected' || checked.status === 'DifferentTarget') ? <>{' '}
        <a href={penpotUrlToOpen ?? penpotCanvasUrl ?? penpotSpaceUrl ?? 'http://127.0.0.1:9001/'} target="_blank" rel="noreferrer">Go to Penpot</a>
      </> : null}</p> : null

  /** Leaves the saved frame alone when dismissing an approved or ambiguous write. */
  function clearRecovery() {
    try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
    setReview(undefined)
    setSubmitted(false)
  }

  /** Check the editor again before showing the exact page for approval. */
  async function prepareReview() {
    const revision = draft?.revision ?? current
    const layout = draft?.layout ?? reusable
    if (!layout || !revision || stale || busy || checking) return
    setChosen(provider)
    try {
      let target = destination
      if (provider === 'PenpotLocal') {
        target = useAutoCheck ? (await autoCheck.refetch({ throwOnError: true })).data : await check.mutateAsync({ provider, url })
      }
      if (target?.status !== 'Ready' || !target.url) return
      setReview({ operation: crypto.randomUUID(), provider, url: target.url, pageId: target.pageId, layout,
        version: revision.version, lifecycleRevision: revision.lifecycleRevision, previousOperation: revision.operation })
      create.reset()
      setDialog(true)
    } catch { /* The destination request displays its own error. */ }
  }

  return <section className="panel" aria-label="Visual design iterations">
    <div className="panel-heading">
      <h2>Visual design</h2>
      <a className="button button-secondary" href={penpotFrame ?? penpotUrlToOpen ?? penpotCanvasUrl ?? penpotSpaceUrl ?? 'http://127.0.0.1:9001/'} target="_blank" rel="noreferrer">
        {penpotFrame ? 'Open frame in Penpot'
          : penpotCanvasUrl && (!penpotUrlToOpen || penpotUrlToOpen === penpotCanvasUrl) ? 'Open design file in Penpot'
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
        <div className="button-row"><button type="button" className="button button-secondary" disabled={busy || checking || provider === 'Figma' && !url.trim()}
           onClick={() => { setChosen(provider); if (useAutoCheck) void autoCheck.refetch(); else check.mutate({ provider, url }) }}>{checking ? 'Checking…' : 'Check destination'}</button>
           <Link to={`/projects/${projectId}/connections?settings=1&provider=${provider === 'Figma' ? 'figma-mcp' : 'penpot'}`} target="_blank" rel="noopener">Connectivity</Link></div>
          {!showSave || provider === 'Figma' ? destinationProblem : null}
         {destination ? <p role="status">Destination: <a href={destination.url} target="_blank" rel="noreferrer">{[destination.fileName, destination.name].filter(Boolean).join(' / ') || 'Reviewed canvas page'}</a></p> : null}
        <div className="form-field"><label htmlFor="feature-visual-notes">Design notes (optional)</label>
          <textarea id="feature-visual-notes" rows={3} maxLength={1000} value={notes} disabled={busy}
            onChange={event => { setNotes(event.target.value); setDraft(undefined) }} />
          <small>Generation sends these notes, the saved feature, and limited relevant registry and repository context to IBM.</small></div>
        {provider === 'PenpotLocal' ? <p className="secondary">{destination?.url
           ? 'Generation also sends IBM available color tokens and references to components and images from the checked Penpot page.'
          : 'Check the Penpot destination before generating to include its color tokens, components and images.'}</p> : null}
        <div className="button-row"><button type="button" className="button button-primary" disabled={busy || !current}
           onClick={() => { if (current) { setChosen(provider); savePreview.reset(); generate.mutate({ revision: current, provider, notes,
             penpotUrl: provider === 'PenpotLocal' ? destination?.url : undefined }) } }}>{generate.isPending ? 'Generating…' : draft || hasVisual ? 'Regenerate design' : 'Generate design'}</button></div>
        {generate.error ? <p className="notice error" role="alert">{generate.error.message}</p> : null}
         {stale ? <p className="notice">The feature changed. Generate a new draft from the current version.</p> : null}
         {draft && !stale ? <>
           <p>Draft preview · not saved</p><PenpotLayoutPreview layout={draft.layout} label="Proposed feature design" />
           <PenpotPreviewControls layout={draft.layout} title="Proposed feature design" />
           {savePreview.error ? <p className="notice error" role="alert">{savePreview.error.message}</p> : null}
         </> : null}
         {showSave ? <><div className="button-row">
           <button type="button" className="button button-primary" disabled={busy || checking || provider === 'Figma' && !destination?.url}
             onClick={() => void prepareReview()}>{provider === 'PenpotLocal' ? 'Save design to Penpot' : reusable ? 'Use saved preview' : 'Review frame creation'}</button>
           {draft ? <button type="button" className="button button-secondary" disabled={busy}
             onClick={() => savePreview.mutate(draft)}>{savePreview.isPending ? 'Saving preview…' : 'Save preview in Prism'}</button> : null}
         </div>{provider === 'PenpotLocal' ? destinationProblem : null}</> : null}
      </div>}
    </> : null}
    {current?.frame ? <>
      <p><a href={current.frame.url} target="_blank" rel="noreferrer">Open latest frame in {current.frame.provider === 'Figma' ? 'Figma' : 'Penpot'}</a></p>
      {current.layout ? <PenpotPreviewControls layout={current.layout} title="Latest visual design" url={current.frame.url}
        provider={current.frame.provider === 'Figma' ? 'Figma' : 'Penpot'} /> : null}
    </> : null}
    {savedPreview && !draft && !review ? <>
       <h3>Preview saved in Prism</h3>
       <PenpotLayoutPreview layout={savedPreview} label="Design preview saved in Prism" />
       <PenpotPreviewControls layout={savedPreview} title="Design preview saved in Prism" saved />
    </> : !current?.frame && !current?.reference && !draft && !review ? <p>{visual.isPending ? 'Loading visual design…'
      : hasLegacyDesign ? 'The earlier design is shown with the saved reference.' : 'No visual design has been saved yet.'}</p> : null}
    {canEdit && review && dialog ? <VisualFrameReview review={review} pending={create.isPending} error={create.error}
      onDismiss={() => { setDialog(false); if (!submitted) clearRecovery() }} onApprove={() => {
        try { sessionStorage.setItem(recoveryKey, JSON.stringify(review)) } catch { /* Optional browser storage. */ }
        setSubmitted(true)
        create.mutate(review)
      }} /> : null}
  </section>
}
