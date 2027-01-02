// Spec: 03_UI_UX_SPEC and ADR-33. Compose and attach a design before starting implementation.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { deliveryPost, featureDeliveryRequest, useFeatureDelivery } from './featureDeliveryApi'
import { useDesignProviders } from './mcpConnectionStatus'
import { McpProviderIcon } from './McpProviderIcon'
import { Badge, BusyStatus, ContextCard, CreateDialog, Icon, PageIntro, Spinner, WorkspaceColumns } from './WorkspaceUi'
import { ToggleSwitch } from './ToggleSwitch'
import { useWorkspaceSession } from './workspaceSessionContext'
import { PenpotLayoutPreview, PenpotPreviewControls, type PenpotLayout } from './PenpotLayoutPreview'
import { PenpotEditorHelp } from './PenpotEditorHelp'
import { ProjectBrain } from './ProjectBrain'
import { useTrackerSettings } from './projectTrackerApi'

type DesignMode = 'none' | 'existing' | 'manual' | 'penpot-ai'
type DesignProvider = 'Figma' | 'PenpotLocal'
type Selection = { id: string; provider: string; sourceUrl: string }
type Specification = { title: string; description: string; criteria: string[] }
type CreatedDesign = { designOperationId: string; url: string; frameId: string }
type VisualDraft = { brief: Specification; layout: PenpotLayout; requestId: string; usageGroup?: string }
type Recovery = { visual: VisualDraft; url: string; label?: string; created?: CreatedDesign; saveId?: string; direct?: boolean }
type Revision = { featureId: string; expectedRevision: string; brief: Specification; previousUrl: string }
type Destination = { status: string; url?: string; fileName?: string; pageName?: string; direct?: boolean }
type GenerationContext = { registry: string; repository: string; schema: string; commit?: string; limited: boolean;
  playbook?: string; pattern?: string; sources: { label: string; url?: string; revision?: string; evidenceId?: number }[] }
type ProjectFit = { fit: 'fits' | 'overlap' | 'needsReview' | 'unverified'; summary: string; evidenceIds: number[]; assumptions: string[] }
const fitLabels = { fits: 'Fits the sampled project', overlap: 'Overlaps existing work', needsReview: 'Needs review', unverified: 'Fit could not be verified' }
const designSteps = ['Specification', 'Project fit', 'Visual design']
const localPenpot = 'http://127.0.0.1:9001/'
export type WizardDesign = Specification & { designOperationId?: string; designSelectionId?: string; designUrl?: string;
  designProvider?: DesignProvider; designPreview?: PenpotLayout; confirmedFrameUrl?: string; usageGroup: string }
type WizardDesignStep = { request: string; selection?: WizardDesign; recoveryKey: string; active: boolean; canManage: boolean;
  savedBrief?: { featureId: string; updatedAt: string; specification: Specification }; attaching?: boolean; attachError?: Error | null;
  onBack: () => void; onSkip: () => void; onContinue: (design: WizardDesign) => void }

const penpotInstructions: Record<string, string> = {
  PluginNotConnected: 'Connect the Penpot editor to save. The local bridge is running, but the plugin isn’t connected in an open Penpot file.',
  OutsideDesignSpace: 'Open a file in this project’s Penpot design space and connect the plugin there.',
  DifferentTarget: 'Open this project’s design file in Penpot and connect the plugin there.',
  MultipleSessions: 'More than one Penpot tab is connected to MCP. Leave only the destination tab connected.',
  EditorRequired: 'Open a design page in the connected Penpot tab.',
  ConnectPenpotAccount: 'MCP found the open page. Connect your Penpot account in Connectivity so Prism can verify its team and build the link.',
  TeamUnverified: 'Prism could not verify the team for the open file. Check that the connected Penpot account can read it.',
  PenpotEditRequired: 'The saved Penpot account needs edit permission on the project’s design file.',
  SignInRequired: 'Penpot no longer accepts the saved token. Check the Penpot account in Connectivity.',
  McpUnavailable: 'The local Penpot MCP server is not responding. Start infra/penpot-mcp-local.ps1 and check again.',
}

/** A retry after reload keeps the exact same canvas operation and destination. */
function recoverDesign(key: string): Recovery | undefined {
  try {
    const value = JSON.parse(sessionStorage.getItem(key) ?? 'null') as Recovery | null
    return value?.visual?.brief && value.visual.layout && typeof value.url === 'string' ? value : undefined
  } catch { return undefined }
}

/** Keeps specification review, optional canvas approval and local save independent. */
type PenpotLinks = { penpotSpaceUrl?: string; penpotCanvasUrl?: string }

export function FeatureDesigner({ projectId, revise, ...penpot }: { projectId: string; revise?: string } & PenpotLinks) {
  return revise ? <ReviseDesign projectId={projectId} featureId={revise} {...penpot} />
    : <DesignForm projectId={projectId} {...penpot} />
}

/** Reuses the existing specification, preview and confirmed canvas workflow without leaving the wizard. */
export function FeatureWizardDesign({ projectId, step, ...penpot }: { projectId: string; step: WizardDesignStep } & PenpotLinks) {
  return <DesignForm projectId={projectId} {...penpot} wizard={step} />
}

