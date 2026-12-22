// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Direct feature planning, review and execution.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useRef, useState } from 'react'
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
import './FeatureDelivery.css'

type Draft = { kind: string; message: string; planId?: string; repository?: string; base?: string; board?: string; branch?: string; proposal?: FeatureProposal;
  expiresAt?: string; files?: string[]; sources?: { id: string; featureId: string; label: string; revision: number }[]; designId?: string; checkProfile?: string;
  designContext?: { url: string; observedAt: string; layout: PenpotLayout; revision?: number | null }; codeRulesRevision?: number | null }
type Setup = { repositoryStatus: string; repositoryBranch?: string; repositoryMessage?: string; commit?: string; boardStatus: string; hasBoardWriteGrant: boolean; columns: string[]; observedAt: string }
type WizardFields = { request: string; answer: string; designId: string; draft?: Draft; proposal?: FeatureProposal; attempt?: string }

/** Restores only this tab's current wizard for the same project and existing feature, if any. */
function readWizardFields(key: string, initial?: string): WizardFields {
  if (initial === undefined) {
    try {
      const saved = JSON.parse(sessionStorage.getItem(key) ?? 'null') as { fields: WizardFields; savedAt: number } | null
      if (saved && Date.now() - saved.savedAt < 2 * 60 * 60 * 1000 && typeof saved.fields?.request === 'string') return saved.fields
    } catch { /* This tab may not permit storage. */ }
  }
  return { request: initial?.slice(0, 2200) ?? '', answer: '', designId: '' }
}

