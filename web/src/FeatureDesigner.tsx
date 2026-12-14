// Spec: 03_UI_UX_SPEC and ADR-33. Compose and attach a design before starting implementation.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { useDesignProviders } from './mcpConnectionStatus'
import { McpProviderIcon } from './McpProviderIcon'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { PenpotLayoutPreview, type PenpotLayout } from './PenpotLayoutPreview'

type DesignMode = 'none' | 'existing' | 'manual' | 'penpot-ai'
type DesignProvider = 'Figma' | 'PenpotLocal'
type Selection = { id: string; provider: string; sourceUrl: string }
type Specification = { title: string; description: string; criteria: string[] }
type CreatedDesign = { designOperationId: string; url: string; frameId: string }
type VisualDraft = { brief: Specification; layout: PenpotLayout; requestId: string }
type Recovery = { visual: VisualDraft; url: string; created?: CreatedDesign }

/** A retry after reload keeps the same canvas operation; the plugin session is re-entered. */
function recoverDesign(key: string): Recovery | undefined {
  try {
    const value = JSON.parse(sessionStorage.getItem(key) ?? 'null') as Recovery | null
    return value?.visual?.brief && value.visual.layout && typeof value.url === 'string' ? value : undefined
  } catch { return undefined }
}

/** Keeps only the three destination identifiers in recovery storage and in the write request. */
function penpotDestination(value: string) {
  try {
    const url = new URL(value.trim())
    if (url.protocol !== 'http:' || !['127.0.0.1', 'localhost'].includes(url.hostname) || url.port !== '9001' || url.username || url.password) return undefined
    const fragment = url.hash.startsWith('#/') ? url.hash.slice(1).split('?', 2) : undefined
    if (fragment && (url.pathname !== '/' || url.search)) return undefined
    if (!['/', '/workspace', '/view'].includes(fragment?.[0] ?? url.pathname)) return undefined
    const source = new URLSearchParams(fragment ? fragment[1] : url.search)
    const query = new URLSearchParams({ screen: 'workspace' })
    const id = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i
    for (const key of ['file-id', 'page-id', 'team-id']) {
      const values = source.getAll(key)
      if (values.length !== 1 || !id.test(values[0])) return undefined
      query.set(key, values[0])
    }
    return `http://127.0.0.1:9001/?${query}`
  } catch { return undefined }
}