/** Loads the current saved revision before allowing another canvas write. */
function ReviseDesign({ projectId, featureId, ...penpot }: { projectId: string; featureId: string } & PenpotLinks) {
  const delivery = useFeatureDelivery(projectId, featureId)
  const reference = useQuery({ queryKey: ['project', projectId, 'design-link', featureId], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ canRecreate: boolean; url: string }>(
      `/api/v1/projects/${projectId}/features/${encodeURIComponent(featureId)}/delivery/design`, { signal }) })
  const account = useWorkspaceSession()
  if (delivery.isPending || reference.isPending) return <BusyStatus>Loading the saved specification…</BusyStatus>
  const brief = delivery.data
  if (!brief || !reference.data?.canRecreate || !account?.account.canManageWorkstation) return <p className="notice">
    {delivery.error?.message ?? reference.error?.message ?? 'This design can only be recreated before publication or implementation.'}{' '}
    <Link to={`/projects/${projectId}/features/${encodeURIComponent(featureId)}?tab=design`}>Back to design</Link>
  </p>
  return <DesignForm key={`${featureId}:${brief.updatedAt}`} projectId={projectId} {...penpot} revision={{ featureId, expectedRevision: brief.updatedAt,
    brief: { title: brief.proposal.title, description: brief.proposal.description, criteria: brief.proposal.acceptanceCriteria }, previousUrl: reference.data.url }} />
}

