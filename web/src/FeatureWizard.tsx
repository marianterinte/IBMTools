// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Direct feature planning, review and execution.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { lazy, Suspense, type FormEvent, useEffect, useId, useRef, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { BusyStatus, Icon, Spinner } from './WorkspaceUi'
import { ThemeToggle } from './ThemeToggle'
import { ToggleSwitch } from './ToggleSwitch'
import { deliveryCheckProfiles, deliveryPost, FeatureRequestError, featureDeliveryRequest, useFeatureWizard, type FeatureProposal } from './featureDeliveryApi'
import { ProjectBrain } from './ProjectBrain'
import { FeatureActivity } from './FeatureActivity'
import { FeatureCreateDialog } from './FeatureCreateDialog'
import { useWorkspaceSession } from './workspaceSessionContext'
import { PenpotLayoutPreview, type PenpotLayout } from './PenpotLayoutPreview'
import type { WizardDesign } from './FeatureDesigner'
import { useTrackerSettings } from './projectTrackerApi'
import './FeatureDelivery.css'

type Draft = { kind: string; message: string; planId?: string; repository?: string; base?: string; board?: string; branch?: string; proposal?: FeatureProposal;
  expiresAt?: string; files?: string[]; sources?: { id: string; featureId: string; label: string; revision: number }[]; designId?: string; checkProfile?: string;
  designContext?: { url: string; observedAt: string; layout?: PenpotLayout; revision?: number | null; assetCount?: number; design?: {
    width: number; height: number; layers: { name: string; type: string }[]; css: string; limited: boolean;
    appliedTokens: { layer: number; property: string; name: string; value: string }[]
  } }; codeRulesRevision?: number | null; reactModules?: boolean; managedCodeStandard?: boolean; specsRevision?: number }
type Setup = { repositoryStatus: string; repositoryBranch?: string; repositoryMessage?: string; commit?: string; boardStatus: string; hasBoardWriteGrant: boolean; columns: string[]; observedAt: string }
const DesignStep = lazy(() => import('./FeatureDesigner').then(module => ({ default: module.FeatureWizardDesign })))
type WizardFields = { request: string; answer: string; stage?: 'describe' | 'design' | 'review'; design?: WizardDesign; designSaveId?: string;
  draft?: Draft; proposal?: FeatureProposal; attempt?: string }

/** Restores only this tab's current wizard for the same project and existing feature, if any. */
function readWizardFields(key: string, initial?: string): WizardFields {
  if (initial === undefined) {
    try {
      const saved = JSON.parse(sessionStorage.getItem(key) ?? 'null') as { fields: WizardFields; savedAt: number } | null
      if (saved && Date.now() - saved.savedAt < 2 * 60 * 60 * 1000 && typeof saved.fields?.request === 'string') return saved.fields
    } catch { /* This tab may not permit storage. */ }
  }
  return { request: initial?.slice(0, 2200) ?? '', answer: '' }
}

