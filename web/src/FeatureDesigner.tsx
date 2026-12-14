// Spec: 03_UI_UX_SPEC and ADR-33. Compose and attach a design before starting implementation.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useRef, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { deliveryPost, featureDeliveryRequest } from './featureDeliveryApi'
import { useDesignProviders } from './mcpConnectionStatus'
import { McpProviderIcon } from './McpProviderIcon'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

type DesignMode = 'none' | 'existing' | 'manual'
type DesignProvider = 'Figma' | 'PenpotLocal'
type Selection = { id: string; provider: string; sourceUrl: string }

/** Saves only operator-authored content; opening a design provider never gives Prism permission to edit. */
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
  const [mode, setMode] = useState<DesignMode>('none')
  const [provider, setProvider] = useState<DesignProvider>()
  const [attachment, setAttachment] = useState('paste')
  const attempt = useRef<{ content: string; requestId: string }>(undefined)
  const active = providers.find(item => item.id === provider) ?? connected[0] ?? providers[0]
  const saved = useQuery({ queryKey: ['project', projectId, 'source-selections'], enabled: mode === 'existing', retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ items: Selection[]; truncated: boolean }>(`${api}/source-selections`, { signal }) })
  const links = saved.data?.items.filter(item => providers.some(source => source.id === item.provider)) ?? []
  const save = useMutation({
    mutationFn: (body: object) => featureDeliveryRequest<{ featureId: string }>(`${api}/feature-briefs`, deliveryPost(body)),
    onSuccess: ({ featureId }) => {
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void navigate(`${page}/${featureId}`, { replace: true, state: { featureBriefSaved: true } })
    },
  })

  /** Holds the request ID stable on unchanged retry when a save response was lost. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (save.isPending) return
    const data = new FormData(event.currentTarget)
    const designUrl = String(data.get('designUrl') ?? '').trim()
    const body = {
      title: String(data.get('title') ?? '').trim(),
      description: String(data.get('description') ?? '').trim(),
      criteria: String(data.get('criteria') ?? '').split(/\r?\n/).map(line => line.trim()).filter(Boolean),
      ...(mode === 'existing' && attachment !== 'paste' ? { designSelectionId: attachment }
        : mode !== 'none' && designUrl ? { designUrl, designProvider: active.id } : {}),
    }
    if (body.criteria.length > 4 || body.criteria.some(line => line.length > 140)) {
      const criteria = event.currentTarget.elements.namedItem('criteria') as HTMLTextAreaElement
      criteria.setCustomValidity('Enter up to four criteria, each on one line with at most 140 characters.')
      criteria.reportValidity()
      return
    }
    const content = JSON.stringify(body)
    if (attempt.current?.content !== content) attempt.current = { content, requestId: crypto.randomUUID() }
    save.mutate({ ...body, requestId: attempt.current.requestId })
  }

  return <>
    <PageIntro eyebrow="Project / Features" title="Design feature" description="Shape an idea, attach a design, and save it for implementation later."
      action={<Link className="button button-secondary" to={{ pathname: page, search: back.toString() }}><Icon name="back" /> Features</Link>} />
    <WorkspaceColumns context={<>
      <ContextCard title="Brainstorm" icon="chat"><ul className="compact-list"><li>Who needs this, and what gets in their way today?</li><li>What should change for them? What is out of scope?</li><li>Which outcomes would show that it works?</li></ul></ContextCard>
      <ContextCard title="What gets saved" icon="database"><p>The brief and its design link stay in this Prism project. Saving does not contact AI, publish to GitHub or start implementation.</p><p>You can review and publish the issue separately from the saved feature.</p></ContextCard>
    </>}>
      <form className="feature-designer" onSubmit={submit}>
        <section className="panel" aria-labelledby="design-brief-heading">
          <div className="panel-heading"><span className="icon-tile"><Icon name="file" /></span><div><h2 id="design-brief-heading">Feature brief</h2><p>Describe the problem, the desired behavior, and how to recognize success.</p></div></div>
          <fieldset className="feature-design-fields" disabled={save.isPending}>
            <div className="form-field"><label htmlFor="design-feature-title">Feature name</label>
              <input id="design-feature-title" name="title" required maxLength={120} placeholder="e.g. Save dishes to a favorites list" /></div>
            <div className="form-field"><label htmlFor="design-feature-description">Description</label>
              <textarea id="design-feature-description" name="description" rows={6} required maxLength={2000} placeholder="Who needs this? What should happen? What is out of scope?" /></div>
            <div className="form-field"><label htmlFor="design-feature-criteria">Acceptance criteria <small>(optional)</small></label>
              <textarea id="design-feature-criteria" name="criteria" rows={4} maxLength={564} aria-describedby="design-criteria-hint" onChange={event => event.currentTarget.setCustomValidity('')} />
              <small id="design-criteria-hint">Up to four observable outcomes, one per line (140 characters each).</small></div>
          </fieldset>
        </section>
        <section className="panel" aria-labelledby="design-attachment-heading">
          <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="design-attachment-heading">Design</h2><p>Link a file or create or edit one manually in its provider.</p></div><Badge tone="neutral">Optional</Badge></div>
          <fieldset className="feature-design-fields" disabled={save.isPending}>
            <div className="form-field"><label htmlFor="design-feature-mode">Design option</label>
              <select id="design-feature-mode" value={mode} onChange={event => { setMode(event.target.value as DesignMode); setProvider(undefined); setAttachment('paste') }}>
                <option value="none">No design yet</option><option value="existing">Attach existing design</option><option value="manual">Create or edit in provider (manual)</option>
              </select></div>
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
            {mode !== 'none' && attachment === 'paste' ? <>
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
        {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
        <div className="button-row feature-design-actions"><button type="submit" className="button button-primary" disabled={save.isPending}><Icon name="check" /> {save.isPending ? 'Saving…' : 'Save brief in Prism'}</button></div>
      </form>
    </WorkspaceColumns>
  </>
}
