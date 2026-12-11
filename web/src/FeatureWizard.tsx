// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Direct feature planning, review and execution.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useEffect, useId, useRef, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router'
import { Icon } from './WorkspaceUi'
import { ThemeToggle } from './ThemeToggle'
import { deliveryPost, featureDeliveryRequest, useFeatureWizard, type FeatureProposal } from './featureDeliveryApi'
import { FeatureActivity } from './FeatureActivity'
import './FeatureDelivery.css'

type Draft = { kind: string; message: string; planId?: string; repository?: string; base?: string; board?: string; branch?: string; canWriteBoard: boolean; proposal?: FeatureProposal }

/** Keeps one request and editable review outside chat and opens the feature after durable queue admission. */
export function FeatureWizard({ projectId, projectName }: { projectId: string; projectName: string }) {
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
  const listSearch = typeof location.state?.featureListSearch === 'string' ? location.state.featureListSearch : ''
  const backLink = briefId ? `${home}/${encodeURIComponent(briefId)}` : { pathname: home, search: listSearch }
  const heading = useRef<HTMLHeadingElement>(null)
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
  const step = reviewing ? 1 : 0
  const enabled = available.data?.enabled === true && !available.isError
  const provision = available.data?.blocker
  const canSubmit = !pending && (Boolean(reviewing) || Boolean(briefId) || (Boolean(request.trim()) && (!question || Boolean(answer.trim()))))

  useEffect(() => {
    if (enabled) heading.current?.focus()
  }, [enabled, step])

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

  return <div className="feature-wizard">
    <header className="wizard-topbar">
      <div className="wizard-width wizard-bar-content">
        <div className="wizard-identity"><span className="icon-tile"><Icon name="prism" /></span>
          <div><strong>{projectName}</strong><small>Feature delivery wizard</small></div>
        </div>
        <div className="wizard-bar-actions"><ThemeToggle />
          {pending ? <button className="button button-secondary" type="button" disabled><Icon name="close" /> Exit wizard</button>
            : <Link className="button button-secondary" to={backLink}><Icon name="close" /> Exit wizard</Link>}
        </div>
      </div>
    </header>
    <main className="wizard-main">
      <div className="wizard-width wizard-hero">
        <p className="eyebrow">Features / Delivery</p>
        <h1>{briefId ? 'Implement feature' : 'New feature'}</h1>
        <p>Define the change, approve the plan, then review the tested code before publishing.</p>
        {enabled ? <ol className="wizard-path" aria-label="Delivery steps">
          {[[briefId ? 'Use brief' : 'Describe', 'Define the outcome'], ['Review plan', 'Confirm scope and target'], ['Delivery', 'Review code and publish']].map(([title, detail], index) =>
            <li key={title} aria-current={index === step ? 'step' : undefined} data-complete={index < step}>
              <span className="wizard-step-number" aria-hidden="true">{index < step ? <Icon name="check" /> : `0${index + 1}`}</span>
              <span><strong>{title}</strong><small>{detail}</small>{index < step ? <span className="visually-hidden"> (completed)</span> : null}</span>
            </li>)}
        </ol> : null}
      </div>
      {available.isPending ? <div className="wizard-width"><FeatureActivity title="Checking delivery setup" detail="Prism is checking the implementation profile for this project." /></div> : null}
      {available.error || available.data?.enabled === false ? <div className="wizard-width">
        <section className="wizard-card" aria-labelledby={`${id}-setup`}>
          <h2 id={`${id}-setup`}>Delivery setup required</h2>
          <p className="notice" role="status">{available.error ? 'Prism could not verify delivery setup.' : available.data?.reason ?? 'The local DishRating implementation profile is not configured for this project.'}</p>
          <div className="button-row">
            {provision === 'DeliverySettings' ? <Link className="button button-primary" to={`/projects/${projectId}/delivery`}>Delivery settings</Link> : null}
            {provision === 'TrackerSettings' ? <Link className="button button-primary" to={`${home}?view=tracker`}>Tracker settings</Link> : null}
            {provision === 'AiSettings' ? <Link className="button button-primary" to="/settings/ai">AI settings</Link> : null}
            <button type="button" className="button button-secondary" disabled={available.isFetching} onClick={() => void available.refetch()}>Check again</button>
          </div>
        </section>
      </div> : null}
      {enabled ? <form className="wizard-form" aria-labelledby={`${id}-step`} onSubmit={submit}>
        <div className="wizard-width wizard-layout">
          <section className="wizard-card wizard-fields">
            <div className="wizard-card-heading"><span className="icon-tile"><Icon name={reviewing ? 'check' : 'file'} /></span><div>
              <h2 id={`${id}-step`} ref={heading} tabIndex={-1}>{reviewing ? 'Review your plan' : briefId ? 'Prepare implementation' : 'What should change?'}</h2>
              <p>{reviewing ? briefId ? 'This plan uses the accepted brief as published.' : 'Check the expected behavior and edit the criteria before starting.' : 'Describe the outcome and how you’ll know it works.'}</p>
            </div></div>
            {draft.isPending ? <FeatureActivity title="Preparing your plan" detail={briefId ? 'Prism verifies the current main commit and loads the approved brief.' : 'Prism reads the current main commit and drafts the acceptance criteria.'} /> : null}
            {execute.isPending ? <FeatureActivity title="Starting implementation" detail="Prism checks the approved base and queues the feature." /> : null}
            {reviewing ? <>
              <div className="wizard-field"><label htmlFor={`${id}-title`}>Feature name</label>
                <input id={`${id}-title`} required maxLength={120} value={reviewing.proposal.title} disabled={pending} readOnly={!!briefId} onChange={event => setProposal({ ...reviewing.proposal, title: event.target.value })} />
              </div>
              <div className="wizard-field"><label htmlFor={`${id}-scope`}>Expected behavior</label>
                <textarea id={`${id}-scope`} rows={3} required maxLength={500} value={reviewing.proposal.description} disabled={pending} readOnly={!!briefId} onChange={event => setProposal({ ...reviewing.proposal, description: event.target.value })} />
              </div>
              <fieldset className="wizard-fields wizard-criteria" disabled={pending}><legend>Acceptance criteria</legend>
                {reviewing.proposal.acceptanceCriteria.map((criterion, index) => <div className="wizard-criterion" key={index}>
                  <span aria-hidden="true">{index + 1}</span><textarea rows={2} aria-label={`Criterion ${index + 1}`} required maxLength={140} value={criterion} readOnly={!!briefId}
                    onChange={event => setProposal({ ...reviewing.proposal, acceptanceCriteria: reviewing.proposal.acceptanceCriteria.map((value, i) => i === index ? event.target.value : value) })} />
                </div>)}
              </fieldset>
              <div className="wizard-field"><label htmlFor={`${id}-assumptions`}>Assumptions <small>(up to 3, one per line)</small></label>
                <textarea id={`${id}-assumptions`} maxLength={362} rows={3} defaultValue={reviewing.proposal.assumptions.join('\n')} disabled={pending} readOnly={!!briefId}
                  onChange={event => setProposal({ ...reviewing.proposal, assumptions: event.target.value.split('\n').map(value => value.trim()).filter(Boolean) })} />
              </div>
            </> : briefId ? <p>The plan uses the accepted brief and records a fresh GitHub main commit. Starting implementation reuses the existing feature and issue.</p> : <>
              <div className="wizard-field"><label htmlFor={`${id}-request`}>Describe the feature</label>
                <textarea id={`${id}-request`} required maxLength={2200} rows={6} placeholder="Example: Let me rename a dish directly from the list, with a confirmation after saving…" value={request} disabled={pending}
                  onChange={event => { setRequest(event.target.value); draft.reset(); setAnswer('') }} />
                <small className="wizard-count">{request.length.toLocaleString()} / 2,200 characters</small>
              </div>
              {question ? <div className="wizard-field notice"><label htmlFor={`${id}-answer`}>{question}</label><input id={`${id}-answer`} required maxLength={500} value={answer} disabled={pending}
                onChange={event => setAnswer(event.target.value)} /></div> : null}
              {draft.data?.kind === 'answer' ? <p className="notice" role="status">{draft.data.message}</p> : null}
              {frames.length ? <div className="wizard-field"><label htmlFor={`${id}-design`}>Figma frame <small>(optional)</small></label>
                <select id={`${id}-design`} value={designId} disabled={pending} onChange={event => setDesignId(event.target.value)}>
                  <option value="">No frame</option>{frames.map(item => <option key={item.id} value={item.id}>{item.sourceUrl}</option>)}
                </select><small className="secondary">Available on the feature page; the frame is not sent to IBM.</small></div> : null}
            </>}
            {draft.error || execute.error ? <p className="notice error" role="alert">{(execute.error ?? draft.error)?.message}</p> : null}
          </section>
          <aside className="wizard-context" aria-label="Delivery context">
            {reviewing ? <section className="wizard-card">
              <div className="wizard-card-heading"><span className="icon-tile"><Icon name="branch" /></span><div><h2>Delivery target</h2><p>Pinned for this plan</p></div></div>
              <dl className="delivery-target-fields">
                <div><dt>Repository</dt><dd><code>{reviewing.target.repository}</code></dd></div>
                <div><dt>Base commit</dt><dd><code title={reviewing.target.base}>main @ {reviewing.target.base?.slice(0, 12)}</code></dd></div>
                <div><dt>Feature branch</dt><dd><code>{reviewing.target.branch}</code></dd></div>
                <div><dt>Project board</dt><dd>{reviewing.target.board}</dd></div>
                {designId ? <div><dt>Design</dt><dd>Saved Figma frame</dd></div> : null}
              </dl>
              <p className="secondary">{reviewing.target.canWriteBoard ? 'Prism can update the linked issue when your board offers Todo, In Progress and Done. Board updates are separate from merging the PR.' : 'Board access is read-only or unavailable. The issue may appear through GitHub automation; Prism will report the result.'}</p>
              <p className="secondary">Prism runs offline .NET and React builds and the available checks. Verify any remaining criteria manually.</p>
            </section> : <section className="wizard-card">
              <div className="wizard-card-heading"><span className="icon-tile"><Icon name="info" /></span><div><h2>What happens next</h2></div></div>
              <ul className="wizard-guide"><li><Icon name="file" /><span><strong>Review the plan</strong><small>Check scope and acceptance criteria before work starts.</small></span></li>
                <li><Icon name="code" /><span><strong>Review the tested code</strong><small>Inspect the diff and check results before opening a PR.</small></span></li></ul>
              {!briefId ? <p className="wizard-disclosure" id={`${id}-sharing`}>Review plan allows Prism to send this request, limited code excerpts and matching approved decisions to IBM. GitHub is unchanged at this step.</p> : null}
            </section>}
          </aside>
        </div>
        <footer className="delivery-actionbar">
          <div className="wizard-width wizard-bar-content">
            <div className="delivery-action-note"><strong>{reviewing ? 'Starts implementation and checks' : 'Next: review the plan'}</strong>
              <small>{reviewing ? 'You’ll approve the pull request separately.' : briefId ? 'The existing brief and issue are reused.' : 'No implementation starts at this step.'}</small></div>
            <div className="wizard-bar-actions">
              {reviewing ? <button className="button button-secondary" type="button" disabled={pending} onClick={backToDescription}><Icon name="back" /> {briefId ? 'Back to brief' : 'Back to request'}</button> : null}
              <button className="button button-primary" type="submit" aria-describedby={reviewing || briefId ? undefined : `${id}-sharing`} disabled={!canSubmit}>
                {reviewing ? execute.isPending ? 'Starting…' : 'Start implementation' : draft.isPending ? 'Preparing plan…' : 'Review plan'}
                <Icon name={reviewing ? 'play' : 'arrow'} />
              </button>
            </div>
          </div>
        </footer>
      </form> : null}
    </main>
  </div>
}
