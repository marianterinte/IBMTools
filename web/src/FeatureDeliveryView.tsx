// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Feature-scoped delivery evidence and publication.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { Badge, CreateDialog, Icon } from './WorkspaceUi'
import { FeatureCodeReview, type TestedChange } from './FeatureCodeReview'
import { FeatureBoardStatus, FeatureIssue, FeaturePull } from './FeatureSourceDetails'
import { FeatureActivity } from './FeatureActivity'
import { FeatureBranchPreview } from './FeatureBranchPreview'
import { MergedFeaturePreview } from './AppPreview'
import { appPreviewKey } from './appPreviewApi'
import { useTrackerSettings } from './projectTrackerApi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { deliveryCheckProfiles, deliveryPost, featureDeliveryRequest, implementationStages, publicationStages, useLivePull, type Delivery } from './featureDeliveryApi'

const status: Record<string, string> = {
  Queued: 'Queued', Implementing: 'Preparing the workspace', PreparingTask: 'Preparing the GitHub task', StartingTask: 'Moving the task to In Progress',
  WritingCode: 'Implementing the change', RecoveringEdit: 'Retrying with a different edit format', FixingChecks: 'Fixing the failed checks', TestingApi: 'Building and testing the API', TestingWeb: 'Building and testing React', SavingCommit: 'Saving the verified commit',
  ReadyToPublish: 'Ready to publish', Publishing: 'Checking the approved changes', PushingBranch: 'Publishing the branch',
  ConfirmingIssue: 'Verifying the GitHub issue', OpeningPullRequest: 'Opening or verifying the PR', SyncingBoard: 'Updating the project board',
  BoardUpdating: 'Updating the project board',
  Published: 'PR published', PublishPartial: 'Publication incomplete', PublishUnknown: 'Publication unconfirmed',
  Blocked: 'Implementation blocked', Interrupted: 'Run interrupted', NeedsNewPlan: 'Needs a fresh plan',
  Legacy: 'Earlier chat delivery',
}
const implementationSteps = ['Prepare', 'Implement', 'API checks', 'React checks', 'Save commit']
const publicationSteps = ['Verify', 'Push branch', 'Confirm issue', 'Open PR']
const implementationStep: Record<string, number> = { WritingCode: 1, RecoveringEdit: 1, FixingChecks: 1, TestingApi: 2, TestingWeb: 3, SavingCommit: 4 }

/** Summarizes the first failing Node test, including for runs saved before stage tracking. */
function summarizeFailure(run: NonNullable<Delivery['evidence']>['run']) {
  const lines = run.output?.split(/\r?\n/) ?? []
  const failureIndex = lines.findIndex(line => /^\s*test at\s+.+:\d+:\d+\s*$/.test(line))
  const frontendTests = failureIndex !== -1 || lines.some(line => /^\s*> node --test\s*$/.test(line))
  const stage = run.failedStage ?? (frontendTests || run.message.startsWith('The React') ? 'TestingWeb'
    : run.message.startsWith('The .NET') ? 'TestingApi' : undefined)
  const label = stage === 'TestingWeb' ? (frontendTests ? 'Frontend tests' : 'React build and checks')
    : stage === 'TestingApi' ? '.NET build and API checks' : stage ? status[stage] : undefined
  if (failureIndex === -1) return { label }

  const location = lines[failureIndex].trim().slice('test at '.length)
  // Node prefixes test names with a reporter glyph that can differ between terminals.
  const test = lines[failureIndex + 1]?.trim().replace(/^[^\p{L}\p{N}]+/u, '').replace(/\s+\([\d.]+ms\)$/, '')
  const details: string[] = []
  for (const line of lines.slice(failureIndex + 2, failureIndex + 22)) {
    if (/^\s*(?:at\s|test at\s)/.test(line)) break
    details.push(line)
  }
  return { label, location, test, excerpt: details.join('\n').trim() }
}

/** Pins the tested diff and GitHub target shown in the merge confirmation. */
function mergeTarget(delivery: Delivery) {
  const pull = delivery.publication?.pullRequest
  const { evidence } = delivery
  if (!pull || pull.merged || !['Published', 'PublishPartial'].includes(delivery.state)
    || evidence?.run.status !== 'Passed' || evidence.run.commit !== pull.head || !evidence.diff) return null
  return { number: pull.number, repository: delivery.repository, base: delivery.base, head: pull.head, diff: evidence.diff }
}