function DesignForm({ projectId, revision, penpotSpaceUrl, penpotCanvasUrl, wizard }: { projectId: string; revision?: Revision; wizard?: WizardDesignStep } & PenpotLinks) {
  const base = `/projects/${projectId}`
  const page = `${base}/features`
  const api = `/api/v1${base}`
  const location = useLocation()
  const back = new URLSearchParams(typeof location.state?.featureListSearch === 'string' ? location.state.featureListSearch : '')
  const sourceRequest = wizard?.request ?? (typeof location.state?.featureRequest === 'string' ? location.state.featureRequest : '')
  const initialRequest = sourceRequest.slice(0, 2000)
  const fromNewFeature = location.state?.fromNewFeature === true
  const navigate = useNavigate()
  const cache = useQueryClient()
  const providers = useDesignProviders(projectId)
  const connected = providers.filter(item => item.connected)
  const account = useWorkspaceSession()
  const tracker = useTrackerSettings(projectId)
  const autoSync = tracker.data?.active?.autoSync === true
  const shareToBoard = !autoSync && !revision && account?.account.canManageWorkstation && tracker.data?.active?.provider === 'GitHubProjects'
  const recoveryKey = wizard?.recoveryKey ?? `devprism.penpot.review.${account?.account.id ?? 'signed-out'}.${projectId}${revision ? `.${revision.featureId}.${revision.expectedRevision}` : ''}`
  const canGenerate = wizard?.canManage ?? true
  const savedBrief = wizard?.savedBrief
  const canWriteCanvas = canGenerate && account?.account.canManageWorkstation === true
  const [recovered] = useState(() => canWriteCanvas ? recoverDesign(recoveryKey) : undefined)
  const [previous] = useState(wizard?.selection)
  const [usageGroup] = useState(() => recovered?.visual.usageGroup ?? previous?.usageGroup ?? crypto.randomUUID())
  const [mode, setMode] = useState<DesignMode>(recovered || revision || previous?.designPreview || previous?.designOperationId ? 'penpot-ai'
    : previous?.designSelectionId || previous?.designUrl ? 'existing' : 'none')
  const [provider, setProvider] = useState<DesignProvider | undefined>(previous?.designProvider)
  const [attachment, setAttachment] = useState(previous?.designSelectionId ?? 'paste')
  const [attachmentUrl, setAttachmentUrl] = useState(previous?.designUrl ?? '')
  const [idea, setIdea] = useState(initialRequest)
  const [title, setTitle] = useState(savedBrief?.specification.title ?? recovered?.visual.brief.title ?? revision?.brief.title ?? previous?.title ?? '')
  const [description, setDescription] = useState(savedBrief?.specification.description ?? recovered?.visual.brief.description ?? revision?.brief.description ?? previous?.description ?? initialRequest)
  const [criteria, setCriteria] = useState((savedBrief?.specification.criteria ?? recovered?.visual.brief.criteria ?? revision?.brief.criteria ?? previous?.criteria)?.join('\n') ?? '')
  const [publish, setPublish] = useState(false)
  const [lockedUrl, setLockedUrl] = useState(recovered?.url ?? '')
  const [lockedDirect, setLockedDirect] = useState(recovered?.direct ?? false)
  const [lockedLabel, setLockedLabel] = useState(recovered?.label)
  const [manualCheck, setManualCheck] = useState(false)
  const [usePenpotLibrary, setUsePenpotLibrary] = useState(false)
  const [context, setContext] = useState<GenerationContext>()
  const [assessment, setAssessment] = useState<{ fit: ProjectFit; idea: string; context?: GenerationContext }>()
  const [designStep, setDesignStep] = useState(() => recovered || previous?.designPreview || previous?.designOperationId || previous?.designUrl || previous?.designSelectionId ? 2 : 0)
  const visualStep = !wizard || designStep === 2
  const [visual, setVisual] = useState(() => recovered?.visual ?? (previous?.designPreview ? {
    brief: { title: previous.title, description: previous.description, criteria: previous.criteria }, layout: previous.designPreview,
    requestId: crypto.randomUUID(), usageGroup,
  } : undefined))
  const [dispatched, setDispatched] = useState(Boolean(recovered))
  const [created, setCreated] = useState(recovered?.created)
  const [canvasSaveId, setCanvasSaveId] = useState(recovered?.saveId)
  const [confirmExit, setConfirmExit] = useState(false)
  const [suggestion, setSuggestion] = useState<Specification>()
  const attempt = useRef<{ content: string; requestId: string }>(undefined)
  const designHeading = useRef<HTMLHeadingElement>(null)
  const wizardActive = wizard?.active
  useEffect(() => { if (wizardActive) designHeading.current?.focus() }, [wizardActive, designStep])
  // Keep Penpot selectable during an API outage; creating a frame still checks the exact editor destination.
  const choices = wizard ? providers.filter(item => item.connected || item.id === 'PenpotLocal') : providers
  const active = choices.find(item => item.id === provider) ?? choices.find(item => item.id === 'PenpotLocal' && penpotSpaceUrl) ?? choices[0]
  const saved = useQuery({ queryKey: ['project', projectId, 'source-selections'], enabled: (mode === 'existing' || mode === 'penpot-ai') && (wizard?.active ?? true), retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ items: Selection[]; truncated: boolean }>(`${api}/source-selections`, { signal }) })
  const links = saved.data?.items.filter(item => choices.some(source => source.id === item.provider)) ?? []
  const linkedAssets = visual?.layout.layers.some(layer => layer.assetId || layer.colorToken)
  const preferDirect = Boolean(penpotCanvasUrl) && !usePenpotLibrary && !linkedAssets
  const target = useQuery({ queryKey: ['project', projectId, 'penpot-canvas-destination', recoveryKey, penpotCanvasUrl, preferDirect],
    enabled: mode === 'penpot-ai' && visualStep && !dispatched && (wizard?.active ?? true) && canWriteCanvas,
    retry: false, gcTime: 0, refetchOnWindowFocus: true, refetchOnReconnect: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Destination>(`${api}/feature-briefs/penpot/destination${penpotCanvasUrl && (!revision || preferDirect) ? `?fileUrl=${encodeURIComponent(penpotCanvasUrl)}${preferDirect ? '&direct=true' : ''}` : ''}`, { method: 'POST', signal }) })
  const generation = useMutation({
    mutationFn: (input: { idea: string } | { brief: Specification; penpotUrl?: string }) => featureDeliveryRequest<{ specification?: Specification; layout?: PenpotLayout; context?: GenerationContext; assessment?: ProjectFit }>(
      `${api}/feature-briefs/generate`, deliveryPost('idea' in input ? { allowIbm: true, visual: false, idea: input.idea, usageGroup }
        : { allowIbm: true, visual: true, ...input.brief, usageGroup, penpotUrl: input.penpotUrl })),
    onMutate: input => { setSuggestion(undefined); if ('idea' in input) { setContext(undefined); setAssessment(undefined) } },
    onSuccess: (result, input) => {
      if (result.specification) {
        setContext(result.context)
        setSuggestion(result.specification)
        if (result.assessment && 'idea' in input) setAssessment({ fit: result.assessment, idea: input.idea, context: result.context })
      } else if (result.layout && 'brief' in input) {
        if (!wizard) setContext(result.context)
        setVisual({ brief: input.brief, layout: result.layout, requestId: crypto.randomUUID(), usageGroup })
        setCreated(undefined)
        setDispatched(false)
      }
    },
  })
  const createDesign = useMutation({
    mutationFn: ({ draft, url, direct }: { draft: VisualDraft; url: string; label?: string; direct: boolean }) => featureDeliveryRequest<CreatedDesign>(`${api}/feature-briefs/penpot`,
      deliveryPost({ ...draft, approved: true, targetUrl: url, direct, featureId: savedBrief?.featureId ?? revision?.featureId,
        expectedRevision: savedBrief?.updatedAt ?? revision?.expectedRevision, attachSuggestionDesign: Boolean(savedBrief) })),
    onSuccess: (design, input) => {
      setCreated(design)
      const requestId = canvasSaveId ?? crypto.randomUUID()
      setCanvasSaveId(requestId)
      try { sessionStorage.setItem(recoveryKey, JSON.stringify({ visual: input.draft, url: input.url, created: design,
        label: input.label, saveId: requestId, direct: input.direct })) } catch { /* The operation still has a server receipt. */ }
      if (!wizard) save.mutate({ ...input.draft.brief, requestId, designOperationId: design.designOperationId })
    },
  })
  const save = useMutation({
    mutationFn: (body: Specification & { requestId: string; designOperationId?: string; designSelectionId?: string; designUrl?: string; designProvider?: DesignProvider; designPreview?: PenpotLayout }) =>
      featureDeliveryRequest<{ featureId: string }>(`${api}/feature-briefs`, deliveryPost({ ...body,
        featureId: revision?.featureId, expectedRevision: revision?.expectedRevision, usageGroup })),
    onSuccess: ({ featureId }, body) => {
      try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'design-link', featureId] })
      const designSaved = body.designOperationId ? 'penpot' : body.designPreview ? 'preview' : body.designUrl || body.designSelectionId ? 'link' : 'brief'
        const reviewPublication = !autoSync && (shareToBoard || publish)
       void navigate(`${page}/${featureId}${designSaved !== 'brief' && !reviewPublication ? '?tab=design' : ''}`, { replace: true,
         state: { designSaved, reviewBriefPublication: reviewPublication, featureListSearch: back.toString() || '?view=prism' } })
    },
  })

  const brief = { title: title.trim(), description: description.trim(), criteria: criteria.split(/\r?\n/).map(line => line.trim()).filter(Boolean) }
  const readyBrief = Boolean(brief.title && brief.description && brief.criteria.length <= 4 && brief.criteria.every(line => line.length <= 140))
  const currentVisual = visual && JSON.stringify(visual.brief) === JSON.stringify(brief) ? visual : undefined
  const writing = save.isPending || createDesign.isPending
  const busy = writing || generation.isPending || wizard?.attaching === true
  const destination = dispatched ? lockedUrl : target.data?.status === 'Ready' && !target.isError ? target.data.url : undefined
  const direct = dispatched ? lockedDirect : target.data?.direct === true
  const destinationLabel = dispatched ? lockedLabel : target.data?.fileName && target.data.pageName ? `${target.data.fileName} / ${target.data.pageName}` : undefined
  const savedPenpot = links.filter(item => item.provider === 'PenpotLocal')
  const penpotEntry = destination ?? revision?.previousUrl ?? penpotCanvasUrl ?? penpotSpaceUrl ?? (savedPenpot.length === 1 ? savedPenpot[0].sourceUrl : localPenpot)
  const showSave = mode !== 'penpot-ai' || Boolean(currentVisual && (created || !dispatched && !revision))
  const saveLabel = wizard ? mode === 'none' ? savedBrief ? 'Continue to review' : 'Save specification' : 'Save design'
    : mode !== 'penpot-ai' ? 'Save feature' : created ? 'Retry saving feature' : 'Save feature and preview in Prism'
  const exit = revision ? `${page}/${revision.featureId}?tab=design` : { pathname: fromNewFeature ? `${page}/new` : page, search: fromNewFeature ? '' : back.toString() }
  function leave() {
    void navigate(exit, { state: fromNewFeature ? { featureListSearch: back.toString(), featureRequest: sourceRequest } : undefined })
  }

  /** Closing a generated preview is explicit; an in-flight or recoverable canvas write is kept intact. */
  function closeDesigner() {
    if (busy) return
    if (!dispatched && (visual || (!revision && (idea !== initialRequest || title || description !== initialRequest || criteria))
      || (revision && JSON.stringify(revision.brief) !== JSON.stringify(brief)))) setConfirmExit(true)
    else leave()
  }

  useEffect(() => {
    if (!dispatched || !visual || !destination) return
    try { sessionStorage.setItem(recoveryKey, JSON.stringify({ visual, url: destination, created, label: destinationLabel, saveId: canvasSaveId, direct })) } catch { /* The operation still has a server receipt. */ }
  }, [canvasSaveId, created, destination, destinationLabel, direct, dispatched, recoveryKey, visual])

  /** Preserves the destination of an ambiguous write until explicitly abandoning the association. */
  function createFrame(draft: VisualDraft) {
    if (!destination) return
    try { sessionStorage.setItem(recoveryKey, JSON.stringify({ visual: draft, url: destination, label: destinationLabel, direct })) } catch { /* Optional browser storage. */ }
    setDispatched(true)
    setLockedUrl(destination)
    setLockedDirect(direct)
    setLockedLabel(destinationLabel)
    createDesign.mutate({ draft, url: destination, label: destinationLabel, direct })
  }

  /** Holds the request ID stable on unchanged retry when a save response was lost. */
  function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (wizard && !visualStep) {
      if (!busy && readyBrief) setDesignStep(step => step + 1)
      return
    }
    if (busy || !showSave) return
    const designUrl = attachmentUrl.trim()
    const body = {
      ...brief,
      ...(mode === 'penpot-ai' && created ? { designOperationId: created.designOperationId }
        : mode === 'penpot-ai' && currentVisual ? { designPreview: currentVisual.layout }
        : mode === 'existing' && attachment !== 'paste' ? { designSelectionId: attachment }
          : (mode === 'existing' || mode === 'manual') && designUrl && active ? { designUrl, designProvider: active.id } : {}),
    }
    if (body.criteria.length > 4 || body.criteria.some(line => line.length > 140)) {
      const criteria = event.currentTarget.elements.namedItem('criteria') as HTMLTextAreaElement
      criteria.setCustomValidity('Enter up to four criteria, each on one line with at most 140 characters.')
      criteria.reportValidity()
      return
    }
    if (wizard) {
      if ((mode === 'existing' || mode === 'manual') &&
          (attachment === 'paste' ? !active || !designUrl : !links.some(item => item.id === attachment))) return
      wizard.onContinue({ ...body, usageGroup, confirmedFrameUrl: mode === 'penpot-ai' ? created?.url : undefined })
      return
    }
    if (mode === 'penpot-ai' && created) {
      const requestId = canvasSaveId ?? crypto.randomUUID()
      setCanvasSaveId(requestId)
      save.mutate({ ...body, requestId })
      return
    }
    const content = JSON.stringify(body)
    if (attempt.current?.content !== content) attempt.current = { content, requestId: crypto.randomUUID() }
    save.mutate({ ...body, requestId: attempt.current.requestId })
  }

  const designOptions = <div className="form-field"><label htmlFor="design-feature-mode">Design option</label>
    <select id="design-feature-mode" value={mode} disabled={busy} onChange={event => {
      setMode(event.target.value as DesignMode)
      setProvider(undefined)
      setAttachment('paste')
    }}>
      <option value="none">Without visual design</option>
      {canWriteCanvas && (!wizard || choices.some(item => item.id === 'PenpotLocal')) ? <option value="penpot-ai">Create design in Penpot with AI</option> : null}
      {(!wizard || choices.length > 0) ? <><option value="existing">Attach existing design</option><option value="manual">Create or edit in provider (manual)</option></> : null}
    </select>
  </div>
  const form = <form className="feature-designer" onSubmit={submit}>
         {wizard ? <section className="panel" aria-labelledby="design-attachment-heading">
           <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div>
             <h2 id="design-attachment-heading" ref={designHeading} tabIndex={-1}>Design · {designSteps[designStep]}</h2>
             <p>Step {designStep + 1} of {designSteps.length}</p></div></div>
           <ol className="design-substeps" aria-label="Design steps">{designSteps.map((label, index) => <li key={label} aria-current={index === designStep ? 'step' : undefined}>{label}</li>)}</ol>
           {visualStep ? designOptions : null}
            {visualStep && mode !== 'none' ? <p className="secondary">{savedBrief ? 'Save design attaches it to the saved feature and continues to plan review.'
              : 'Save design keeps your selection for the review step. The feature is saved when you confirm there.'}</p> : null}
         </section> : null}
          <section className="panel" aria-labelledby="design-brief-heading" hidden={Boolean(wizard && designStep !== 0)}>
           <div className="panel-heading"><span className="icon-tile"><Icon name="file" /></span><div><h2 id="design-brief-heading">Feature brief</h2><p>Describe the problem, the desired behavior, and how to recognize success.</p></div>
               {canGenerate && !savedBrief ? <div className="wizard-inline-actions"><button type="button" className="button" aria-busy={generation.isPending && generation.variables && 'idea' in generation.variables} disabled={busy || !idea.trim() || (mode === 'penpot-ai' && dispatched)}
               aria-describedby="design-idea-sharing" onClick={() => generation.mutate({ idea: idea.trim() })}>
                {generation.isPending && generation.variables && 'idea' in generation.variables ? <><Spinner small /> Reviewing project and drafting…</> : 'Generate specification with AI'}</button></div> : null}
           </div>
          {sourceRequest.length > initialRequest.length ? <p className="notice">This brief starts with the first 2,000 characters of your request. The full text is still available under Back to request.</p> : null}
           <fieldset className="feature-design-fields" disabled={Boolean(wizard && designStep !== 0) || writing || (mode === 'penpot-ai' && dispatched)}>
              {canGenerate && !savedBrief ? <div className="form-field"><label htmlFor="design-feature-idea">Your idea</label>
              <textarea id="design-feature-idea" rows={4} maxLength={2000} value={idea} onChange={event => setIdea(event.target.value)}
                placeholder="What should change, and what should stay the same?" />
                 <small id="design-idea-sharing">IBM first assesses how the request fits the project, then drafts a specification. Both steps use your input and available project excerpts. You can also write the specification yourself.</small></div> : null}
             {generation.error && generation.variables && 'idea' in generation.variables ? <p className="notice error" role="alert">{generation.error.message}</p> : null}
             {suggestion ? <section className="notice" aria-label="Suggested specification">
               <div className="panel-heading"><div><strong>{suggestion.title}</strong></div>
                 <div className="wizard-inline-actions"><button className="button" type="button" disabled={busy} onClick={() => {
                   setTitle(suggestion.title)
                   setDescription(suggestion.description)
                   setCriteria(suggestion.criteria.join('\n'))
                   setSuggestion(undefined)
                 }}>Use suggested specification</button></div>
               </div>
               <p role="status">Specification ready to review. Your edits have not changed.{generation.variables && 'idea' in generation.variables && generation.variables.idea !== idea.trim() ? ' This suggestion uses your earlier idea.' : ''}</p>
               <p className="record-text">{suggestion.description}</p>
               {suggestion.criteria.length ? <ul className="compact-list">{suggestion.criteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul> : null}
              </section> : null}
            <div className="form-field"><label htmlFor="design-feature-title">Feature name</label>
               <input id="design-feature-title" name="title" required maxLength={120} value={title} readOnly={Boolean(savedBrief)} onChange={event => setTitle(event.target.value)} placeholder="e.g. Save dishes to a favorites list" /></div>
            <div className="form-field"><label htmlFor="design-feature-description">Specification</label>
               <textarea id="design-feature-description" name="description" rows={6} required maxLength={2000} value={description} readOnly={Boolean(savedBrief)} onChange={event => setDescription(event.target.value)} /></div>
            <div className="form-field"><label htmlFor="design-feature-criteria">Acceptance criteria <small>(optional)</small></label>
               <textarea id="design-feature-criteria" name="criteria" rows={4} maxLength={564} aria-describedby="design-criteria-hint" value={criteria} readOnly={Boolean(savedBrief)}
                onChange={event => { setCriteria(event.target.value); event.currentTarget.setCustomValidity('') }} />
              <small id="design-criteria-hint">Up to four observable outcomes, one per line (140 characters each).</small></div>
          </fieldset>
          </section>
          {!wizard || designStep === 1 ? <section className="panel" aria-label="Project fit review">
             {assessment && assessment.idea === idea.trim() ? <div className="notice">
               <h3>{fitLabels[assessment.fit.fit]}</h3><p className="record-text">{assessment.fit.summary}</p>
               {assessment.fit.assumptions.length ? <><strong>Assumptions to review</strong><ul>{assessment.fit.assumptions.map((item, index) => <li key={index}>{item}</li>)}</ul></> : null}
               {assessment.context?.sources.filter(source => assessment.fit.evidenceIds.includes(source.evidenceId ?? 0)).map(source =>
                 <p key={source.evidenceId}><a href={source.url} target="_blank" rel="noreferrer">{source.label}</a></p>)}
             </div> : <p className="secondary">Local matches appear below. Generate a specification to also get an AI assessment of project fit.</p>}
             {context ? <details className="form-divider" open={context.repository !== 'Ready' || undefined}>
             <summary>Project context used for this draft</summary>
              <p>Prism registry: {context.registry} · Repository: {context.repository}{context.commit ? ` @ ${context.commit.slice(0, 12)}` : ''} · Schema: {context.schema === 'SampledFromCode' ? 'sampled from code' : 'not observed'}.{context.limited ? ' Bounded sample.' : ''}</p>
              {context.pattern ? <p>Web feature playbook: {context.pattern} · {context.playbook}</p> : null}
             {context.sources.length ? <ul className="compact-list">{context.sources.map((source, index) => <li key={index}>
               {source.url?.startsWith('/') ? <Link to={source.url}>{source.label}</Link>
                 : source.url ? <a href={source.url} target="_blank" rel="noreferrer">{source.label}</a> : source.label}
             </li>)}</ul> : null}
            </details> : null}
             <ProjectBrain projectId={projectId} exclude={savedBrief?.featureId ?? revision?.featureId} text={[title, description || idea, criteria].join('\n')} />
           </section> : null}
         {!wizard || mode !== 'none' && visualStep ? <section className="panel" aria-labelledby={wizard ? 'design-provider-heading' : 'design-attachment-heading'}>
          <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div>
            {wizard ? <h3 id="design-provider-heading">{mode === 'penpot-ai' ? 'Penpot preview' : 'Design reference'}</h3>
              : <><h2 id="design-attachment-heading">Design</h2><p>Create a frame in Penpot or attach an existing design.</p></>}
              {mode === 'penpot-ai' ? <p>IBM uses the reviewed specification and a sample of this project’s existing work and code.{destination && !direct && !dispatched
                ? ' It also receives available color tokens and references to components and images from the checked Penpot page.' : ''}</p> : null}
          </div>
             {mode === 'penpot-ai' && !dispatched ? <div className="wizard-inline-actions"><button type="button" className="button" aria-busy={generation.isPending && generation.variables && 'brief' in generation.variables} disabled={!readyBrief || busy}
                onClick={() => generation.mutate({ brief, penpotUrl: direct ? undefined : destination })}>{generation.isPending && generation.variables && 'brief' in generation.variables
                ? <><Spinner small /> Generating visual draft…</> : visual ? 'Regenerate preview with IBM' : 'Generate visual draft with IBM'}</button></div> : null}
          </div>
          <fieldset className="feature-design-fields" disabled={busy}>
             {revision ? <p><a href={revision.previousUrl} target="_blank" rel="noreferrer">Open previous frame in Penpot</a></p> : !wizard ? designOptions : null}
            {mode !== 'penpot-ai' && dispatched ? <p className="notice">Saving with this option does not attach the Penpot frame. Any existing canvas changes remain in Penpot.</p> : null}
            {mode === 'manual' ? <>
              <p className="notice">Create or edit the design in the provider, then paste its link below.</p>
               {(wizard ? choices : connected).length ? <div className="button-row">{(wizard ? choices : connected).map(item => <a key={item.id} className="button button-secondary" href={item.id === 'PenpotLocal' ? penpotSpaceUrl ?? item.editor : item.editor}
                target="_blank" rel="noreferrer" onClick={() => setProvider(item.id)}><McpProviderIcon provider={item.id} /> Open {item.name}</a>)}</div>
                : <p>No design connection is verified. <Link to={`${base}/connections?settings=1`}>Open Connectivity</Link> or attach a link you already have.</p>}
            </> : null}
            {mode === 'existing' ? <div className="form-field"><label htmlFor="design-feature-source">Design reference</label>
              <select id="design-feature-source" value={attachment} onChange={event => setAttachment(event.target.value)}>
                <option value="paste">Paste a design link</option>{links.map(item => <option key={item.id} value={item.id}>
                  {item.provider === 'Figma' ? 'Figma' : 'Penpot'} · {item.sourceUrl}
                </option>)}
              </select>
              {saved.isFetching && !saved.data ? <BusyStatus>Loading this project’s saved links…</BusyStatus>
                : saved.isError ? <small role="status">Saved links are unavailable; you can still paste a link.</small>
                  : saved.data?.truncated ? <small>Not all saved links are listed. Paste a link if it’s missing.</small>
                    : links.length === 0 ? <small>No design links saved for this project.</small> : null}
            </div> : null}
            {mode === 'penpot-ai' ? <>
               <div className="form-field"><strong>Penpot destination</strong>
                 {penpotCanvasUrl && !dispatched ? <label className="secondary"><input type="checkbox" checked={usePenpotLibrary}
                   onChange={event => { setManualCheck(false); setUsePenpotLibrary(event.target.checked) }} /> Use the connected editor and its Penpot library</label> : null}
                {destination ? <div>
                  <p><a href={destination} target="_blank" rel="noreferrer">{destinationLabel ?? 'Open the reviewed Penpot page'}</a></p>
                  <details><summary>Exact destination link</summary><p className="record-text"><code>{destination}</code></p></details>
               </div>
                    : <div>{target.isFetching ? <BusyStatus>Checking the Penpot destination…</BusyStatus>
                     : <p role="status">{target.error?.message ?? penpotInstructions[target.data?.status ?? ''] ?? 'Prism could not verify the Penpot destination.'}</p>}
                     {!dispatched && !revision ? <small>You can still save the preview and specification in Prism without Penpot.</small> : null}</div>}
                 <div className="button-row">
                   <a className="button button-secondary" href={created?.url ?? penpotEntry} target="_blank" rel="noreferrer">
                      {created ? 'Open frame in Penpot' : destination ? 'Open destination in Penpot' : penpotCanvasUrl ? 'Open design file in Penpot' : penpotSpaceUrl ? 'Open Penpot project' : 'Open Penpot'}
                   </a>
                    {!dispatched ? <button type="button" className="button button-secondary" aria-busy={target.isFetching} disabled={busy || target.isFetching} onClick={() => {
                     setManualCheck(false)
                     void target.refetch().then(() => setManualCheck(true))
                   }}>{target.isFetching ? 'Checking Penpot…' : 'Check Penpot destination'}</button> : null}
                 </div>
                 {manualCheck && !target.isFetching && !dispatched ? <small role="status">{destination ? 'Penpot page verified. Use Open destination in Penpot to open it.' : 'Check finished. Open Penpot and connect the plugin in the page where you want the frame.'}</small> : null}
                 {!dispatched && !destination && !direct ? <PenpotEditorHelp url={penpotEntry} open={target.data?.status === 'PluginNotConnected'} retry="Check Penpot destination" /> : null}
                {!dispatched && (target.data?.status === 'ConnectPenpotAccount' || target.data?.status === 'TeamUnverified')
                  ? <Link to={`${base}/connections?provider=penpot&settings=1`}>Open Penpot settings</Link> : null}
                 {!dispatched && destination ? <small>{direct ? 'Prism saves directly to this file using the saved Penpot account. The editor can stay closed.' : 'Prism uses this connected tab to create the frame. Keep it open and make sure your account can edit the file.'}</small> : null}
              </div>
               {generation.error && generation.variables && 'brief' in generation.variables ? <p className="notice error" role="alert">{generation.error.message}</p> : null}
              {!dispatched && !readyBrief ? <small>Generate a specification or fill in the feature name and specification above first.</small> : null}
               {currentVisual ? <>
                   <div role="status"><Badge tone={created ? 'good' : 'neutral'}>{created ? 'Saved in Penpot' : dispatched ? 'Penpot write not yet confirmed' : 'Prism preview only · not saved in Penpot'}</Badge></div>
                   {!created && !dispatched ? <p>{destination
                     ? 'Save this preview as an editable frame on the verified Penpot page. You don’t need to regenerate it.'
                     : 'Opening the Penpot project won’t copy this preview. Open or create a file there, connect the plugin, then use Check Penpot destination to enable saving.'}</p> : null}
                   <PenpotLayoutPreview layout={currentVisual.layout} label="Proposed Penpot frame" />
                   {generation.variables && 'brief' in generation.variables && generation.variables.penpotUrl ? <p>Generated using the checked Penpot page and its libraries.</p>
                      : destination && !direct && !created && !dispatched ? <p>Regenerate now to include the checked Penpot page’s tokens and assets.</p> : null}
                   <div className="button-row">
                      {!created && (destination || dispatched) ? <button type="button" className="button button-primary" aria-busy={createDesign.isPending} disabled={busy || target.isFetching}
                       onClick={() => createFrame(currentVisual)}>{createDesign.isPending ? <><Spinner small /> Creating Penpot frame…</>
                        : dispatched ? 'Retry / check Penpot frame' : wizard ? 'Save this preview in Penpot' : 'Create in Penpot and save feature'}</button> : null}
                     <PenpotPreviewControls layout={currentVisual.layout} title="Penpot design preview" url={created?.url} />
                   </div>
                   {created ? <p><a href={created.url} target="_blank" rel="noreferrer">Open the frame in Penpot</a>. {save.error ? 'The feature was not confirmed saved. Use Retry saving feature to attach this same frame.' : null}</p>
                     : dispatched ? <p>Keep the reviewed page connected. Retry checks the same operation so an existing frame is not duplicated.</p> : null}
               </> : visual ? <p>The specification changed. Generate a fresh visual draft before creating a frame.</p> : null}
              {createDesign.error ? <p className="notice error" role="alert">{createDesign.error.message}</p> : null}
              {dispatched ? <button type="button" className="button button-secondary" onClick={() => {
                if (!window.confirm('Start another design review? Any frame already written will stay in Penpot.')) return
                try { sessionStorage.removeItem(recoveryKey) } catch { /* Optional browser storage. */ }
                createDesign.reset()
                setVisual(undefined)
                setCreated(undefined)
                setCanvasSaveId(undefined)
                setDispatched(false)
              }}>Start a new design review</button> : null}
            </> : null}
             {(mode === 'existing' || mode === 'manual') && attachment === 'paste' && active ? <>
              <div className="form-field"><label htmlFor="design-feature-provider">Provider</label>
                <select id="design-feature-provider" value={active.id} onChange={event => setProvider(event.target.value as DesignProvider)}>
                   {choices.map(item => <option value={item.id} key={item.id}>{item.name}</option>)}
                </select></div>
              <div className="form-field"><label htmlFor="design-feature-url">Design link</label>
                 <input id="design-feature-url" name="designUrl" type="url" required maxLength={2048} value={attachmentUrl}
                   onChange={event => setAttachmentUrl(event.target.value)} aria-describedby="design-url-hint" placeholder={active.editor} />
                 <small id="design-url-hint">{active.id === 'Figma' ? 'Paste the URL of a Figma Design file or frame.' : 'Use the link to a specific board in local Penpot to include it in implementation.'} Saving the link does not verify file access.</small></div>
            </> : null}
           </fieldset>
          </section> : null}
         {save.error ? <p className="notice error" role="alert">{save.error.message}</p> : null}
         {wizard?.attachError ? <p className="notice error" role="alert">{wizard.attachError.message}</p> : null}
          {!wizard && !shareToBoard && !autoSync ? <ToggleSwitch checked={publish} disabled={busy} onChange={setPublish}>Publish to GitHub board (review after saving)</ToggleSwitch> : null}
         <div className="button-row feature-design-actions">
             <button type="button" className="button button-secondary" disabled={busy} onClick={wizard ? () => {
               if (designStep > 0) setDesignStep(step => step - 1)
               else wizard.onBack()
             } : closeDesigner}>{wizard ? 'Back' : 'Close'}</button>
            {wizard ? <button type="button" className="button button-secondary" disabled={busy} onClick={() => {
              if (dispatched && !window.confirm('Continue without this design? Any frame already created will stay in Penpot.')) return
              wizard.onSkip()
            }}>Skip design</button> : null}
               {showSave || !visualStep ? <button type="submit" className="button button-primary" aria-busy={save.isPending} disabled={busy || Boolean(wizard && !readyBrief)}>
               {save.isPending ? <><Spinner small /> Saving…</> : <><Icon name={wizard ? 'arrow' : 'check'} /> {visualStep ? saveLabel : 'Next'}</>}</button> : null}
         </div>
      </form>
  if (wizard) return form
  return <>
    <PageIntro eyebrow="Project / Features" title={revision ? 'Recreate design' : 'Design feature'} description={revision
      ? 'Edit the specification and review a new frame. The previous frame stays in Penpot.' : 'Shape an idea, attach a design, and save it for implementation later.'}
      action={<button type="button" className="button button-secondary" disabled={busy} onClick={closeDesigner}><Icon name="back" /> {revision ? 'Back to design' : fromNewFeature ? 'Back to request' : 'Back to features'}</button>} />
    <WorkspaceColumns context={<>
      <ContextCard title="Brainstorm" icon="chat"><ul className="compact-list"><li>Who needs this, and what gets in their way today?</li><li>What should change for them? What is out of scope?</li><li>Which outcomes would show that it works?</li></ul></ContextCard>
      <ContextCard title="What gets saved" icon="database"><p>The reviewed specification and any design link stay in this Prism project. GitHub publication and code implementation each have their own approval.</p></ContextCard>
    </>}>{form}</WorkspaceColumns>
    {confirmExit ? <CreateDialog title="Close without saving?" description="Any unsaved changes on this page will be discarded."
      submitLabel="Close without saving" cancelLabel="Keep editing" pendingLabel="Closing…" pending={false} error={null} submitIcon={false}
       onDismiss={() => setConfirmExit(false)} onSubmit={event => { event.preventDefault(); leave() }}>{null}</CreateDialog> : null}
  </>
}