/** Keeps one request and editable review outside chat and opens the feature after durable queue admission. */
export function FeatureWizard({ projectId, projectName, canManage = true }: { projectId: string; projectName: string; canManage?: boolean }) {
  const account = useWorkspaceSession()
  const id = useId()
  const cache = useQueryClient()
  const navigate = useNavigate()
  const location = useLocation()
  const available = useFeatureWizard(projectId)
  const briefId = new URLSearchParams(location.search).get('brief')
  const boardCard = location.state?.boardCard as { key: string; name: string; proof: string } | undefined
  const storageKey = `devprism.wizard.${account?.account.id ?? 'signed-out'}.${projectId}.${briefId ?? 'new'}`
  const [fields, setFields] = useState(() => {
    const initial = typeof location.state?.featureRequest === 'string' ? location.state.featureRequest : undefined
    const saved = readWizardFields(storageKey)
    return initial !== undefined && saved.request !== initial.slice(0, 2200) ? readWizardFields(storageKey, initial) : saved
  })
  const { request, answer, designId, draft: savedDraft, proposal } = fields
  const [local, setLocal] = useState(Boolean(boardCard))
  const [now, setNow] = useState(Date.now)
  const [usePenpot, setUsePenpot] = useState(false)
  const api = `/api/v1/projects/${projectId}/feature-plans`
  const home = `/projects/${projectId}/features`
  const listSearch = typeof location.state?.featureListSearch === 'string' ? location.state.featureListSearch : ''
  const backLink = briefId ? `${home}/${encodeURIComponent(briefId)}` : { pathname: home, search: listSearch }
  const heading = useRef<HTMLHeadingElement>(null)
  const sources = useQuery({ queryKey: ['project', projectId, 'source-selections'], enabled: !briefId && !boardCard, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ items: { id: string; provider: string; sourceUrl: string }[]; truncated: boolean }>(`/api/v1/projects/${projectId}/source-selections`, { signal }) })
  const frames = sources.data?.items.filter(item => item.provider === 'Figma' && new URL(item.sourceUrl).searchParams.has('node-id')) ?? []
  const setup = useMutation({ mutationFn: () => featureDeliveryRequest<Setup>(`${api}/check`, { method: 'POST' }) })
  const authorize = useMutation({ mutationFn: async () => {
    const { authorizationUrl } = await featureDeliveryRequest<{ authorizationUrl: string }>('/api/v1/mcp/github/connect',
      deliveryPost({ projectId, createRepository: true, returnToWizard: true, publicationFeature: briefId ?? undefined }))
    const destination = new URL(authorizationUrl)
    if (destination.origin !== 'https://github.com' || destination.pathname !== '/login/oauth/authorize') throw new Error('Unexpected GitHub authorization address.')
    window.location.assign(destination.href)
  } })
  const savedBrief = useQuery({ queryKey: ['project', projectId, 'brief-implementation-options', briefId], enabled: Boolean(briefId), retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ hasPenpotFrame?: boolean }>(`/api/v1${home}/${encodeURIComponent(briefId!)}/delivery`, { signal }) })
  const draft = useMutation({
    mutationFn: ({ answer, requestId }: { answer?: string; requestId: string }) => briefId
      ? featureDeliveryRequest<Draft>(`/api/v1${home}/${encodeURIComponent(briefId)}/implementation-plan`,
           deliveryPost({ usePenpot }))
      : featureDeliveryRequest<Draft>(api, deliveryPost({ request, answer, requestId, allowIbm: true, designId: designId || undefined })),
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
  const pending = draft.isPending || execute.isPending
  const reviewing = proposal && savedDraft?.planId ? { proposal, planId: savedDraft.planId, target: savedDraft } : null
  const question = savedDraft?.kind === 'question' ? savedDraft.message : undefined
  const step = reviewing ? 1 : 0
  const enabled = canManage && available.data?.enabled === true && !available.isError
  const provision = available.data?.blocker
  const expired = Boolean(savedDraft?.expiresAt && Date.parse(savedDraft.expiresAt) <= now)
  const runnerReady = available.data?.runner === 'Ready'
  const prerequisites = available.data?.prerequisites
  const baseChanged = Boolean(reviewing && setup.data?.commit && reviewing.target.base !== setup.data.commit)
  const repositoryAuth = new URLSearchParams(location.search).get('repositoryAuth')
  const canSubmit = enabled && !pending && !boardCard && (reviewing ? runnerReady && !expired && !baseChanged && !setup.isPending
    : Boolean(briefId || (request.trim() && (!question || answer.trim()))))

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
    if (enabled) heading.current?.focus()
  }, [enabled, step])

  /** Removes the temporary form after the server confirms its save. */
  function clearSavedFields() {
    if (!boardCard) try { sessionStorage.removeItem(storageKey) } catch { /* Optional storage. */ }
  }

  /** Keeps edits to the current proposal separate from its immutable server draft. */
  function setProposal(proposal: FeatureProposal) {
    setFields(current => ({ ...current, proposal }))
  }

  function backToDescription() {
    setFields(current => ({ ...current, proposal: undefined, draft: undefined, attempt: undefined }))
    setup.reset()
    draft.reset()
    execute.reset()
  }

  function submit(event: FormEvent) {
    event.preventDefault()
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
          <h1>{briefId ? 'Implement feature' : 'New feature'}</h1>
          <p className="eyebrow">Features / Delivery</p>
        </div>
        <div className="wizard-bar-actions"><ThemeToggle />
          {pending ? <button className="button button-secondary" type="button" disabled><Icon name="close" /> Exit wizard</button>
            : <Link className="button button-secondary" to={backLink}><Icon name="close" /> Exit wizard</Link>}
        </div>
      </div>
    </header>
    <main className="wizard-main">
      <div className="wizard-width wizard-intro">
        <p>{boardCard ? 'Review the local feature and link it to this card.' : 'Save a local record, or plan and test an implementation before publishing.'}</p>
        {enabled ? <ol className="wizard-path" aria-label="Delivery steps">
          {[[briefId ? 'Use brief' : 'Describe', 'Define the outcome'], ['Review plan', 'Confirm scope and target'], ['Delivery', 'Review code and publish']].map(([title, detail], index) =>
            <li key={title} aria-current={index === step ? 'step' : undefined} data-complete={index < step}>
              <span className="wizard-step-number" aria-hidden="true">{index < step ? <Icon name="check" /> : `0${index + 1}`}</span>
              <span><strong>{title}</strong><small>{detail}</small>{index < step ? <span className="visually-hidden"> (completed)</span> : null}</span>
            </li>)}
        </ol> : null}
      </div>
       {canManage && !boardCard && available.isFetching ? <div className="wizard-width"><FeatureActivity title="Checking delivery setup"
         detail="Prism is checking the repository, AI profile and local Podman runner for this project." /></div> : null}
       {canManage && !boardCard && (available.error || available.data?.enabled === false) ? <div className="wizard-width">
        <section className="wizard-card" aria-labelledby={`${id}-setup`}>
          <h2 id={`${id}-setup`}>Delivery setup required</h2>
           <p className="notice" role="status">{available.error ? 'Prism could not verify delivery setup.' : available.data?.reason ?? 'The local coding runner is not configured for this project.'}</p>
          <div className="button-row">
            {provision === 'DeliverySettings' ? <Link className="button button-primary" to={`/projects/${projectId}/delivery`}>Delivery settings</Link> : null}
            {provision === 'TrackerSettings' ? <Link className="button button-primary" to={`${home}?view=tracker`}>Tracker settings</Link> : null}
             {provision === 'AiSettings' ? <Link className="button button-primary" to={`/projects/${projectId}/connections?settings=1&tab=ai`}>AI settings</Link> : null}
             {provision === 'DeliverySetup' ? <Link className="button button-primary" to={`/projects/${projectId}/details`}>Open delivery setup</Link> : null}
             {provision === 'RepositoryAuthorization' ? <button className="button button-primary" type="button" disabled={authorize.isPending}
               onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
             {provision === 'RunnerProfile' || provision === 'DeliverySetup' ? <Link className={`button ${provision === 'RunnerProfile' ? 'button-primary' : 'button-secondary'}`} to={briefId ? `${home}/${briefId}?tab=team-review` : `${home}?view=prism`}>{briefId ? 'Open Team review' : 'Open Prism features'}</Link> : null}
            <button type="button" className="button button-secondary" disabled={available.isFetching} onClick={() => void available.refetch()}>Check again</button>
          </div>
        </section>
      </div> : null}
       {boardCard ? <div className="wizard-width wizard-card"><h2>Add Prism details</h2><p>Link a local record to the existing card. GitHub is unchanged.</p>
         <button type="button" className="button button-primary" onClick={() => setLocal(true)}>Review local record</button></div> :
       <form className="wizard-form" aria-labelledby={`${id}-step`} onSubmit={submit}>
        <div className="wizard-width wizard-layout">
          <section className="wizard-card wizard-fields">
            <div className="wizard-card-heading"><span className="icon-tile"><Icon name={reviewing ? 'check' : 'file'} /></span><div>
              <h2 id={`${id}-step`} ref={heading} tabIndex={-1}>{reviewing ? 'Review your plan' : briefId ? 'Prepare implementation' : 'What should change?'}</h2>
              <p>{reviewing ? briefId ? 'This plan uses the accepted brief as saved.' : 'Check the expected behavior and edit the criteria before starting.' : 'Describe the outcome and how you’ll know it works.'}</p>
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
                {!runnerReady && !available.isFetching ? <p className="notice" role="status">{available.data?.runner === 'NotConfigured' ? 'The local coding runner is not configured for this repository.' : 'Start the local Podman runner before implementation.'} <button className="button button-secondary" type="button" onClick={() => void available.refetch()}>Check runner again</button></p> : null}
               </> : briefId ? <>
                  <p>{enabled ? 'Prism verifies the runner’s main commit and keeps the existing feature and any confirmed issue.' : 'The brief and any confirmed issue stay saved. Repository checks below are independent of the local runner.'}</p>
                 {enabled && savedBrief.data?.hasPenpotFrame && account?.account.canManageWorkstation ? <div className="wizard-field">
                   <ToggleSwitch checked={usePenpot} disabled={pending} onChange={setUsePenpot}>Use the reviewed Penpot design in code</ToggleSwitch>
                  {usePenpot ? <small>Keep the attached frame’s page as the only Penpot tab connected to MCP. Prism reads the frame for your review; starting implementation sends that snapshot to IBM.</small> : null}
                </div> : null}
              </> : <>
              <div className="wizard-field"><label htmlFor={`${id}-request`}>Describe the feature</label>
                 <textarea id={`${id}-request`} required maxLength={2200} rows={6} placeholder="Describe the expected behavior and what should stay unchanged…" value={request} disabled={pending}
                    onChange={event => { setFields({ request: event.target.value, answer: '', designId }); draft.reset() }} />
                <small className="wizard-count">{request.length.toLocaleString()} / 2,200 characters</small>
              </div>
              {question ? <div className="wizard-field notice"><label htmlFor={`${id}-answer`}>{question}</label><input id={`${id}-answer`} required maxLength={500} value={answer} disabled={pending}
                 onChange={event => setFields({ ...fields, answer: event.target.value, attempt: undefined })} /></div> : null}
              {!question && answer ? <div className="wizard-field"><label htmlFor={`${id}-answer`}>Previous clarification</label><input id={`${id}-answer`} maxLength={500} value={answer} disabled={pending}
                onChange={event => setFields({ ...fields, answer: event.target.value, attempt: undefined })} /></div> : null}
               {savedDraft?.kind === 'answer' ? <p className="notice" role="status">{savedDraft.message}</p> : null}
                 {enabled ? <>
               <div className="wizard-field"><label htmlFor={`${id}-design`}>Figma frame <small>(optional)</small></label>
                 <select id={`${id}-design`} value={designId} disabled={pending} onChange={event => setFields({ ...fields, designId: event.target.value, attempt: undefined })}>
                   <option value="">No frame</option>{frames.map(item => <option key={item.id} value={item.id}>{item.sourceUrl}</option>)}
                   {designId && !frames.some(item => item.id === designId) ? <option value={designId}>Previously selected frame</option> : null}
                 </select><small className="secondary">Attached as a reference. The frame is not used by the AI plan.</small>
                 {sources.isFetching && !sources.data ? <BusyStatus>Loading saved Figma frames…</BusyStatus> : null}
                 {sources.isError ? <p role="status">Saved frames could not be loaded. <button type="button" className="button button-secondary" onClick={() => void sources.refetch()}>Retry</button></p> : null}
                 {sources.data?.truncated ? <small>Only the first 100 saved source links were loaded.</small> : null}
                </div></> : null}
             </>}
             {draft.error || execute.error ? <p className="notice error" role="alert">{(execute.error ?? draft.error)?.message}</p> : null}
             {[draft.error, execute.error].some(error => error instanceof FeatureRequestError && error.code === 'RepositoryAuthorization') ?
               <button type="button" className="button button-secondary" disabled={authorize.isPending}
                 onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
             {authorize.isPending ? <BusyStatus>Opening GitHub authorization…</BusyStatus> : null}
             {authorize.error && setup.data?.repositoryStatus !== 'RepositoryAuthorization' ? <p role="alert">{authorize.error.message}</p> : null}
             <ProjectBrain projectId={projectId} exclude={briefId ?? undefined} text={reviewing ? [reviewing.proposal.title, reviewing.proposal.description, ...reviewing.proposal.acceptanceCriteria].join('\n') : [request, answer].join('\n')} />
          </section>
           {canManage ? <aside className="wizard-context" aria-label="Delivery context">
            {reviewing ? <section className="wizard-card">
              <div className="wizard-card-heading"><span className="icon-tile"><Icon name="branch" /></span><div><h2>Delivery target</h2><p>Pinned for this plan</p></div></div>
              <dl className="delivery-target-fields">
                <div><dt>Repository</dt><dd><code>{reviewing.target.repository}</code></dd></div>
                <div><dt>Base commit</dt><dd><code title={reviewing.target.base}>main @ {reviewing.target.base?.slice(0, 12)}</code></dd></div>
                <div><dt>Feature branch</dt><dd><code>{reviewing.target.branch}</code></dd></div>
                  <div><dt>Project board</dt><dd>{reviewing.target.board || 'Not configured · optional for code delivery'}</dd></div>
                 {reviewing.target.checkProfile ? <div><dt>Verification</dt><dd>{deliveryCheckProfiles[reviewing.target.checkProfile]}</dd></div> : null}
                 {reviewing.target.designId ? <div><dt>Design</dt><dd>Attached · not used in the AI plan</dd></div> : null}
                 {reviewing.target.designContext ? <div><dt>Design input</dt><dd><a href={reviewing.target.designContext.url} target="_blank" rel="noreferrer">Open Penpot frame</a>
                   {' · '}{reviewing.target.designContext.layout.layers.length} supported layers{reviewing.target.designContext.revision != null ? ` · revision ${reviewing.target.designContext.revision}` : ''} read {new Date(reviewing.target.designContext.observedAt).toLocaleString()}. This snapshot will be sent to IBM.
                   <PenpotLayoutPreview layout={reviewing.target.designContext.layout} label="Penpot snapshot used for implementation" />
                 </dd></div> : briefId ? <div><dt>Design input</dt><dd>Specification only</dd></div> : null}
              </dl>
               <p className="secondary">Implementation runs locally. Issue, branch, PR and board updates require later approval.</p>
                {reviewing.target.codeRulesRevision != null ? <p className="secondary">Project Code rules · revision {reviewing.target.codeRulesRevision}. <Link to={`/projects/${projectId}/code`}>View rules</Link></p> : null}
                {(reviewing.target.files?.length || reviewing.target.sources?.length) ? <details className="form-divider"><summary>Context used for this plan</summary>
                 <ul className="compact-list">{reviewing.target.files?.map(file => <li key={file}><code>{file}</code></li>)}
                   {reviewing.target.sources?.map(source => <li key={source.id}><Link to={`${home}/${source.featureId}`}>{source.label}</Link> · revision {source.revision}</li>)}</ul>
               </details> : null}
              <p className="secondary">Prism runs offline BA (Backend) and FE (Frontend) checks and saves the tested commit for review before publishing.</p>
            </section> : <section className="wizard-card">
              <div className="wizard-card-heading"><span className="icon-tile"><Icon name="info" /></span><div><h2>What happens next</h2></div></div>
              <ul className="wizard-guide"><li><Icon name="file" /><span><strong>Review the plan</strong><small>Check scope and acceptance criteria before work starts.</small></span></li>
                <li><Icon name="code" /><span><strong>Review the tested code</strong><small>Inspect the diff and check results before opening a PR.</small></span></li></ul>
               {!briefId ? <p className="wizard-disclosure" id={`${id}-sharing`}>Review plan allows Prism to send this request, limited code excerpts and matching approved decisions to IBM. Your edits are kept in this browser tab; do not enter secrets.</p> : null}
             </section>}
              <section className="wizard-card form-divider" aria-label="Readiness by step">
                <h2>Readiness by step</h2>
                {prerequisites ? <dl className="delivery-target-fields">
                  <div><dt>Save local record</dt><dd>No external prerequisites</dd></div>
                  <div><dt>Review plan</dt><dd>{prerequisites.repositoryConfigured ? 'Repo configured' : 'Configure the delivery repository'} · {prerequisites.model === 'Ready' ? 'IBM profile configured' : `IBM setup: ${prerequisites.model}`}</dd></div>
                   <div><dt>Start implementation</dt><dd>{prerequisites.runner === 'Ready' ? 'Local runner ready' : prerequisites.runner === 'NotConfigured' ? 'No coding runner configured for this project' : 'Start rootless Podman and check its images'}</dd></div>
                  <div><dt>Publish</dt><dd>Tested commit, repo authorization and separate approval. {prerequisites.boardConfigured ? 'Board sync is separate.' : 'A board is needed only for board sync.'}</dd></div>
                </dl> : null}
                <p className="secondary">Check GitHub to verify read access. A successful read does not confirm write permissions.</p>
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
                 <div><dt>Board</dt><dd>{setup.data.boardStatus === 'ReadSucceeded' ? setup.data.hasBoardWriteGrant ? 'Read verified · app has a write grant' : 'Read verified · read-only' : setup.data.boardStatus}</dd></div>
                 {setup.data.columns.length ? <div><dt>Observed columns</dt><dd>{setup.data.columns.join(' · ')}</dd></div> : null}
                 <div><dt>Checked</dt><dd>{new Date(setup.data.observedAt).toLocaleString()}</dd></div>
               </dl> : <p className="secondary">Access to the selected resources has not been checked in this visit.</p>}
             </section>
           </aside> : null}
        </div>
        <footer className="delivery-actionbar">
          <div className="wizard-width wizard-bar-content">
             <div className="delivery-action-note"><strong>{reviewing ? 'Starts implementation and checks' : briefId ? 'Next: review the plan' : 'Save the feature in Prism'}</strong>
                <small>{reviewing ? 'Prism sends the approved plan and bounded code context to IBM. Nothing is written to GitHub.' : briefId ? 'The existing feature is reused.' : 'Save without external services. You can add a design, plan implementation or attach a pull request later.'}</small></div>
            <div className="wizard-bar-actions">
                {reviewing ? <button className="button button-secondary" type="button" disabled={pending} onClick={backToDescription}><Icon name="back" /> {briefId ? 'Back to brief' : 'Back to request'}</button> : null}
                  {!briefId ? <button className={`button ${reviewing ? 'button-secondary' : 'button-primary'}`} type="button" disabled={pending} onClick={() => setLocal(true)}>Save local record</button> : null}
                 {canManage && !briefId && !reviewing && !pending ? <Link className="text-link" to={`${home}/design`}
                   state={{ featureListSearch: listSearch, featureRequest: request, fromNewFeature: true }}>Add a design before saving</Link> : null}
               {canManage && (enabled || reviewing) ? <button className={`button ${briefId || reviewing ? 'button-primary' : 'button-secondary'}`} type="submit" aria-describedby={reviewing || briefId ? undefined : `${id}-sharing`} disabled={!canSubmit}>
                 {reviewing ? execute.isPending ? 'Submitting…' : 'Start implementation' : draft.isPending ? 'Preparing plan…' : 'Review plan'}
                {pending ? <Spinner small /> : <Icon name={reviewing ? 'play' : 'arrow'} />}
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