/** Presents the approved behavior without exposing implementation details by default. */
export function FeatureBrief({ delivery }: { delivery: Delivery }) {
  return <>
    <p className="record-text">{delivery.proposal.description}</p>
    {delivery.proposal.acceptanceCriteria.length ? <><h3>Acceptance criteria</h3>
      <ul className="compact-list">{delivery.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul></> : null}
    {!delivery.manualBrief ? <details><summary>Original request and assumptions</summary><p className="record-text">{delivery.request}</p>
      {delivery.proposal.assumptions.length ? <ul>{delivery.proposal.assumptions.map((assumption, index) => <li key={index}>{assumption}</li>)}</ul> : null}</details> : null}
  </>
}

/** Shows the evidence for each criterion without attributing build results to untested behaviors. */
function CriteriaCoverage({ delivery, head }: { delivery: Delivery; head?: string }) {
  return <section className="form-divider" aria-label="Acceptance criteria coverage">
    <h3>Acceptance criteria coverage</h3>
    {delivery.proposal.acceptanceCriteria.length === 0 ? <p>No acceptance criteria were recorded.</p> :
      <ul className="compact-list">{delivery.proposal.acceptanceCriteria.map((criterion, index) => {
        const entry = delivery.criteriaCoverage?.[index]
        const current = entry?.commit == null || entry.commit === head
        const label = current ? entry?.status ?? 'Manual verification required' : 'Not verified for this commit'
        return <li key={index}><strong>{criterion}</strong><br />
          <Badge tone={label === 'Automated check passed' ? 'good' : 'neutral'}>{label}</Badge>{' '}
          {current && entry ? <span>{entry.detail}{entry.commit ? <> · <code title={entry.commit}>{entry.commit.slice(0, 12)}</code></> : null}</span> : null}</li>
      })}</ul>}
  </section>
}

/** Keeps the reviewed diff and exact publication target together on the feature. */
export function FeatureDeliveryView({ projectId, featureId, delivery, canManage }: { projectId: string; featureId: string; delivery: Delivery; canManage: boolean }) {
  const account = useWorkspaceSession()
  const [confirmBoard, setConfirmBoard] = useState<{ column: 'In Review' | 'Done'; url: string }>()
  const [codeReview, setCodeReview] = useState<TestedChange & { mode: 'publish' | 'inspect' }>()
  const [integration, setIntegration] = useState<ReturnType<typeof mergeTarget>>(null)
  const cache = useQueryClient()
  const key = ['project', projectId, 'features', 'delivery', featureId]
  const tracker = useTrackerSettings(projectId)
  const selectedBoard = tracker.data?.active?.provider === 'GitHubProjects' ? tracker.data.active.sourceUrl : undefined
  const boardTarget = delivery.board || selectedBoard
  const { evidence, publication } = delivery
  const resume = useMutation({
    mutationFn: () => featureDeliveryRequest(`/api/v1/projects/${projectId}/features/${featureId}/delivery/resume`,
      deliveryPost({ approved: true, base: delivery.base })),
    onSettled: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
  })
  const review = useMutation({
    mutationFn: () => featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/review`, { method: 'POST' }),
    onSuccess: async result => {
      await cache.cancelQueries({ queryKey: key, exact: true })
      cache.setQueryData(key, result)
      offerReviewedIntegration(result)
    },
  })
  const publish = useMutation({
    mutationKey: ['publish-feature', projectId, featureId],
    mutationFn: ({ mode, base, head, boardColumn, boardUrl }: { mode: 'publish' | 'board'; base: string; head?: string; boardColumn?: string; boardUrl?: string }) => featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/publish`,
      deliveryPost({ approved: true, base, head, syncBoard: mode === 'board', boardColumn, boardUrl })),
    onSuccess: async (result, { mode }) => {
      await cache.cancelQueries({ queryKey: key, exact: true })
      cache.setQueryData(key, result)
      setConfirmBoard(undefined)
      setCodeReview(undefined)
      void refreshGitHub()
      if (mode === 'publish') offerReviewedIntegration(result)
    },
    onMutate: () => { void cache.invalidateQueries({ queryKey: key, exact: true }) },
    onSettled: () => {
      void cache.invalidateQueries({ queryKey: key, exact: true })
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
  })
  const merge = useMutation({
    mutationFn: ({ number, base, head }: NonNullable<ReturnType<typeof mergeTarget>>) =>
      featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/merge`, deliveryPost({ approved: true, base, head, number })),
    onSuccess: async result => {
      await cache.cancelQueries({ queryKey: key, exact: true })
      cache.setQueryData(key, result)
      setIntegration(null)
      void cache.invalidateQueries({ queryKey: appPreviewKey(projectId), exact: true })
      void refreshGitHub()
      void cache.invalidateQueries({ queryKey: ['project', projectId, 'board'] })
    },
    onError: () => { void cache.invalidateQueries({ queryKey: ['project', projectId, 'delivery-source', featureId, 'pull'] }) },
  })
  const reconcile = useMutation({
    mutationFn: () => featureDeliveryRequest<Delivery>(`/api/v1/projects/${projectId}/features/${featureId}/delivery/reconcile`, { method: 'POST' }),
    onSuccess: result => { cache.setQueryData(key, result); void refreshGitHub() },
  })
  function refreshGitHub() {
    return cache.invalidateQueries({ queryKey: ['project', projectId, 'delivery-source', featureId] })
  }
  function openIntegration(target: NonNullable<ReturnType<typeof mergeTarget>>) {
    merge.reset()
    setIntegration(target)
  }

  /** Offers the next step when review and publication have both covered this head. */
  function offerReviewedIntegration(result: Delivery) {
    const target = mergeTarget(result)
    if (target && result.evidence?.review?.head === target.head) openIntegration(target)
  }
  const pull = publication?.pullRequest
  const pullRead = useLivePull(projectId, featureId, pull?.number)
  const remotePull = pullRead.isSuccess && pullRead.data.pull?.number === pull?.number ? pullRead.data.pull : undefined
  const target = mergeTarget(delivery)
  const integrationChanged = integration !== null && (!target || target.number !== integration.number || target.head !== integration.head
    || target.base !== integration.base || target.repository !== integration.repository || target.diff !== integration.diff)
  const merged = remotePull?.state === 'merged' || (!remotePull && pull?.merged === true)
  const mainAdvanced = Boolean(target && remotePull?.state === 'open' && (remotePull.base !== target.base
    || (remotePull.currentMain && remotePull.currentMain !== target.base)))
  const mergeBlocked = !remotePull ? (pullRead.isFetching ? 'Checking the PR in GitHub…' : 'Refresh the PR to verify its current state.')
    : remotePull.state !== 'open' ? 'This PR is no longer open.'
    : remotePull.draft ? 'This PR is still a draft.'
    : remotePull.head !== target?.head ? 'The PR changed in GitHub. The current head needs new checks.'
    : mainAdvanced ? 'Main advanced since this commit was tested. Prepare a fresh plan before merging.'
    : !remotePull.currentMain ? 'Prism could not verify main. Refresh the PR before merging.'
    : remotePull.mergeable === false ? 'GitHub reports that this PR cannot be merged. Check the current PR and resolve any conflicts.' : null
  const ready = ['ReadyToPublish', 'PublishPartial', 'PublishUnknown'].includes(delivery.state) && evidence?.diff && evidence.run.commit
  const checksPassed = evidence?.run.status === 'Passed'
  const failedRun = delivery.state === 'Blocked' ? evidence?.run : undefined
  const failure = failedRun ? summarizeFailure(failedRun) : undefined
  const diagnostic = failedRun?.diagnostic
  const legacyInvalidEdit = failedRun?.message.includes('(InvalidDraft)')
  const canFix = failedRun?.status === 'ChecksFailed'
  const canRetry = delivery.state === 'Blocked' && ['RunnerUnavailable', 'BaseUnavailable', 'RunnerFailed', 'NoImplementation', 'ChecksFailed', 'DiffUnavailable', 'BranchFailed', 'StaleBase', 'Unavailable'].includes(evidence?.run.status ?? '')
  const boardColumn = remotePull?.state === 'merged' ? 'Done' : remotePull?.state === 'open' ? 'In Review' : undefined
  const canSyncBoard = boardTarget && boardColumn && pull && publication?.issueUrl && ['Published', 'PublishPartial', 'PublishUnknown'].includes(delivery.state)
  const implementing = implementationStages.includes(delivery.state)
  const publishing = publicationStages.includes(delivery.state)
  const active = implementing || publishing || publish.isPending
  const publishTitle = publishing ? status[delivery.state] : 'Waiting to publish'
  const boardOnly = delivery.state === 'BoardUpdating' || confirmBoard || (publish.isPending && publish.variables?.mode === 'board')
  const pendingSteps = boardOnly ? ['Verify linked PR', 'Sync board'] : publicationSteps
  const pendingStep = boardOnly ? (delivery.state === 'BoardUpdating' ? 1 : 0) : Math.max(0, publicationStages.indexOf(delivery.state))
  const publishDetail = publishing ? 'Prism is verifying each GitHub step. You can return to this feature later.'
    : 'Prism is waiting for the runner or verifying the reviewed commit. Leave this dialog open to see the result.'
  const tested = evidence?.diff && evidence.run.commit ? { repository: delivery.repository, base: delivery.base, head: evidence.run.commit, diff: evidence.diff } : null
  const codeChanged = codeReview != null && (!tested || tested.repository !== codeReview.repository || tested.base !== codeReview.base
    || tested.head !== codeReview.head || tested.diff !== codeReview.diff)
  const canPublish = Boolean(ready && !pull)
  const deliveryStatus = merged ? 'Merged into main' : remotePull?.state === 'closed' ? 'PR closed without merge'
    : remotePull?.draft ? 'Draft PR' : pull && !remotePull ? 'PR status not verified'
    : remotePull?.state === 'open' ? 'PR open' : status[delivery.state] ?? delivery.state
  const deliveryTone = merged || (!pull && delivery.state === 'ReadyToPublish') || (remotePull?.state === 'open' && !remotePull.draft && delivery.state === 'Published') ? 'good'
    : active || delivery.state === 'Legacy' ? 'neutral' : 'warning'
  return <section className="panel" aria-label="Feature delivery">
    <div className="panel-heading"><div><h2>Delivery</h2><p>{delivery.repository} · main @ <code>{delivery.base.slice(0, 12)}</code></p></div>
      <span role="status"><Badge tone={deliveryTone}>{deliveryStatus}</Badge></span></div>
    {merged ? <MergedFeaturePreview projectId={projectId} canManage={canManage} /> : null}
    {implementing ? <FeatureActivity title={status[delivery.state]} detail="Prism records each stage as it starts. You can leave this page and come back."
      steps={implementationSteps} current={implementationStep[delivery.state] ?? 0} /> : null}
    {publishing || publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
    {failedRun ? <section className="notice error form-divider" aria-label="Implementation failure">
      <h3>{failure?.label ? `Stopped at: ${failure.label}` : 'Implementation stopped'}</h3>
      <p>{failure?.label === 'Frontend tests' && failedRun.message === 'The React build or frontend tests failed.'
        ? 'The API checks and React build passed. A frontend test failed.' : failedRun.message}</p>
      {failure?.test ? <p><strong>Failed test:</strong> {failure.test}</p> : null}
      {failure?.location ? <p><code>{failure.location}</code></p> : null}
      {failure?.excerpt ? <pre className="delivery-diff" tabIndex={0}>{failure.excerpt}</pre> : null}
      {diagnostic || legacyInvalidEdit ? <details className="form-divider">
        <summary>View failure details</summary>
        {diagnostic ? <>
          <p><code>{diagnostic.code}</code>{diagnostic.elapsedMs != null ? ` · ${(diagnostic.elapsedMs / 1000).toFixed(1)} s` : ''}</p>
          <p>{diagnostic.detail}</p>
          <p>{diagnostic.nextStep}</p>
        </> : <p>This earlier run recorded only that IBM returned an edit Prism could not validate. It did not record which validation rule failed. A new attempt can report that detail.</p>}
      </details> : null}
      {!pull ? <p>Prism did not open a pull request for this run.</p> : null}
      {canManage && canFix ? <div className="button-row">
        <button type="button" className="button button-primary" disabled={resume.isPending}
          onClick={() => resume.mutate()}>{resume.isPending ? 'Queuing fix…' : 'Fix and rerun checks'}</button>
        <span>Uses the failed check and approved plan to guide the fix. The same checks run again before publishing is available.</span>
      </div> : null}
      {canFix && resume.error ? <p role="alert">{resume.error.message}</p> : null}
    </section> : evidence && !implementing ? <p>{evidence.run.message}</p> : null}
    {publication ? <p className={['PublishPartial', 'PublishUnknown'].includes(delivery.state) ? 'notice' : undefined}>{publication.message}</p> : null}
    {canManage && canPublish && tested ? <div className="delivery-next">
      <span className="icon-tile"><Icon name="code" /></span><div><span className="eyebrow">Next step</span><h3>Review the tested changes</h3>
        <p>Inspect the diff and check results before opening the pull request.</p></div>
      <button type="button" className="button button-primary" aria-haspopup="dialog" disabled={active || review.isPending || merge.isPending}
        onClick={() => { publish.reset(); setCodeReview({ ...tested, mode: 'publish' }) }}>
        {delivery.state === 'ReadyToPublish' ? 'Review changes and publish' : 'Review and retry publishing'} <Icon name="arrow" />
      </button>
    </div> : canManage && target && !merged ? <div className="delivery-next">
      <span className="icon-tile"><Icon name="branch" /></span><div><span className="eyebrow">Next step</span><h3>Merge the pull request</h3>
        <p>{mergeBlocked ?? 'Review the tested commit and confirm the merge into main.'}</p></div>
      <button type="button" className="button button-primary" aria-haspopup="dialog" disabled={active || review.isPending || merge.isPending || Boolean(mergeBlocked)}
        onClick={() => openIntegration(target)}>Review and merge <Icon name="arrow" /></button>
    </div> : null}
    {canManage && account?.account.canManageWorkstation && pull && tested && !integration ? <FeatureBranchPreview projectId={projectId}
      featureId={featureId} number={pull.number} head={tested.head} canStart={!active && !merged && remotePull?.state === 'open' && remotePull.head === tested.head} /> : null}
    <div className="delivery-artifacts">
      <article className="delivery-artifact"><strong>Code</strong><p>{evidence?.run.branch ? <code>{evidence.run.branch}</code> : 'Branch not created yet'}</p>
        {evidence?.run.commit ? <p>Tested SHA: <code>{evidence.run.commit.slice(0, 12)}</code></p> : null}
        {publication?.branchUrl ? <a href={publication.branchUrl} target="_blank" rel="noreferrer">Open branch in GitHub</a> : null}</article>
      <article className="delivery-artifact"><strong>Issue &amp; board</strong><p>{publication?.issueUrl ? `Issue #${publication.issueUrl.split('/').at(-1)}` : 'Issue not confirmed'}</p>
        {publication?.issueUrl && delivery.board ? <FeatureBoardStatus key={`${publication.issueUrl}:${delivery.boardStatus ?? ''}`}
          projectId={projectId} featureId={featureId} lastColumn={delivery.boardStatus} /> : <p>Board: not confirmed</p>}
        {publication?.issueUrl ? <a href={publication.issueUrl} target="_blank" rel="noreferrer">Open issue in GitHub</a> : null}</article>
      <article className="delivery-artifact"><strong>Pull request</strong><p>{pull ? `PR #${pull.number}${!remotePull && pull.merged ? ' · Last recorded: merged' : ''}`
        : delivery.state === 'Blocked' ? 'Not attempted · implementation blocked'
          : ['PublishPartial', 'PublishUnknown'].includes(delivery.state) ? 'PR not confirmed' : 'Opens after you publish the tested changes'}</p>
        {publication?.pullRequest ? <a href={publication.pullRequest.url} target="_blank" rel="noreferrer">Open PR in GitHub</a> : null}</article>
    </div>
    {publication?.issueUrl ? <FeatureIssue projectId={projectId} featureId={featureId} /> : null}
    {pull ? <FeaturePull read={pullRead} testedHead={evidence?.run.commit} /> : null}
    {checksPassed ? <p><Badge tone="good">Configured checks passed</Badge> <span className="secondary">{delivery.checkProfile ? `${deliveryCheckProfiles[delivery.checkProfile]}. ` : ''}Other criteria may need manual verification.</span></p> : null}
    <CriteriaCoverage delivery={delivery} head={remotePull?.head ?? evidence?.run.commit} />
    {evidence?.run.output ? <details><summary>Build and test output</summary><pre className="delivery-diff" tabIndex={0}>{evidence.run.output}</pre></details> : null}
    {evidence?.diff && !tested ? <details><summary>Recorded diff</summary><pre className="delivery-diff" tabIndex={0}>{evidence.diff}</pre></details> : null}
     <div className="button-row form-divider">
       {canManage && ['PublishUnknown', 'PublishPartial'].includes(delivery.state) && !active
         ? <button type="button" className="button button-secondary" disabled={reconcile.isPending} onClick={() => reconcile.mutate()}>{reconcile.isPending ? 'Checking GitHub…' : 'Verify publication'}</button> : null}
       {tested && (!canManage || !canPublish) ? <button type="button" className="button button-secondary" aria-haspopup="dialog"
        onClick={() => setCodeReview({ ...tested, mode: 'inspect' })}><Icon name="code" /> View tested diff</button> : null}
       {canManage && (delivery.state === 'Interrupted' || (canRetry && !canFix)) ? <button type="button" className="button button-primary" disabled={resume.isPending}
        onClick={() => resume.mutate()}>{resume.isPending ? 'Starting…' : canRetry ? 'Retry implementation' : 'Resume implementation'}</button> : null}
       {canManage && publication?.status === 'BoardPermissionRequired' ? <Link to={`/projects/${projectId}/connections?provider=github`}>Authorize board writing</Link> : null}
       {canManage && canSyncBoard ? <button type="button" className="button button-secondary" disabled={active || review.isPending || merge.isPending}
         onClick={() => { publish.reset(); if (boardTarget && boardColumn) setConfirmBoard({ column: boardColumn, url: boardTarget }) }}>Update board to {boardColumn}</button> : null}
      {canSyncBoard && publication?.boardUrl && delivery.boardStatus !== 'Done'
        ? <a className="text-link" href={publication.boardUrl} target="_blank" rel="noreferrer">Open GitHub project</a> : null}
       {canManage && checksPassed && !active && delivery.state !== 'Legacy' && !merged ? <button type="button" className="button button-secondary" disabled={review.isPending || publish.isPending || merge.isPending} onClick={() => review.mutate()}>
         {review.isPending ? 'Reviewing…' : 'Review with IBM AI'}</button> : null}
    </div>
     {!canFix && resume.error ? <p className="notice error" role="alert">{resume.error.message}</p> : null}
     {reconcile.error ? <p className="notice error" role="alert">{reconcile.error.message}</p> : null}
    {review.error ? <p className="notice error" role="alert">{review.error.message}</p> : null}
    {evidence?.review && evidence.review.head === evidence.run.commit ? <section className="form-divider" aria-label="Prism review">
      <h3>Prism review · <code>{evidence.review.head.slice(0, 12)}</code></h3><p className="record-text">{evidence.review.notes}</p>
    </section> : null}
     {confirmBoard && canManage ? <CreateDialog title={`Move the linked issue to ${confirmBoard.column}?`}
      description="Prism verifies the existing pull request and updates the linked issue on the displayed board."
      submitLabel="Sync issue on board" pendingLabel="Syncing…"
      pending={publish.isPending} error={publish.error} onDismiss={() => setConfirmBoard(undefined)}
      onSubmit={event => { event.preventDefault(); publish.mutate({ mode: 'board', base: delivery.base, head: evidence?.run.commit, boardColumn: confirmBoard.column, boardUrl: confirmBoard.url }) }}>
      {publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
      <p>{delivery.repository} · <code>{evidence?.run.branch}</code></p>
      <p>Base: <code>{delivery.base}</code><br />Head: <code>{evidence?.run.commit}</code></p><p>{confirmBoard.url}</p>
    </CreateDialog> : null}
    {codeReview ? <FeatureCodeReview key="code-review" title="Review tested changes"
      description={codeReview.mode === 'publish' ? 'Check the exact diff before pushing this commit and opening a pull request.' : 'Inspect the patch recorded for the tested commit.'}
      tested={codeReview} branch={!codeChanged ? evidence?.run.branch : undefined} checksPassed={!codeChanged && checksPassed}
      onDismiss={() => setCodeReview(undefined)}
       action={codeReview.mode === 'publish' && canManage ? {
        label: 'Push changes and open PR', pendingLabel: 'Publishing…', pending: publish.isPending, disabled: codeChanged || !canPublish || active,
        note: 'Pushes the tested branch, creates or reuses the issue, and opens the PR. Prism does not update the board or merge at this step.',
        onApprove: () => publish.mutate({ mode: 'publish', base: codeReview.base, head: codeReview.head }),
      } : undefined}
      context={<>
        {delivery.board ? <p className="secondary">Board: {delivery.board}</p> : null}
        <details><summary>{codeReview.mode === 'publish' ? 'GitHub issue content' : 'Feature acceptance criteria'}</summary>
          <p><strong>{delivery.proposal.title}</strong></p><p>{delivery.proposal.description}</p>
          <ul>{delivery.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
        </details>
         {!codeChanged && evidence?.run.output ? <details><summary>Build and test output</summary><pre className="delivery-diff" tabIndex={0}>{evidence.run.output}</pre></details> : null}
        {!codeChanged ? <CriteriaCoverage delivery={delivery} head={codeReview.head} /> : null}
      </>}>
      {publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
      {codeChanged && !publish.isPending ? <p className="notice error" role="alert">The delivery changed. Close this review and open the current tested changes.</p> : null}
      {codeReview.mode === 'publish' && publish.error ? <p className="notice error" role="alert">{publish.error.message}</p> : null}
    </FeatureCodeReview> : null}
    {integration && canManage ? <FeatureCodeReview key="integration" title={`Review PR #${integration.number} before merging`}
      description="Confirm the tested changes before merging directly into main. GitHub’s merge requirements still apply."
      tested={integration} branch={!integrationChanged ? evidence?.run.branch : undefined} checksPassed={!integrationChanged && checksPassed}
      onDismiss={() => setIntegration(null)}
      action={{ label: 'Merge into main', pendingLabel: 'Merging…', pending: merge.isPending, disabled: integrationChanged || Boolean(mergeBlocked),
        note: 'This applies the reviewed commit to main.', onApprove: () => merge.mutate(integration) }}
       context={<>{!integrationChanged ? <CriteriaCoverage delivery={delivery} head={remotePull?.head ?? integration.head} /> : null}
         {evidence?.review?.head === integration.head ? <details><summary>Prism review notes</summary><p className="record-text">{evidence.review.notes}</p></details> : null}</>}>
      {integrationChanged ? <p className="notice error" role="alert">The delivery changed. Close this dialog and review the current pull request.</p> : null}
      {!integrationChanged && mergeBlocked ? <p className="notice" role="status">{mergeBlocked}</p> : null}
       {!integrationChanged && canManage && account?.account.canManageWorkstation ? <FeatureBranchPreview projectId={projectId}
         featureId={featureId} number={integration.number} head={integration.head} canStart={!active && !merge.isPending && remotePull?.state === 'open' && remotePull.head === integration.head} /> : null}
       {merge.error ? <p className="notice error" role="alert">{merge.error.message}</p> : null}
    </FeatureCodeReview> : null}
    {canManage && (delivery.state === 'NeedsNewPlan' || delivery.state === 'Blocked' || delivery.state === 'Interrupted') && !publication?.branchUrl && !pull
      ? <p><Link className="text-link" to={`/projects/${projectId}/features/new?brief=${featureId}`}>Review a fresh plan for this feature</Link></p> : null}
    {mainAdvanced || (delivery.state === 'NeedsNewPlan' && (publication?.branchUrl || pull)) ? <p className="notice">Reconcile the existing branch and pull request before continuing. Prism will not create a replacement feature or PR from this delivery.</p> : null}
    <p className="secondary">{delivery.state === 'Legacy' ? 'Plan originally approved' : 'Last recorded'}: {new Date(delivery.updatedAt).toLocaleString()}</p>
  </section>
}
