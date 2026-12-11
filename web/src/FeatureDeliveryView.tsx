// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Feature-scoped delivery evidence and publication.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { Badge, CreateDialog } from './WorkspaceUi'
import { FeatureBoardStatus, FeatureIssue, FeaturePull } from './FeatureSourceDetails'
import { FeatureActivity } from './FeatureActivity'
import { deliveryPost, featureDeliveryRequest, implementationStages, publicationStages, type Delivery } from './featureDeliveryApi'

const status: Record<string, string> = {
  Queued: 'Queued', Implementing: 'Preparing the workspace', PreparingTask: 'Preparing the GitHub task', StartingTask: 'Moving the task to In Progress',
  WritingCode: 'Implementing the change', TestingApi: 'Building and testing the API', TestingWeb: 'Building and testing React', SavingCommit: 'Saving the verified commit',
  ReadyToPublish: 'Ready to publish', Publishing: 'Checking the approved changes', PushingBranch: 'Publishing the branch',
  ConfirmingIssue: 'Verifying the GitHub issue', OpeningPullRequest: 'Opening or verifying the PR', SyncingBoard: 'Updating the project board',
  Published: 'Published', PublishPartial: 'Publication incomplete', PublishUnknown: 'Publication unconfirmed',
  Blocked: 'Implementation blocked', Interrupted: 'Run interrupted', NeedsNewPlan: 'Needs a fresh plan',
  Legacy: 'Earlier chat delivery',
}
const implementationSteps = ['Prepare', 'Implement', 'API checks', 'React checks', 'Save commit']
const publicationSteps = ['Verify', 'Push branch', 'Confirm issue', 'Open PR', 'Sync board']
const implementationStep: Record<string, number> = { WritingCode: 1, TestingApi: 2, TestingWeb: 3, SavingCommit: 4 }