/** Keeps one request and editable review outside chat and opens the feature after durable queue admission. */
export function FeatureWizard({ projectId, projectName, canManage = true, penpotSpaceUrl, penpotCanvasUrl }: {
  projectId: string; projectName: string; canManage?: boolean; penpotSpaceUrl?: string; penpotCanvasUrl?: string
}) {
  const account = useWorkspaceSession()
  const tracker = useTrackerSettings(projectId)
  const reviewGitHub = canManage && account?.account.canManageWorkstation && tracker.data?.active?.provider === 'GitHubProjects' && !tracker.data.active.autoSync
  const id = useId()
  const cache = useQueryClient()
  const navigate = useNavigate()
  const location = useLocation()
  const params = new URLSearchParams(location.search)
  const briefId = params.get('brief')
  const suggestionDesign = Boolean(briefId && canManage && params.get('design') === 'suggestion')
  const fromDesignWizard = Boolean(briefId && location.state?.fromDesignWizard === true)
  const fromSuggestion = suggestionDesign || location.state?.fromSuggestion === true
  const boardCard = location.state?.boardCard as { key: string; name: string; proof: string } | undefined
  const storageKey = `devprism.wizard.${account?.account.id ?? 'signed-out'}.${projectId}.${briefId ?? 'new'}`
  const [fields, setFields] = useState(() => {
    const initial = typeof location.state?.featureRequest === 'string' ? location.state.featureRequest : undefined
    const saved = readWizardFields(storageKey)
    return initial !== undefined && saved.request !== initial.slice(0, 2200) ? readWizardFields(storageKey, initial) : saved
  })
  const { request, answer, stage, design, draft: savedDraft, proposal } = fields
  const phase = suggestionDesign ? 'design' : briefId || savedDraft ? 'review' : stage ?? 'describe'
  const reviewStep = phase === 'review'
  const available = useFeatureWizard(projectId, reviewStep && canManage && !boardCard)
  const { refetch: recheckDelivery } = available
  const runnerStatus = available.data?.runner
  const provision = available.data?.blocker
  const runnerBlocked = runnerStatus === 'Unavailable'
  const runnerDiagnostic = available.data?.runnerDiagnostic
  const [local, setLocal] = useState(Boolean(boardCard))
  const [now, setNow] = useState(Date.now)
  const [usePenpot, setUsePenpot] = useState(true)
  const api = `/api/v1/projects/${projectId}/feature-plans`
  const podman = useMutation({
    mutationFn: () => featureDeliveryRequest(`${api}/runner/podman/start`, { method: 'POST' }, true),
    onSettled: () => recheckDelivery({ cancelRefetch: false }),
  })
  const home = `/projects/${projectId}/features`
  const listSearch = typeof location.state?.featureListSearch === 'string' ? location.state.featureListSearch : ''
  const backLink = briefId ? `${home}/${encodeURIComponent(briefId)}` : { pathname: home, search: listSearch }
  const heading = useRef<HTMLHeadingElement>(null)
  const setup = useMutation({ mutationFn: () => featureDeliveryRequest<Setup>(`${api}/check`, { method: 'POST' }) })
  const authorize = useMutation({ mutationFn: async () => {
    const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect',
      deliveryPost({ projectId, createRepository: true, returnToWizard: true, publicationFeature: briefId ?? undefined }))
    const destination = new URL(authorizationUrl)
    if (destination.origin !== 'https://github.com' || destination.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(destination.href)
  } })
  const savedBrief = useQuery({ queryKey: ['project', projectId, 'brief-implementation-options', briefId], enabled: Boolean(briefId), retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ state: string; updatedAt: string; proposal: FeatureProposal; hasDesign?: boolean;
      hasDesignPreview?: boolean; hasPenpotFrame?: boolean; publication?: unknown }>(`/api/v1${home}/${encodeURIComponent(briefId!)}/delivery`, { signal }) })
  const attachDesign = useMutation({
    mutationFn: ({ selection, expectedRevision, requestId }: { selection: WizardDesign; expectedRevision: string; requestId: string }) => {
      const { confirmedFrameUrl: _confirmedFrameUrl, ...designBrief } = selection
      return featureDeliveryRequest<{ featureId: string }>(`/api/v1/projects/${projectId}/feature-briefs`,
        deliveryPost({ ...designBrief, requestId, featureId: briefId, expectedRevision, attachSuggestionDesign: true }))
    },
    onSuccess: async () => {
      try { sessionStorage.removeItem(`${storageKey}.penpot`) } catch { /* Optional browser storage. */ }
      await cache.invalidateQueries({ queryKey: ['project', projectId] })
      continueFromSuggestionDesign()
    },
  })
  const savedVisual = useQuery({ queryKey: ['project', projectId, 'brief-implementation-visual', briefId], enabled: Boolean(briefId && account?.account.canManageWorkstation), retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ implementationPenpotUrl?: string }>(`/api/v1${home}/${encodeURIComponent(briefId!)}/visual-design`, { signal }) })
  const penpotUrl = savedVisual.data?.implementationPenpotUrl
  const hasPenpot = Boolean(account?.account.canManageWorkstation && (penpotUrl || savedBrief.data?.hasPenpotFrame))
  const draft = useMutation({
    mutationFn: ({ answer, requestId }: { answer?: string; requestId: string }) => briefId
      ? featureDeliveryRequest<Draft>(`/api/v1${home}/${encodeURIComponent(briefId)}/implementation-plan`,
           deliveryPost({ usePenpot: hasPenpot && usePenpot, penpotUrl: hasPenpot && usePenpot ? penpotUrl : undefined }))
       : featureDeliveryRequest<Draft>(api, deliveryPost({ request, answer, requestId, allowIbm: true })),
    onSuccess: response => {
      setup.reset()
      setFields(current => ({ ...current, draft: response, proposal: response.proposal, attempt: undefined }))
    },
  })
  const execute = useMutation({
    mutationFn: ({ planId, proposal }: { planId: string; proposal: FeatureProposal }) =>
      featureDeliveryRequest<{ featureId: string }>(`${api}/${planId}/execute`, deliveryPost({ approved: true, proposal })),
    onSuccess: ({ featureId }) => {
      clearSavedFields()
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void navigate(`${home}/${featureId}?tab=delivery`)
    },
  })
  const saveDesign = useMutation({
    mutationFn: ({ requestId }: { requestId: string; implement: boolean }) => {
      const { confirmedFrameUrl: _confirmedFrameUrl, ...brief } = design ?? {}
      return featureDeliveryRequest<{ featureId: string }>(`/api/v1/projects/${projectId}/feature-briefs`, deliveryPost({ ...brief, requestId }))
    },
    onSuccess: ({ featureId }, { implement }) => {
      clearSavedFields()
      try { sessionStorage.removeItem(`${storageKey}.penpot`) } catch { /* Optional browser storage. */ }
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void navigate(implement ? `${home}/new?brief=${featureId}` : `${home}/${featureId}${reviewGitHub ? '' : '?tab=design'}`, { replace: true,
        state: { featureListSearch: listSearch, fromDesignWizard: implement,
          reviewBriefPublication: !implement && reviewGitHub,
           designSaved: design?.designOperationId ? 'penpot' : design?.designPreview ? 'preview' : design?.designSelectionId || design?.designUrl ? 'link' : 'brief' } })
    },
  })
  const pending = draft.isPending || execute.isPending || saveDesign.isPending || attachDesign.isPending
  const reviewing = proposal && savedDraft?.planId ? { proposal, planId: savedDraft.planId, target: savedDraft } : null
  const question = savedDraft?.kind === 'question' ? savedDraft.message : undefined
  const showDesignPath = !briefId || fromDesignWizard || suggestionDesign
  const step = showDesignPath ? (phase === 'describe' ? 0 : phase === 'design' ? 1 : 2) : reviewing ? 1 : 0
  const enabled = canManage && available.data?.enabled === true && !available.isError && !runnerBlocked
  const expired = Boolean(savedDraft?.expiresAt && Date.parse(savedDraft.expiresAt) <= now)
  const runnerReady = runnerStatus === 'Ready'
  const baseChanged = Boolean(reviewing && setup.data?.commit && reviewing.target.base !== setup.data.commit)
  const repositoryAuth = new URLSearchParams(location.search).get('repositoryAuth')
  const canSubmit = enabled && !pending && !boardCard && !podman.isPending && !available.isFetching && (reviewing ? runnerReady && !expired && !baseChanged && !setup.isPending
    : Boolean(briefId ? !savedVisual.isFetching && !savedBrief.isFetching : request.trim() && (!question || answer.trim())))

  useEffect(() => {
    if (boardCard) return
    try { sessionStorage.setItem(storageKey, JSON.stringify({ fields, savedAt: Date.now() })) } catch { /* The current form still works. */ }
  }, [boardCard, fields, storageKey])

  useEffect(() => {
    if (!savedDraft?.expiresAt) return
    const timer = window.setTimeout(() => setNow(Date.now()), Math.max(0, Date.parse(savedDraft.expiresAt) - Date.now()) + 20)
    return () => window.clearTimeout(timer)
  }, [savedDraft?.expiresAt])

  useEffect(() => {
    heading.current?.focus()
  }, [step])

  function checkDeliveryAgain() {
    podman.reset()
    void recheckDelivery()
  }

  /** Removes the temporary form after the server confirms its save. */
  function clearSavedFields() {
    if (!boardCard) try { sessionStorage.removeItem(storageKey) } catch { /* Optional storage. */ }
  }

  /** Keeps edits to the current proposal separate from its immutable server draft. */
  function setProposal(proposal: FeatureProposal) {
    setFields(current => ({ ...current, proposal }))
  }

  function backToDescription() {
    setFields(current => ({ ...current, stage: 'describe', proposal: undefined, draft: undefined, attempt: undefined }))
    setup.reset()
    draft.reset()
    execute.reset()
  }

  function leaveDesign(selection?: WizardDesign) {
    if (suggestionDesign) {
      if (selection && (selection.designOperationId || selection.designPreview || selection.designSelectionId || selection.designUrl) && savedBrief.data) {
        attachDesign.mutate({ selection, expectedRevision: savedBrief.data.updatedAt, requestId: crypto.randomUUID() })
      } else continueFromSuggestionDesign()
      return
    }
    setFields(current => ({ ...current, stage: 'review', design: selection, designSaveId: undefined }))
  }

  function continueFromSuggestionDesign() {
    setFields(current => ({ ...current, draft: undefined, proposal: undefined, attempt: undefined }))
    void navigate(`${home}/new?brief=${encodeURIComponent(briefId!)}`, { replace: true,
      state: { featureListSearch: '?view=suggestions', fromDesignWizard: true, fromSuggestion: true } })
  }

  function persistDesign(implement: boolean) {
    if (!design || pending) return
    const requestId = fields.designSaveId ?? crypto.randomUUID()
    setFields(current => ({ ...current, designSaveId: requestId }))
    saveDesign.mutate({ requestId, implement })
  }

  function submit(event: FormEvent) {
    event.preventDefault()
    if (phase === 'describe') {
      if (request.trim()) setFields(current => ({ ...current, stage: 'design', draft: undefined, proposal: undefined, attempt: undefined }))
      return
    }
    if (design && !briefId && !reviewing) { persistDesign(false); return }
    if (!canSubmit) return
    if (reviewing) {
      const approved = briefId ? reviewing.proposal : { ...reviewing.proposal,
        title: reviewing.proposal.title.trim(), description: reviewing.proposal.description.trim(),
        acceptanceCriteria: reviewing.proposal.acceptanceCriteria.map(value => value.trim()),
        assumptions: reviewing.proposal.assumptions.map(value => value.trim()).filter(Boolean) }
      execute.mutate({ planId: reviewing.planId, proposal: approved })
      return
    }
    const requestId = fields.attempt ?? crypto.randomUUID()
    setFields(current => ({ ...current, attempt: requestId }))
    draft.mutate({ answer: answer.trim() ? answer : undefined, requestId })
  }

  return <div className="feature-wizard">
    <header className="wizard-topbar">
      <div className="wizard-width wizard-bar-content">
        <div className="wizard-identity"><span className="icon-tile"><Icon name="prism" /></span>
          <div><strong>{projectName}</strong><small>Feature delivery wizard</small></div>
        </div>
        <div className="topbar-heading">
          <h1>{fromSuggestion || briefId && !fromDesignWizard ? 'Implement feature' : 'New feature'}</h1>
          <p className="eyebrow">Features / Delivery</p>
        </div>
        <div className="wizard-bar-actions"><ThemeToggle />
          {briefId && !suggestionDesign ? <Link className="button button-secondary" to={`${home}/${encodeURIComponent(briefId)}?tab=design`}>Back to design</Link> : null}
          {reviewStep || boardCard ? pending ? <button className="button button-secondary" type="button" disabled><Icon name="close" /> Exit wizard</button>
            : <Link className="button button-secondary" to={backLink}><Icon name="close" /> Exit wizard</Link> : null}
        </div>
      </div>
    </header>
    <main className="wizard-main">
      <div className="wizard-width wizard-intro">
        {!boardCard ? <ol className={`wizard-path${showDesignPath ? ' wizard-path-design' : ''}`} aria-label="Delivery steps">
          {[...(showDesignPath ? [fromSuggestion ? ['Specification', 'Brief saved'] : ['Describe', 'Define the outcome'], ['Design', 'Optional']] : [['Use brief', 'Prepare implementation']]), ['Review plan', 'Confirm scope'], ['Delivery', 'Review and publish']].map(([title, detail], index) =>
            <li key={title} aria-current={index === step ? 'step' : undefined} data-complete={index < step}>
              <span className="wizard-step-number" aria-hidden="true">{index < step ? <Icon name="check" /> : `0${index + 1}`}</span>
              <span><strong>{title}</strong><small>{detail}</small>{index < step ? <span className="visually-hidden"> (completed)</span> : null}</span>
            </li>)}
        </ol> : null}
      </div>
       {reviewStep && canManage && !boardCard && (available.isFetching || available.error || available.data?.enabled === false || runnerBlocked || podman.isPending) ? <div className="wizard-width wizard-setup-summary">
        <section className="wizard-card" aria-labelledby={`${id}-setup`}>
          <h2 id={`${id}-setup`}>Delivery setup required</h2>
           {available.isFetching ? <FeatureActivity title={podman.isPending ? 'Checking the runner after Podman startup' : 'Checking delivery setup'}
             detail="Prism is checking the repository, AI profile and local Podman runner for this project." />
             : podman.isPending ? <FeatureActivity title="Starting Podman" detail="Prism will check the runner again once startup finishes." />
               : <p className="notice" role="status">{available.error ? 'Prism could not verify delivery setup.'
                 : available.data?.reason ?? runnerDiagnostic?.message ?? 'The local coding runner is unavailable.'}</p>}
           {runnerBlocked && runnerDiagnostic && provision !== 'RunnerUnavailable' ? <p className="notice">{runnerDiagnostic.message}</p> : null}
           {podman.error ? <p className="notice error" role="alert">{podman.error.message}</p> : null}
           <div className="button-row">
             {((runnerBlocked && runnerDiagnostic?.canStartPodman && !available.isError) || podman.isPending) ? <button type="button" className="button button-primary"
               disabled={podman.isPending || available.isFetching || pending} onClick={() => podman.mutate()}>
               {podman.isPending ? <><Spinner small /> Starting Podman…</> : <><Icon name="play" /> Start Podman</>}
             </button> : null}
            {provision === 'DeliverySettings' ? <Link className="button button-primary" to={`/projects/${projectId}/delivery`}>Delivery settings</Link> : null}
            {provision === 'TrackerSettings' ? <Link className="button button-primary" to={`${home}?view=tracker`}>Tracker settings</Link> : null}
             {provision === 'AiSettings' ? <Link className="button button-primary" to={`/projects/${projectId}/connections?settings=1&tab=ai`}>AI settings</Link> : null}
             {provision === 'DeliverySetup' ? <Link className="button button-primary" to={`/projects/${projectId}/details`}>Open delivery setup</Link> : null}
             {provision === 'RepositoryAuthorization' ? <button className="button button-primary" type="button" disabled={authorize.isPending}
               onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
             {provision === 'RunnerProfile' || provision === 'DeliverySetup' ? <Link className={`button ${provision === 'RunnerProfile' ? 'button-primary' : 'button-secondary'}`} to={briefId ? `${home}/${briefId}?tab=team-review` : `${home}?view=prism`}>{briefId ? 'Open Team review' : 'Open Prism features'}</Link> : null}
             <button type="button" className="button button-secondary" disabled={available.isFetching || podman.isPending}
               onClick={checkDeliveryAgain}>Check again</button>
          </div>
        </section>
      </div> : null}
        {suggestionDesign && briefId ? <div className="wizard-width">
          {savedBrief.isPending ? <BusyStatus>Loading the saved specification…</BusyStatus>
            : savedBrief.error ? <p className="notice error" role="alert">{savedBrief.error.message}</p>
              : savedBrief.data?.state === 'BriefSaved' && !savedBrief.data.publication && !savedBrief.data.hasDesign && !savedBrief.data.hasDesignPreview ?
                <Suspense fallback={<BusyStatus>Opening Design…</BusyStatus>}><DesignStep projectId={projectId} penpotSpaceUrl={penpotSpaceUrl} penpotCanvasUrl={penpotCanvasUrl}
                  step={{ request: savedBrief.data.proposal.description, recoveryKey: `${storageKey}.penpot`, active: true, canManage,
                    savedBrief: { featureId: briefId, updatedAt: savedBrief.data.updatedAt, specification: { title: savedBrief.data.proposal.title,
                      description: savedBrief.data.proposal.description, criteria: savedBrief.data.proposal.acceptanceCriteria } },
                    attaching: attachDesign.isPending, attachError: attachDesign.error,
                    onBack: () => void navigate(`${home}?view=suggestions`), onSkip: () => leaveDesign(), onContinue: leaveDesign }} /></Suspense>
                : savedBrief.data?.state === 'BriefSaved' && !savedBrief.data.publication ?
                  <section className="wizard-card"><p>A design is already saved for this feature.</p>
                    <button className="button wizard-blue" type="button" disabled={attachDesign.isPending}
                      onClick={continueFromSuggestionDesign}>Continue to plan review <Icon name="arrow" /></button></section>
                  : <section className="wizard-card"><p>This feature already has a delivery record.</p>
                    <Link className="button wizard-blue" to={`${home}/${briefId}`}>Open saved feature <Icon name="arrow" /></Link></section>}
        </div> : null}
        {!briefId && !boardCard && phase !== 'describe' ? <div className="wizard-width" hidden={phase !== 'design'}>
         <Suspense fallback={<BusyStatus>Opening Design…</BusyStatus>}><DesignStep key={request} projectId={projectId} penpotSpaceUrl={penpotSpaceUrl} penpotCanvasUrl={penpotCanvasUrl}
           step={{ request, selection: design, recoveryKey: `${storageKey}.penpot`, active: phase === 'design', canManage, onBack: () => setFields(current => ({ ...current, stage: 'describe' })),
             onSkip: () => leaveDesign(), onContinue: leaveDesign }} /></Suspense>
       </div> : null}
       {boardCard ? <div className="wizard-width wizard-card"><h2>Add Prism details</h2><p>Link a local record to the existing card. GitHub is unchanged.</p>
         <button type="button" className="button button-primary" onClick={() => setLocal(true)}>Review local record</button></div> :
       phase === 'design' ? null : <form className="wizard-form" aria-labelledby={`${id}-step`} onSubmit={submit}>
        <div className={`wizard-width wizard-layout${reviewStep && (reviewing || canManage) ? '' : ' wizard-layout-single'}`}>
          <section className="wizard-card wizard-fields">
            <div className="wizard-card-heading"><span className="icon-tile"><Icon name={reviewing ? 'check' : 'file'} /></span><div>
              <h2 id={`${id}-step`} ref={heading} tabIndex={-1}>{reviewing ? 'Review your plan' : briefId ? 'Prepare implementation' : reviewStep ? 'Review feature' : 'What should change?'}</h2>
              <p>{reviewing ? briefId ? 'This plan uses the accepted brief as saved.' : 'Check the expected behavior and edit the criteria before starting.' : reviewStep ? 'Check the request before saving or preparing implementation.' : 'Describe the outcome and how you’ll know it works.'}</p>
            </div></div>
             {draft.isPending ? <FeatureActivity title="Preparing your plan" detail={briefId ? 'Prism verifies the current main commit and loads the approved brief.' : 'Prism reads the current main commit and drafts the acceptance criteria.'}
               waitingHint="Your request is still here. Switch to another browser tab if needed; keep this page open for the plan." /> : null}
             {execute.isPending ? <FeatureActivity title="Submitting approved plan" detail="Prism is checking the runner and base commit. Implementation is queued only after this is confirmed."
               waitingHint="Keep this page open until Prism confirms the queue entry. Then you can leave and return to the feature." /> : null}
            {reviewing ? <>
              <div className="wizard-field"><label htmlFor={`${id}-title`}>Feature name</label>
                <input id={`${id}-title`} required maxLength={120} value={reviewing.proposal.title} disabled={pending} readOnly={!!briefId} onChange={event => setProposal({ ...reviewing.proposal, title: event.target.value })} />
              </div>
              <div className="wizard-field"><label htmlFor={`${id}-scope`}>Expected behavior</label>
                 {briefId ? <textarea id={`${id}-scope`} rows={5} value={reviewing.proposal.description} readOnly />
                   : <input id={`${id}-scope`} required maxLength={500} value={reviewing.proposal.description} disabled={pending} onChange={event => setProposal({ ...reviewing.proposal, description: event.target.value })} />}
              </div>
              <fieldset className="wizard-fields wizard-criteria" disabled={pending}><legend>Acceptance criteria</legend>
                {reviewing.proposal.acceptanceCriteria.map((criterion, index) => <div className="wizard-criterion" key={index}>
                   <span aria-hidden="true">{index + 1}</span><input aria-label={`Criterion ${index + 1}`} required maxLength={140} value={criterion} readOnly={!!briefId}
                    onChange={event => setProposal({ ...reviewing.proposal, acceptanceCriteria: reviewing.proposal.acceptanceCriteria.map((value, i) => i === index ? event.target.value : value) })} />
                </div>)}
              </fieldset>
               <fieldset className="wizard-fields wizard-criteria" disabled={pending}><legend>Assumptions <small>(optional)</small></legend>
                 {[0, 1, 2].map(index => <input key={index} aria-label={`Assumption ${index + 1}`} maxLength={120} readOnly={!!briefId}
                   value={reviewing.proposal.assumptions[index] ?? ''} onChange={event => setProposal({ ...reviewing.proposal,
                     assumptions: Array.from({ length: 3 }, (_, i) => i === index ? event.target.value : reviewing.proposal.assumptions[i] ?? '') })} />)}
               </fieldset>
                {expired ? <p className="notice" role="status">This plan expired. Go back and review a fresh plan; your request is still here.</p> : null}
                {baseChanged ? <p className="notice" role="status">GitHub main changed. Go back to review a fresh plan on the new commit.</p> : null}
               </> : briefId ? <>
                   {savedBrief.data?.proposal ? <section aria-label="Saved specification"><h3>{savedBrief.data.proposal.title}</h3>
                     <p className="record-text">{savedBrief.data.proposal.description}</p>
                     <ul>{savedBrief.data.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
                   </section> : null}
                   {!available.isFetching && !draft.isPending ? <p role="status">{enabled
                     ? 'Setup is ready. Select Review plan to prepare the plan for this saved feature.'
                     : 'Your feature is saved. Resolve the delivery setup above to prepare a plan.'}</p> : null}
                  {enabled && hasPenpot ? <div className="wizard-field">
                    <ToggleSwitch checked={usePenpot} disabled={pending} onChange={setUsePenpot}>Use the reviewed Penpot design in code</ToggleSwitch>
                   {penpotUrl ? <a href={penpotUrl} target="_blank" rel="noreferrer">Open frame in Penpot</a> : null}
                   {usePenpot ? <small>Keep this page as the only Penpot tab connected to MCP. Prism reads the frame, CSS and applied tokens for your review. Starting implementation sends that snapshot to IBM.</small> : null}
                </div> : null}
              </> : <>
               {reviewStep ? <>
                 {design ? <><h3>{design.title}</h3><p className="record-text">{design.description}</p>
                   {design.criteria.length ? <ul>{design.criteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul> : null}
                    {design.confirmedFrameUrl ? <p><a href={design.confirmedFrameUrl} target="_blank" rel="noreferrer">Open frame in Penpot</a></p>
                      : design.designPreview ? <PenpotLayoutPreview layout={design.designPreview} label="Selected design preview" />
                        : design.designUrl || design.designSelectionId ? <p className="secondary">Design reference selected.</p> : null}</>
                   : <p className="record-text">{request}</p>}
                </> : <><div className="wizard-field"><label htmlFor={`${id}-request`}>Describe the feature</label>
                 <textarea id={`${id}-request`} required maxLength={2200} rows={6} placeholder="Describe the expected behavior and what should stay unchanged…" value={request} disabled={pending}
                    onChange={event => { setFields({ request: event.target.value, answer: '' }); draft.reset() }} />
                <small className="wizard-count">{request.length.toLocaleString()} / 2,200 characters</small>
               </div><div><Link className="button wizard-blue" to={`${home}?view=suggestions`}><Icon name="sparkles" /> Suggested features <Icon name="arrow" /></Link></div></>}
              {question ? <div className="wizard-field notice"><label htmlFor={`${id}-answer`}>{question}</label><input id={`${id}-answer`} required maxLength={500} value={answer} disabled={pending}
                 onChange={event => setFields({ ...fields, answer: event.target.value, attempt: undefined })} /></div> : null}
              {!question && answer ? <div className="wizard-field"><label htmlFor={`${id}-answer`}>Previous clarification</label><input id={`${id}-answer`} maxLength={500} value={answer} disabled={pending}
                onChange={event => setFields({ ...fields, answer: event.target.value, attempt: undefined })} /></div> : null}
               {savedDraft?.kind === 'answer' ? <p className="notice" role="status">{savedDraft.message}</p> : null}
              </>}
             {draft.error || execute.error || saveDesign.error ? <p className="notice error" role="alert">{(saveDesign.error ?? execute.error ?? draft.error)?.message}</p> : null}
             {[draft.error, execute.error].some(error => error instanceof FeatureRequestError && error.code === 'RepositoryAuthorization') ?
               <button type="button" className="button button-secondary" disabled={authorize.isPending}
                 onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
             {authorize.isPending ? <BusyStatus>Opening GitHub authorization…</BusyStatus> : null}
             {authorize.error && setup.data?.repositoryStatus !== 'RepositoryAuthorization' ? <p role="alert">{authorize.error.message}</p> : null}
             <ProjectBrain projectId={projectId} exclude={briefId ?? undefined} text={reviewing ? [reviewing.proposal.title, reviewing.proposal.description, ...reviewing.proposal.acceptanceCriteria].join('\n') : [request, answer].join('\n')} />
          </section>
           {reviewStep && canManage ? <aside className="wizard-context" aria-label="Delivery context">
            {reviewing ? <section className="wizard-card">
              <div className="wizard-card-heading"><span className="icon-tile"><Icon name="branch" /></span><div><h2>Delivery target</h2><p>Pinned for this plan</p></div></div>
              <dl className="delivery-target-fields">
                <div><dt>Repository</dt><dd><code>{reviewing.target.repository}</code></dd></div>
                <div><dt>Base commit</dt><dd><code title={reviewing.target.base}>main @ {reviewing.target.base?.slice(0, 12)}</code></dd></div>
                <div><dt>Feature branch</dt><dd><code>{reviewing.target.branch}</code></dd></div>
                  <div><dt>Project board</dt><dd>{reviewing.target.board || 'Not configured · optional for code delivery'}</dd></div>
                 {reviewing.target.checkProfile ? <div><dt>Verification</dt><dd>{deliveryCheckProfiles[reviewing.target.checkProfile]}</dd></div> : null}
                 {reviewing.target.designId ? <div><dt>Design</dt><dd>Attached · not used in the AI plan</dd></div> : null}
                  {reviewing.target.designContext ? <div><dt>Design input</dt><dd><ReviewedPenpotDesign context={reviewing.target.designContext} />
                 </dd></div> : briefId ? <div><dt>Design input</dt><dd>Specification only</dd></div> : null}
              </dl>
               <p className="secondary">Implementation runs locally. Issue, branch, PR and board updates require later approval.</p>
                {reviewing.target.codeRulesRevision != null ? <p className="secondary">Project Code rules · revision {reviewing.target.codeRulesRevision}. <Link to={`/projects/${projectId}/code`}>View rules</Link></p> : null}
                {reviewing.target.specsRevision != null ? <p className="secondary">Project Specs · revision {reviewing.target.specsRevision}. <Link to={`/projects/${projectId}/details#project-specs`}>View Project Specs</Link></p> : null}
                {reviewing.target.managedCodeStandard ? <p className="secondary">Prism code standard: reuse project components; keep pages, UI components, CSS and backend responsibilities in separate source files. Prism checks the changed code before review.</p>
                  : reviewing.target.reactModules ? <p className="secondary">React pages and components can use separate source files. Dependencies and build settings stay fixed.</p> : null}
                {(reviewing.target.files?.length || reviewing.target.sources?.length) ? <details className="form-divider"><summary>Context used for this plan</summary>
                 <ul className="compact-list">{reviewing.target.files?.map(file => <li key={file}><code>{file}</code></li>)}
                   {reviewing.target.sources?.map(source => <li key={source.id}><Link to={`${home}/${source.featureId}`}>{source.label}</Link> · revision {source.revision}</li>)}</ul>
               </details> : null}
              <p className="secondary">Prism runs offline BA (Backend) and FE (Frontend) checks and saves the tested commit for review before publishing.</p>
             </section> : null}
              <details className="wizard-card form-divider" open={repositoryAuth ? true : undefined}>
                <summary>GitHub access</summary>
                {repositoryAuth ? <p role="status">{repositoryAuth === 'connected' ? 'Repository access authorized. Check GitHub access again.' : 'GitHub authorization did not complete.'}</p> : null}
               <button type="button" className="button button-secondary" disabled={setup.isPending || pending} onClick={() => setup.mutate()}>{setup.isPending ? <><Spinner small /> Checking GitHub access…</> : 'Check GitHub access'}</button>
               {setup.isPending ? <BusyStatus>Verifying the saved repository and board without writing to GitHub…</BusyStatus> : null}
               {setup.error ? <p className="notice error" role="alert">{setup.error.message}</p> : null}
               {setup.data ? <dl className="delivery-target-fields">
                  <div><dt>Repository{setup.data.repositoryBranch ? ` · ${setup.data.repositoryBranch}` : ''}</dt><dd>
                    {setup.data.commit ? <><code title={setup.data.commit}>{setup.data.commit.slice(0, 12)}</code>{' · '}</> : null}
                    {setup.data.repositoryMessage ?? setup.data.repositoryStatus}
                    {setup.data.repositoryStatus === 'RepositoryAuthorization' ? <div className="button-row">
                      <button type="button" className="button button-secondary" disabled={authorize.isPending}
                        onClick={() => authorize.mutate()}>Authorize GitHub repository access</button>
                      {authorize.error ? <span role="alert">{authorize.error.message} <Link to={`/projects/${projectId}/connections?provider=github&settings=1`}>GitHub connection</Link></span> : null}
                    </div> : null}
                  </dd></div>
               </dl> : null}
             </details>
           </aside> : null}
        </div>
        <footer className="delivery-actionbar">
          <div className="wizard-width wizard-bar-content">
             <div className="delivery-action-note" id={`${id}-sharing`}>
               {reviewing ? <small>Starting sends the approved plan and relevant context to IBM.</small>
                 : enabled && reviewStep && !briefId && !design ? <small>Preparing a plan sends the request and limited project context to IBM.</small> : null}
             </div>
             <div className="wizard-bar-actions">
                {phase === 'describe' ? <><Link className="button button-secondary" to={backLink} onClick={clearSavedFields}>Cancel</Link>
                  <button className="button button-primary" type="submit" disabled={!request.trim()}>Next <Icon name="arrow" /></button></> : null}
                {reviewStep && !briefId && !reviewing ? <button className="button button-secondary" type="button" disabled={pending}
                  onClick={() => { backToDescription(); setFields(current => ({ ...current, stage: 'design' })) }}><Icon name="back" /> Back</button> : null}
                 {reviewing ? <button className="button button-secondary" type="button" disabled={pending} onClick={backToDescription}><Icon name="back" /> {briefId ? 'Back to brief' : 'Back to request'}</button> : null}
                  {reviewStep && !briefId ? <button className={`button ${reviewing || enabled ? 'button-secondary' : 'button-primary'}`} type="button" aria-busy={saveDesign.isPending && saveDesign.variables?.implement === false} disabled={pending}
                   onClick={() => design ? persistDesign(false) : setLocal(true)}>{saveDesign.isPending && saveDesign.variables?.implement === false ? 'Saving…' : 'Save feature'}</button> : null}
                 {reviewStep && design && enabled && !briefId ? <button className="button button-primary" type="button" aria-busy={saveDesign.isPending && saveDesign.variables?.implement === true} disabled={pending}
                   onClick={() => persistDesign(true)}>{saveDesign.isPending && saveDesign.variables?.implement === true ? 'Saving…' : <>Save and prepare implementation <Icon name="arrow" /></>}</button> : null}
                {reviewStep && !design && canManage && (enabled || reviewing) ? <button className="button button-primary" type="submit" aria-describedby={`${id}-sharing`} aria-busy={reviewing ? execute.isPending : draft.isPending} disabled={!canSubmit}>
                 {reviewing ? execute.isPending ? 'Submitting…' : 'Start implementation' : draft.isPending ? 'Preparing plan…' : 'Review plan'}
                 {(reviewing ? execute.isPending : draft.isPending) ? <Spinner small /> : <Icon name={reviewing ? 'play' : 'arrow'} />}
               </button> : null}
            </div>
          </div>
        </footer>
       </form>}
       {local ? <FeatureCreateDialog projectId={projectId} boardProof={boardCard?.proof}
          draft={boardCard ? { key: boardCard.key, name: boardCard.name, description: '' } : reviewing ? {
            key: reviewing.proposal.title.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 70).replace(/-$/, '') || 'feature',
            name: reviewing.proposal.title, kind: reviewing.proposal.kind === 'user-story' ? 'user-story' : 'feature',
            description: [reviewing.proposal.description, ...reviewing.proposal.acceptanceCriteria].join('\n').slice(0, 2000),
          } : undefined}
          description={request.slice(0, 2000)} onDismiss={() => setLocal(false)} onCompleted={clearSavedFields} /> : null}
    </main>
  </div>
}

function ReviewedPenpotDesign({ context }: { context: NonNullable<Draft['designContext']> }) {
  const { design, layout, revision, observedAt, url } = context
  return <>
    <a href={url} target="_blank" rel="noreferrer">Open Penpot frame</a>
    {' · '}{(design ?? layout)?.layers.length} layers{revision != null ? ` · revision ${revision}` : ''} read {new Date(observedAt).toLocaleString()}. This snapshot will be sent to IBM.
    {layout ? <PenpotLayoutPreview layout={layout} label="Penpot snapshot used for implementation" /> : null}
    {design ? <>
      <p>{design.width} × {design.height} · {design.appliedTokens.length || 'No'} applied tokens read · {context.assetCount ?? 0} exported assets.{design.limited ? ' Partial frame context.' : ''}</p>
      {design.appliedTokens.length ? <details><summary>Applied Penpot tokens</summary><ul className="compact-list">
        {design.appliedTokens.map((token, index) => <li key={index}><code>{token.name}</code> · {design.layers[token.layer]?.name || 'Layer'} · {token.property}: {token.value || 'unresolved'}</li>)}
      </ul></details> : null}
      {design.css ? <details><summary>Penpot reference CSS</summary><pre className="record-text">{design.css}</pre></details> : null}
    </> : null}
  </>
}
