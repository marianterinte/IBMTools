// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Direct feature planning, review and execution.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'
import { deliveryPost, featureDeliveryRequest, useFeatureWizard, type FeatureProposal } from './featureDeliveryApi'
import { FeatureActivity } from './FeatureActivity'
import './FeatureDelivery.css'

type Draft = { kind: string; message: string; planId?: string; repository?: string; base?: string; board?: string; branch?: string; canWriteBoard: boolean; proposal?: FeatureProposal }

/** Keeps one request and editable review outside chat and opens the feature after durable queue admission. */
export function FeatureWizard({ projectId }: { projectId: string }) {
  const id = useId()
  const cache = useQueryClient()
  const navigate = useNavigate()
  const location = useLocation()
  const available = useFeatureWizard(projectId)
  const briefId = new URLSearchParams(location.search).get('brief')
  const [request, setRequest] = useState(() => typeof location.state?.featureRequest === 'string' ? location.state.featureRequest.slice(0, 2200) : '')
  const [answer, setAnswer] = useState('')
  const [designId, setDesignId] = useState('')
  const [proposal, setProposal] = useState<FeatureProposal>()
  const api = `/api/v1/projects/${projectId}/feature-plans`
  const home = `/projects/${projectId}/features`
  const sources = useQuery({ queryKey: ['project', projectId, 'feature-wizard-frames'], enabled: available.data?.enabled === true, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ items: { id: string; provider: string; sourceUrl: string }[] }>(`/api/v1/projects/${projectId}/source-selections`, { signal }) })
  const frames = sources.data?.items.filter(item => item.provider === 'Figma' && new URL(item.sourceUrl).searchParams.has('node-id')) ?? []
  const draft = useMutation({
    mutationFn: (answer?: string) => briefId
      ? featureDeliveryRequest<Draft>(`/api/v1${home}/${encodeURIComponent(briefId)}/implementation-plan`, { method: 'POST' })
      : featureDeliveryRequest<Draft>(api, deliveryPost({ request, answer, allowIbm: true, designId: designId || undefined })),
    onSuccess: response => setProposal(response.proposal),
  })
  const execute = useMutation({
    mutationFn: ({ planId, proposal }: { planId: string; proposal: FeatureProposal }) =>
      featureDeliveryRequest<{ featureId: string }>(`${api}/${planId}/execute`, deliveryPost({ approved: true, proposal })),
    onSuccess: ({ featureId }) => {
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'features'] })
      void navigate(`${home}/${featureId}?tab=delivery`)
    },
  })
  const pending = draft.isPending || execute.isPending
  const reviewing = proposal && draft.data?.planId ? { proposal, planId: draft.data.planId, target: draft.data } : null
  const question = draft.data?.kind === 'question' ? draft.data.message : undefined

  function backToDescription() {
    setProposal(undefined)
    draft.reset()
    execute.reset()
    setAnswer('')
  }

  function submit(event: FormEvent) {
    event.preventDefault()
    if (pending || available.isError || available.data?.enabled !== true) return
    if (reviewing) execute.mutate({ planId: reviewing.planId, proposal: reviewing.proposal })
    else if (briefId || (request.trim() && (!question || answer.trim()))) draft.mutate(question ? answer : undefined)
  }

  const blocker = available.data?.blocker
  return <>
    <PageIntro eyebrow="Features / Implementation" title={briefId ? 'Implement feature' : 'Feature delivery wizard'} description={briefId ? 'Review implementation using the existing brief and GitHub issue.' : 'Describe the change, review the plan, then let Prism implement and verify it.'}
      action={<Link className="button button-secondary" to={home}><Icon name="back" /> Features</Link>} />
    {available.isPending ? <p className="panel" role="status">Checking the available implementation profile…</p> : null}
    {available.error || available.data?.enabled === false ? <section className="panel">
      <h2>Delivery setup required</h2>
      <p className="notice" role="status">{available.error ? 'Prism could not verify delivery setup.' : available.data?.reason ?? 'The local DishRating implementation profile is not configured for this project.'}</p>
      <div className="button-row">
        {blocker === 'DeliverySettings' ? <Link className="button button-secondary" to={`/projects/${projectId}/delivery`}>Delivery settings</Link> : null}
        {blocker === 'TrackerSettings' ? <Link className="button button-secondary" to={`${home}?view=tracker`}>Tracker settings</Link> : null}
        {blocker === 'AiSettings' ? <Link className="button button-secondary" to="/settings/ai">AI settings</Link> : null}
        <button type="button" className="button button-secondary" disabled={available.isFetching} onClick={() => void available.refetch()}>Check again</button>
      </div>
    </section> : null}
    {!available.isError && available.data?.enabled ? <WorkspaceColumns context={<ContextCard title="Feature delivery" icon="layers">
      <ol className="wizard-path"><li aria-current={!reviewing ? 'step' : undefined}>Describe the change</li>
        <li aria-current={reviewing ? 'step' : undefined}>Review &amp; execute</li><li>Verify and publish</li></ol>
      <p>Execute creates or reuses the GitHub task and starts from the reviewed main commit. You review the tested changes before publishing the branch and PR.</p>
    </ContextCard>}>
      <form className="panel wizard-form" aria-label={reviewing ? 'Review feature plan' : 'Describe feature'} onSubmit={submit}>
        <h2>{reviewing ? 'Review your plan' : briefId ? 'Prepare implementation' : 'What should change?'}</h2>
        {draft.isPending ? <FeatureActivity title="Preparing your plan" detail={briefId ? 'Prism verifies the current main commit and loads the approved brief.' : 'Prism reads the current main commit and drafts the acceptance criteria.'} /> : null}
        {execute.isPending ? <FeatureActivity title="Starting implementation" detail="Prism checks the approved base and queues the feature." /> : null}
        {reviewing ? <>
          <p className="secondary">{briefId ? 'You are implementing the accepted brief as published.' : 'Edit the outcome and criteria before executing. The delivery target is fixed for this plan.'}</p>
          <label htmlFor={`${id}-title`}>Feature name</label>
          <input id={`${id}-title`} required maxLength={120} value={reviewing.proposal.title} disabled={pending} readOnly={!!briefId} onChange={event => setProposal({ ...reviewing.proposal, title: event.target.value })} />
          <label htmlFor={`${id}-scope`}>Expected behavior</label>
          <input id={`${id}-scope`} required maxLength={500} value={reviewing.proposal.description} disabled={pending} readOnly={!!briefId} onChange={event => setProposal({ ...reviewing.proposal, description: event.target.value })} />
          <fieldset className="wizard-fields" disabled={pending}><legend>Acceptance criteria</legend>
            {reviewing.proposal.acceptanceCriteria.map((criterion, index) => <input key={index} aria-label={`Criterion ${index + 1}`} required maxLength={140} value={criterion} readOnly={!!briefId}
              onChange={event => setProposal({ ...reviewing.proposal, acceptanceCriteria: reviewing.proposal.acceptanceCriteria.map((value, i) => i === index ? event.target.value : value) })} />)}
          </fieldset>
          <label htmlFor={`${id}-assumptions`}>Assumptions <small>(up to 3, one per line)</small></label>
          <textarea id={`${id}-assumptions`} maxLength={362} rows={3} defaultValue={reviewing.proposal.assumptions.join('\n')} disabled={pending} readOnly={!!briefId}
            onChange={event => setProposal({ ...reviewing.proposal, assumptions: event.target.value.split('\n').map(value => value.trim()).filter(Boolean) })} />
          <div className="wizard-target">
            <strong>Delivery target</strong><p><code>{reviewing.target.repository}</code> · <code>main @ {reviewing.target.base?.slice(0, 12)}</code></p>
            <p>Target branch: <code>{reviewing.target.branch}</code></p>
            <p>Board: {reviewing.target.board}</p>
            <p className="secondary">Task lifecycle: Todo → In Progress while Prism implements → Done once GitHub confirms the PR.</p>
            {designId ? <p>Figma: saved frame linked for reference.</p> : null}
            {!reviewing.target.canWriteBoard ? <p className="secondary">Board access is read-only or unavailable. The issue may appear through GitHub automation; Prism will report the result.</p> : null}
            <p className="secondary">Offline .NET and React builds and available automated checks. Criteria without an automated check need manual review.</p>
          </div>
        </> : briefId ? <p>The plan uses the accepted brief and records a fresh GitHub main commit. Execute will reuse the existing feature and issue.</p> : <>
          <label htmlFor={`${id}-request`}>Describe the feature</label>
          <textarea id={`${id}-request`} required maxLength={2200} rows={5} placeholder="Let me rename a dish directly from the list…" value={request} disabled={pending}
            onChange={event => { setRequest(event.target.value); draft.reset(); setAnswer('') }} />
          {question ? <div className="wizard-fields notice"><label htmlFor={`${id}-answer`}>{question}</label><input id={`${id}-answer`} required maxLength={500} value={answer} disabled={pending}
            onChange={event => setAnswer(event.target.value)} /></div> : null}
          {draft.data?.kind === 'answer' ? <p className="notice" role="status">{draft.data.message}</p> : null}
          {frames.length ? <><label htmlFor={`${id}-design`}>Figma frame <small>(optional)</small></label>
            <select id={`${id}-design`} value={designId} disabled={pending} onChange={event => setDesignId(event.target.value)}>
              <option value="">No frame</option>{frames.map(item => <option key={item.id} value={item.id}>{item.sourceUrl}</option>)}
            </select><small className="secondary">Available on the feature page; the frame is not sent to IBM.</small></> : null}
          <p className="secondary" id={`${id}-sharing`}>By selecting Review plan, you allow Prism to send this request, limited code excerpts and matching approved decisions to IBM. This does not change GitHub.</p>
        </>}
        {draft.error || execute.error ? <p className="notice error" role="alert">{(execute.error ?? draft.error)?.message}</p> : null}
        <div className="button-row">
          {reviewing ? <button className="button button-secondary" type="button" disabled={pending} onClick={backToDescription}>{execute.error ? 'Back to request' : 'Back'}</button> : null}
          <button className="button button-primary" type="submit" aria-describedby={reviewing || briefId ? undefined : `${id}-sharing`}
            disabled={pending || (!reviewing && !briefId && (!request.trim() || (!!question && !answer.trim())))}>
            {reviewing ? execute.isPending ? 'Starting…' : 'Execute' : draft.isPending ? 'Preparing plan…' : 'Review plan'}
          </button>
        </div>
      </form>
    </WorkspaceColumns> : null}
  </>
}