/** Presents the approved behavior without exposing implementation details by default. */
export function FeatureBrief({ delivery }: { delivery: Delivery }) {
  return <>
    <p className="record-text">{delivery.proposal.description}</p>
    <h3>Acceptance criteria</h3>
    <ul className="compact-list">{delivery.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
    <details><summary>Original request and assumptions</summary><p className="record-text">{delivery.request}</p>
      {delivery.proposal.assumptions.length ? <ul>{delivery.proposal.assumptions.map((assumption, index) => <li key={index}>{assumption}</li>)}</ul> : null}</details>
  </>
}

/** Keeps the reviewed diff and exact publication target together on the feature. */
export function FeatureDeliveryView({ projectId, featureId, delivery }: { projectId: string; featureId: string; delivery: Delivery }) {
  const [confirm, setConfirm] = useState<'publish' | 'board' | null>(null)
  const [confirmMerge, setConfirmMerge] = useState(false)
  const cache = useQueryClient()
  const key = ['project', projectId, 'features', 'delivery', featureId]
  const { evidence, publication } = delivery
  const resume = useMutation({
    mutationFn: () => featureDeliveryRequest(`/api/v1/projects/${projectId}/features/${featureId}/delivery/resume`,
      deliveryPost({ approved: true, base: delivery.base })),
    onSettled: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
  })
  const review = useMutation({
    mutationFn: () => featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/review`, { method: 'POST' }),
    onSuccess: result => { cache.setQueryData(key, result) },
  })
  const publish = useMutation({
    mutationKey: ['publish-feature', projectId, featureId],
    mutationFn: (action: 'publish' | 'board') => featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/publish`,
      deliveryPost({ approved: true, base: delivery.base, head: evidence?.run.commit, syncBoard: action === 'board' })),
    onSuccess: result => { cache.setQueryData(key, result); setConfirm(null) },
    onMutate: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
    onSettled: () => {
      void cache.invalidateQueries({ queryKey: key, exact: true })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
  })
  const merge = useMutation({
    mutationFn: (pull: { number: number; head: string }) => featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/merge`,
      deliveryPost({ approved: true, base: delivery.base, head: pull.head, number: pull.number })),
    onSuccess: result => { cache.setQueryData(key, result); setConfirmMerge(false) },
  })
  const pull = publication?.pullRequest
  const reviewedHead = evidence?.review?.head
  const canMerge = pull && !pull.merged && ['Published', 'PublishPartial'].includes(delivery.state)
    && reviewedHead === pull.head && evidence?.run.commit === pull.head
  const ready = (['ReadyToPublish', 'PublishPartial', 'PublishUnknown'].includes(delivery.state)
    || (delivery.state === 'Published' && delivery.boardStatus !== 'Done')) && evidence?.diff && evidence.run.commit
  const checksPassed = evidence?.run.status === 'Passed'
  const canRetry = delivery.state === 'Blocked' && ['RunnerUnavailable', 'BaseUnavailable', 'RunnerFailed', 'NoImplementation', 'ChecksFailed'].includes(evidence?.run.status ?? '')
  const canSyncBoard = pull && ['Published', 'PublishPartial', 'PublishUnknown'].includes(delivery.state)
  const implementing = implementationStages.includes(delivery.state)
  const publishing = publicationStages.includes(delivery.state)
  const active = implementing || publishing || publish.isPending
  const publishTitle = publishing ? status[delivery.state] : 'Waiting to publish'
  const boardOnly = confirm === 'board' || (publish.isPending && publish.variables === 'board')
  const pendingSteps = boardOnly ? ['Verify linked PR', 'Sync board'] : publicationSteps
  const pendingStep = boardOnly ? (delivery.state === 'SyncingBoard' ? 1 : 0) : Math.max(0, publicationStages.indexOf(delivery.state))
  const publishDetail = publishing ? 'Prism is verifying each GitHub step. You can return to this feature later.'
    : 'Prism is waiting for the runner or verifying the reviewed commit. Leave this dialog open to see the result.'
  const changes = evidence?.diff?.split(/(?=^diff --git )/m).filter(Boolean)
  return <section className="panel" aria-label="Feature delivery">
    <div className="panel-heading"><div><h2>Delivery</h2><p>{delivery.repository} · main @ <code>{delivery.base.slice(0, 12)}</code></p></div>
      <span role="status"><Badge tone={['Published', 'ReadyToPublish'].includes(delivery.state) ? 'good' : active || delivery.state === 'Legacy' ? 'neutral' : 'warning'}>{status[delivery.state] ?? delivery.state}</Badge></span></div>
    {implementing ? <FeatureActivity title={status[delivery.state]} detail="Prism records each stage as it starts. You can leave this page and come back."
      steps={implementationSteps} current={implementationStep[delivery.state] ?? 0} /> : null}
    {publishing || publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
    {evidence && !implementing ? <p>{evidence.run.message}</p> : null}
    {publication ? <p className={['PublishPartial', 'PublishUnknown'].includes(delivery.state) ? 'notice' : undefined}>{publication.message}</p> : null}
    <div className="delivery-artifacts">
      <article className="delivery-artifact"><strong>Code</strong><p>{evidence?.run.branch ? <code>{evidence.run.branch}</code> : 'Branch not created yet'}</p>
        {evidence?.run.commit ? <p>Tested SHA: <code>{evidence.run.commit.slice(0, 12)}</code></p> : null}
        {publication?.branchUrl ? <a href={publication.branchUrl} target="_blank" rel="noreferrer">Open branch in GitHub</a> : null}</article>
      <article className="delivery-artifact"><strong>Issue &amp; board</strong><p>{publication?.issueUrl ? `Issue #${publication.issueUrl.split('/').at(-1)}` : 'Issue not confirmed'}</p>
        {publication?.issueUrl && delivery.board ? <FeatureBoardStatus key={`${publication.issueUrl}:${delivery.boardStatus ?? ''}`}
          projectId={projectId} featureId={featureId} lastColumn={delivery.boardStatus} /> : <p>Board: not confirmed</p>}
        {publication?.issueUrl ? <a href={publication.issueUrl} target="_blank" rel="noreferrer">Open issue in GitHub</a> : null}</article>
      <article className="delivery-artifact"><strong>Pull request</strong><p>{publication?.pullRequest ? `PR #${publication.pullRequest.number} · ${publication.pullRequest.merged ? 'Merged' : 'Open at last verification'}`
        : delivery.state === 'Blocked' ? 'Not attempted · implementation blocked'
          : ['PublishPartial', 'PublishUnknown'].includes(delivery.state) ? 'PR not confirmed' : 'Opens after you publish the tested changes'}</p>
        {publication?.pullRequest ? <a href={publication.pullRequest.url} target="_blank" rel="noreferrer">Open PR in GitHub</a> : null}</article>
    </div>
    {publication?.issueUrl ? <FeatureIssue projectId={projectId} featureId={featureId} /> : null}
    {publication?.pullRequest ? <FeaturePull projectId={projectId} featureId={featureId} testedHead={evidence?.run.commit} /> : null}
    {checksPassed ? <p><Badge tone="good">Configured checks passed</Badge> <span className="secondary">Other criteria may need manual verification.</span></p> : null}
    {evidence?.run.output ? <details><summary>Build and test output</summary><pre className="delivery-diff">{evidence.run.output}</pre></details> : null}
    {changes?.map((change, index) => <details className="form-divider" key={index}><summary>{change.split('\n')[0]?.split(' b/').at(-1) ?? 'Changes'}</summary>
      <pre className="delivery-diff" tabIndex={0}>{change.split('\n').map((line, i) => <span key={i} className={line.startsWith('+') ? 'added' : line.startsWith('-') ? 'removed' : undefined}>{line || ' '}</span>)}</pre></details>)}
    <div className="button-row form-divider">
      {delivery.state === 'Interrupted' || canRetry ? <button type="button" className="button button-primary" disabled={resume.isPending}
        onClick={() => resume.mutate()}>{resume.isPending ? 'Starting…' : canRetry ? 'Retry implementation' : 'Resume implementation'}</button> : null}
      {publication?.status === 'BoardPermissionRequired' ? <Link to={`/projects/${projectId}/connections?provider=github`}>Authorize board writing</Link> : null}
      {ready && !pull ? <button type="button" className="button button-primary" disabled={active || review.isPending || merge.isPending} onClick={() => { publish.reset(); setConfirm('publish') }}>
        {delivery.state === 'ReadyToPublish' ? 'Review changes and publish' : 'Retry publishing'}</button> : null}
      {canSyncBoard ? <button type="button" className="button button-secondary" disabled={active || review.isPending || merge.isPending}
        onClick={() => { publish.reset(); setConfirm('board') }}>{delivery.boardStatus === 'Done' ? 'Sync board' : 'Retry board synchronization'}</button> : null}
      {checksPassed && !active && delivery.state !== 'Legacy' && !pull?.merged ? <button type="button" className="button button-secondary" disabled={review.isPending || publish.isPending || merge.isPending} onClick={() => review.mutate()}>
        {review.isPending ? 'Reviewing…' : 'Review with IBM AI'}</button> : null}
      {canMerge ? <button type="button" className="button button-secondary" disabled={active || review.isPending || merge.isPending}
        onClick={() => { merge.reset(); setConfirmMerge(true) }}>Merge into main</button> : null}
    </div>
    {resume.error ? <p className="notice error" role="alert">{resume.error.message}</p> : null}
    {review.error ? <p className="notice error" role="alert">{review.error.message}</p> : null}
    {evidence?.review && evidence.review.head === evidence.run.commit ? <section className="form-divider" aria-label="Prism review">
      <h3>Prism review · <code>{evidence.review.head.slice(0, 12)}</code></h3><p className="record-text">{evidence.review.notes}</p>
    </section> : null}
    {confirm ? <CreateDialog title={confirm === 'board' ? 'Sync the linked issue to Done?' : 'Publish the tested changes?'}
      description={confirm === 'board' ? 'Prism verifies the existing pull request and updates the linked issue on the displayed board.'
        : 'Publish this exact commit, create or reuse the issue and open the PR. After GitHub confirms the PR, Prism moves the issue to Done.'}
      submitLabel={confirm === 'board' ? 'Sync board' : 'Publish changes'} pendingLabel={confirm === 'board' ? 'Syncing…' : 'Publishing…'}
      pending={publish.isPending} error={publish.error} onDismiss={() => setConfirm(null)}
      onSubmit={event => { event.preventDefault(); publish.mutate(confirm) }}>
      {publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
      <p>{delivery.repository} · <code>{evidence?.run.branch}</code></p>
      <p>Base: <code>{delivery.base}</code><br />Head: <code>{evidence?.run.commit}</code></p><p>{delivery.board}</p>
      {confirm === 'publish' ? <><details><summary>Review the tested diff</summary><pre className="delivery-diff" tabIndex={0}>{evidence?.diff}</pre></details>
      <details><summary>Review the GitHub issue content</summary><p><strong>{delivery.proposal.title}</strong></p><p>{delivery.proposal.description}</p>
        <ul className="compact-list">{delivery.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
      </details></> : null}
    </CreateDialog> : null}
    {confirmMerge && pull ? <CreateDialog title={`Merge PR #${pull.number} into main?`}
      description="Confirm that you reviewed this exact change. Prism checks the current head and main and respects GitHub merge requirements."
      submitLabel="Confirm merge" pendingLabel="Merging…" pending={merge.isPending} error={merge.error} onDismiss={() => setConfirmMerge(false)}
      onSubmit={event => { event.preventDefault(); merge.mutate(pull) }}>
      <p>Base: <code>{delivery.base}</code><br />Head: <code>{pull.head}</code></p>
    </CreateDialog> : null}
    {delivery.state === 'NeedsNewPlan' ? <p><Link className="text-link" to={`/projects/${projectId}/features/new`}
      state={{ featureRequest: delivery.request }}>Open a fresh draft from the original request</Link></p> : null}
    <p className="secondary">{delivery.state === 'Legacy' ? 'Plan originally approved' : 'Last recorded'}: {new Date(delivery.updatedAt).toLocaleString()}</p>
  </section>
}