/** Keeps specification review, optional canvas approval and local save independent. */
export function FeatureDesigner({ projectId }: { projectId: string }) {
  const base = `/projects/${projectId}`
  const page = `${base}/features`
  const api = `/api/v1${base}`
  const location = useLocation()
  const back = new URLSearchParams(typeof location.state?.featureListSearch === 'string' ? location.state.featureListSearch : '')
  const navigate = useNavigate()
  const cache = useQueryClient()
  const providers = useDesignProviders(projectId)
  const connected = providers.filter(item => item.connected)
  const account = useWorkspaceSession()
  const recoveryKey = `devprism.penpot.review.${account?.account.id ?? 'signed-out'}.${projectId}`
  const [recovered] = useState(() => account?.account.canManageWorkstation ? recoverDesign(recoveryKey) : undefined)
  const [mode, setMode] = useState<DesignMode>(recovered ? 'penpot-ai' : 'none')
  const [provider, setProvider] = useState<DesignProvider>()
  const [attachment, setAttachment] = useState('paste')
  const [idea, setIdea] = useState('')
  const [title, setTitle] = useState(recovered?.visual.brief.title ?? '')
  const [description, setDescription] = useState(recovered?.visual.brief.description ?? '')
  const [criteria, setCriteria] = useState(recovered?.visual.brief.criteria.join('\n') ?? '')
  const [publish, setPublish] = useState(false)
  const [penpotUrl, setPenpotUrl] = useState(recovered?.url ?? '')
  const [session, setSession] = useState('')
  const [visual, setVisual] = useState(recovered?.visual)
  const [dispatched, setDispatched] = useState(Boolean(recovered))
  const [created, setCreated] = useState(recovered?.created)
  const attempt = useRef<{ content: string; requestId: string }>(undefined)
  const active = providers.find(item => item.id === provider) ?? connected[0] ?? providers[0]
  const saved = useQuery({ queryKey: ['project', projectId, 'source-selections'], enabled: mode === 'existing', retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ items: Selection[]; truncated: boolean }>(`${api}/source-selections`, { signal }) })
  const links = saved.data?.items.filter(item => providers.some(source => source.id === item.provider)) ?? []
  const generation = useMutation({
    mutationFn: (input: { idea: string } | { brief: Specification }) => featureDeliveryRequest<{ specification?: Specification; layout?: PenpotLayout }>(
      `${api}/feature-briefs/generate`, deliveryPost('idea' in input ? { allowIbm: true, visual: false, idea: input.idea }
        : { allowIbm: true, visual: true, ...input.brief })),
    onSuccess: (result, input) => {
      if (result.specification) {
        setTitle(result.specification.title)
        setDescription(result.specification.description)
        setCriteria(result.specification.criteria.join('\n'))
        if (!dispatched) setVisual(undefined)
      } else if (result.layout && 'brief' in input) {
        setVisual({ brief: input.brief, layout: result.layout, requestId: crypto.randomUUID() })
        setCreated(undefined)
        setDispatched(false)
      }
    },
  })
  const createDesign = useMutation({
    mutationFn: ({ draft, url }: { draft: VisualDraft; url: string }) => featureDeliveryRequest<CreatedDesign>(`${api}/feature-briefs/penpot`,
      deliveryPost({ ...draft, approved: true, targetUrl: url, sessionId: session.trim() })),
    onSuccess: setCreated,
  })
  const save = useMutation({
    mutationFn: (body: object) => featureDeliveryRequest<{ featureId: string }>(`${api}/feature-briefs`, deliveryPost(body)),
    onSuccess: ({ featureId }) => {
      try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void navigate(`${page}/${featureId}`, { replace: true, state: { featureBriefSaved: true, reviewBriefPublication: publish } })
    },
  })

  const brief = { title: title.trim(), description: description.trim(), criteria: criteria.split(/\r?\n/).map(line => line.trim()).filter(Boolean) }
  const readyBrief = Boolean(brief.title && brief.description && brief.criteria.length <= 4 && brief.criteria.every(line => line.length <= 140))
  const currentVisual = visual && JSON.stringify(visual.brief) === JSON.stringify(brief) ? visual : undefined
  const busy = save.isPending || generation.isPending || createDesign.isPending
  const destination = penpotDestination(penpotUrl)

  useEffect(() => {
    if (!dispatched || !visual || !destination) return
    try { sessionStorage.setItem(recoveryKey, JSON.stringify({ visual, url: destination, created })) } catch { /* The operation still has a server receipt. */ }
  }, [created, destination, dispatched, recoveryKey, visual])

  /** Preserves the destination of an ambiguous write until explicitly abandoning the association. */
  function createFrame(draft: VisualDraft) {
    if (!destination) return
    try { sessionStorage.setItem(recoveryKey, JSON.stringify({ visual: draft, url: destination })) } catch { /* Optional browser storage. */ }
    setDispatched(true)
    setPenpotUrl(destination)
    createDesign.mutate({ draft, url: destination })
  }

  /** Holds the request ID stable on unchanged retry when a save response was lost. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (save.isPending) return
    const data = new FormData(event.currentTarget)
    const designUrl = String(data.get('designUrl') ?? '').trim()
    const body = {
      ...brief,
      ...(mode === 'penpot-ai' && created ? { designOperationId: created.designOperationId }
        : mode === 'existing' && attachment !== 'paste' ? { designSelectionId: attachment }
          : (mode === 'existing' || mode === 'manual') && designUrl ? { designUrl, designProvider: active.id } : {}),
    }
    if (body.criteria.length > 4 || body.criteria.some(line => line.length > 140)) {
      const criteria = event.currentTarget.elements.namedItem('criteria') as HTMLTextAreaElement
      criteria.setCustomValidity('Enter up to four criteria, each on one line with at most 140 characters.')
      criteria.reportValidity()
      return
    }
    if (busy || (mode === 'penpot-ai' && (!created || !currentVisual))) return
    const content = JSON.stringify(body)
    if (attempt.current?.content !== content) attempt.current = { content, requestId: crypto.randomUUID() }
    save.mutate({ ...body, requestId: attempt.current.requestId })
  }

  return <>
    <PageIntro eyebrow="Project / Features" title="Design feature" description="Shape an idea, attach a design, and save it for implementation later."
      action={<Link className="button button-secondary" to={{ pathname: page, search: back.toString() }}><Icon name="back" /> Features</Link>} />
    <WorkspaceColumns context={<>
      <ContextCard title="Brainstorm" icon="chat"><ul className="compact-list"><li>Who needs this, and what gets in their way today?</li><li>What should change for them? What is out of scope?</li><li>Which outcomes would show that it works?</li></ul></ContextCard>
      <ContextCard title="What gets saved" icon="database"><p>The reviewed specification and any design link stay in this Prism project. GitHub publication and code implementation each have their own approval.</p></ContextCard>
    </>}>
      <form className="feature-designer" onSubmit={submit}>
        <section className="panel" aria-labelledby="design-brief-heading">
          <div className="panel-heading"><span className="icon-tile"><Icon name="file" /></span><div><h2 id="design-brief-heading">Feature brief</h2><p>Describe the problem, the desired behavior, and how to recognize success.</p></div></div>
          <fieldset className="feature-design-fields" disabled={busy || (mode === 'penpot-ai' && dispatched)}>
            <div className="form-field"><label htmlFor="design-feature-idea">Your idea</label>
              <textarea id="design-feature-idea" rows={4} maxLength={2000} value={idea} onChange={event => setIdea(event.target.value)}
                placeholder="What should change, and what should stay the same?" />
              <small>Generate specification sends this idea to the configured IBM model. You can also write the specification yourself.</small>
              <button type="button" className="button button-secondary" disabled={!idea.trim()} onClick={() => generation.mutate({ idea: idea.trim() })}>Generate specification with AI</button></div>
            <div className="form-field"><label htmlFor="design-feature-title">Feature name</label>
              <input id="design-feature-title" name="title" required maxLength={120} value={title} onChange={event => setTitle(event.target.value)} placeholder="e.g. Save dishes to a favorites list" /></div>
            <div className="form-field"><label htmlFor="design-feature-description">Specification</label>
              <textarea id="design-feature-description" name="description" rows={6} required maxLength={2000} value={description} onChange={event => setDescription(event.target.value)} /></div>
            <div className="form-field"><label htmlFor="design-feature-criteria">Acceptance criteria <small>(optional)</small></label>
              <textarea id="design-feature-criteria" name="criteria" rows={4} maxLength={564} aria-describedby="design-criteria-hint" value={criteria}
                onChange={event => { setCriteria(event.target.value); event.currentTarget.setCustomValidity('') }} />
              <small id="design-criteria-hint">Up to four observable outcomes, one per line (140 characters each).</small></div>
          </fieldset>
        </section>
        <section className="panel" aria-labelledby="design-attachment-heading">
          <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="design-attachment-heading">Design</h2><p>Link a file or create or edit one manually in its provider.</p></div><Badge tone="neutral">Optional</Badge></div>
          <fieldset className="feature-design-fields" disabled={busy}>
            <div className="form-field"><label htmlFor="design-feature-mode">Design option</label>
              <select id="design-feature-mode" value={mode} onChange={event => { setMode(event.target.value as DesignMode); setProvider(undefined); setAttachment('paste') }}>
                 <option value="none">Without visual design</option>
                 {account?.account.canManageWorkstation ? <option value="penpot-ai">Create design in Penpot with AI</option> : null}
                 <option value="existing">Attach existing design</option><option value="manual">Create or edit in provider (manual)</option>
               </select></div>
            {mode !== 'penpot-ai' && dispatched ? <p className="notice">Saving with this option does not attach the Penpot frame. Any existing canvas changes remain in Penpot.</p> : null}
            {mode === 'manual' ? <>
              <p className="notice">Prism cannot write to the design canvas. Open the provider, create or edit the file there, then paste its link below.</p>
              {connected.length ? <div className="button-row">{connected.map(item => <a key={item.id} className="button button-secondary" href={item.editor}
                target="_blank" rel="noreferrer" onClick={() => setProvider(item.id)}><McpProviderIcon provider={item.id} /> Open {item.name}</a>)}</div>
                : <p>No design connection is verified. <Link to={`${base}/connections?settings=1`}>Open Connectivity</Link> or attach a link you already have.</p>}
            </> : null}
            {mode === 'existing' ? <div className="form-field"><label htmlFor="design-feature-source">Design reference</label>
              <select id="design-feature-source" value={attachment} onChange={event => setAttachment(event.target.value)}>
                <option value="paste">Paste a design link</option>{links.map(item => <option key={item.id} value={item.id}>
                  {item.provider === 'Figma' ? 'Figma' : 'Penpot'} · {item.sourceUrl}
                </option>)}
              </select>
              {saved.isPending ? <small role="status">Loading this project’s saved links…</small>
                : saved.isError ? <small role="status">Saved links are unavailable; you can still paste a link.</small>
                  : saved.data?.truncated ? <small>Not all saved links are listed. Paste a link if it’s missing.</small>
                    : links.length === 0 ? <small>No design links saved for this project.</small> : null}
            </div> : null}
            {mode === 'penpot-ai' ? <>
              <div className="form-field"><label htmlFor="design-penpot-target">Penpot editor link</label>
                <input id="design-penpot-target" type="url" maxLength={2048} value={penpotUrl} disabled={dispatched || busy} onChange={event => setPenpotUrl(event.target.value)} />
                <small>Use the full local file address including the page and team. <a href="http://127.0.0.1:9001/" target="_blank" rel="noreferrer">Open Penpot</a> and connect the MCP plugin on the destination page.</small></div>
                {penpotUrl && !destination ? <p className="notice">Use a complete Penpot editor link on port 9001 with a file, page and team ID.</p> : null}
              <div className="form-field"><label htmlFor="design-penpot-session">Penpot plugin session ID</label>
                <input id="design-penpot-session" maxLength={128} value={session} autoComplete="off" disabled={busy || !!created} onChange={event => setSession(event.target.value)} /></div>
              {!dispatched ? <button type="button" className="button button-secondary" disabled={!readyBrief || busy}
                onClick={() => generation.mutate({ brief })}>Generate visual draft with IBM</button> : null}
              {currentVisual ? <>
                <PenpotLayoutPreview layout={currentVisual.layout} label="Proposed Penpot frame" />
                {created ? <p role="status">Frame confirmed. <a href={created.url} target="_blank" rel="noreferrer">Open and review it in Penpot</a>.</p>
                  : <><p>This writes one editable frame to the file and page shown above.</p>
                    <button type="button" className="button button-primary" disabled={busy || !session.trim() || !destination}
                      onClick={() => createFrame(currentVisual)}>{dispatched ? 'Retry / check Penpot frame' : 'Approve and create in Penpot'}</button></>}
              </> : visual ? <p>The specification changed. Generate a fresh visual draft before creating a frame.</p> : null}
              {createDesign.error ? <p className="notice error" role="alert">{createDesign.error.message}</p> : null}
              {dispatched ? <button type="button" className="button button-secondary" onClick={() => {
                if (!window.confirm('Start another design review? Any frame already written will stay in Penpot.')) return
                try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
                createDesign.reset()
                setVisual(undefined)
                setCreated(undefined)
                setDispatched(false)
              }}>Start a new design review</button> : null}
            </> : null}
            {(mode === 'existing' || mode === 'manual') && attachment === 'paste' ? <>
              <div className="form-field"><label htmlFor="design-feature-provider">Provider</label>
                <select id="design-feature-provider" value={active.id} onChange={event => setProvider(event.target.value as DesignProvider)}>
                  {providers.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
                </select></div>
              <div className="form-field"><label htmlFor="design-feature-url">Design link</label>
                <input id="design-feature-url" name="designUrl" type="url" required maxLength={2048} aria-describedby="design-url-hint" placeholder={active.editor} />
                <small id="design-url-hint">{active.id === 'Figma' ? 'Paste the URL of a Figma Design file or frame.' : 'Copy the full file address from your local Penpot editor (port 9001).'} Saving the link does not verify file access.</small></div>
            </> : null}
          </fieldset>
        </section>
        {generation.isPending ? <p role="status">Waiting for IBM…</p> : null}
        {generation.error ? <p className="notice error" role="alert">{generation.error.message}</p> : null}
        {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
        <label className="check-row"><input type="checkbox" checked={publish} disabled={busy} onChange={event => setPublish(event.target.checked)} /> Publish to GitHub board (review after saving)</label>
        <div className="button-row feature-design-actions"><button type="submit" className="button button-primary" disabled={busy || (mode === 'penpot-ai' && (!created || !currentVisual))}><Icon name="check" /> {save.isPending ? 'Saving…' : 'Save designed feature'}</button></div>
      </form>
    </WorkspaceColumns>
  </>
}
