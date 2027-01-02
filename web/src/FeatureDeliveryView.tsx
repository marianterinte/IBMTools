// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Feature-scoped delivery evidence and publication.
import { useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useMutation } from '@tanstack/react-query'
import { authorizeDeliveryRepository } from './projectDeliverySetupApi'
import { Badge, BusyStatus, CreateDialog, Icon, Spinner } from './WorkspaceUi'
import { FeatureCodeReview, type TestedChange } from './FeatureCodeReview'
import { FeatureActivity } from './FeatureActivity'
import { FeatureBranchPreview } from './FeatureBranchPreview'
import { FeatureBriefPublication } from './FeatureBriefPublication'
import { MergedFeaturePreview } from './AppPreview'
import { useTrackerSettings } from './projectTrackerApi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { deliveryCheckProfiles, FeatureRequestError, implementationStages, publicationStages, useLivePull, type Delivery } from './featureDeliveryApi'
import { DeliveryArtifacts } from './DeliveryArtifacts'
import { DeliveryBoardReview, type BoardReviewTarget } from './DeliveryBoardReview'
import { DeliveryCriteriaCoverage } from './DeliveryCriteriaCoverage'
import { DeliveryFailure } from './DeliveryFailure'
import { backendChecks, deliveryStatusLabels, frontendChecks, implementationChecks, implementationStep, implementationSteps, mergeTarget, publicationSteps } from './featureDeliveryState'
import { useFeatureDeliveryActions } from './useFeatureDeliveryActions'
import { ProjectSpecsChecks, useProjectSpecs } from './ProjectSpecs'

function repositoryAccessRejected(error: unknown) {
  return error instanceof FeatureRequestError && error.code === 'RepositoryAuthorization'
}

/** Keeps the reviewed diff and exact publication target together on the feature. */
export function FeatureDeliveryView({ projectId, featureId, delivery, canManage }: { projectId: string; featureId: string; delivery: Delivery; canManage: boolean }) {
  const account = useWorkspaceSession()
  const [params] = useSearchParams()
  const authorize = useMutation({ mutationFn: () => authorizeDeliveryRepository(projectId, featureId) })
  const [confirmBoard, setConfirmBoard] = useState<BoardReviewTarget>()
  const [codeReview, setCodeReview] = useState<TestedChange & { mode: 'publish' | 'inspect' }>()
  const [integration, setIntegration] = useState<ReturnType<typeof mergeTarget>>(null)
  const [adjustment, setAdjustment] = useState<{ base: string; head: string; feedback: string }>()
  const [checkingSpecs, setCheckingSpecs] = useState(false)
  const specs = useProjectSpecs(projectId).data?.revisions[0]
  const tracker = useTrackerSettings(projectId)
  const selectedBoard = tracker.data?.active?.provider === 'GitHubProjects' ? tracker.data.active.sourceUrl : undefined
  const boardTarget = delivery.board || selectedBoard
  const { evidence, publication } = delivery
  const { resume, review, adjust, publish, merge, reconcile } = useFeatureDeliveryActions({
    projectId,
    featureId,
    onReviewed: offerReviewedIntegration,
    onPublished: (result, mode) => {
      setConfirmBoard(undefined)
      setCodeReview(undefined)
      if (mode === 'publish') offerReviewedIntegration(result)
    },
    onMerged: () => setIntegration(null),
  })

  /** Starts a new merge confirmation without retaining a previous request error. */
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
  const revisedLocal = Boolean(pull && delivery.revisionPendingPublication && ['ReadyToPublish', 'PublishPartial', 'PublishUnknown'].includes(delivery.state))
  const mainAdvanced = Boolean(remotePull?.state === 'open' && (remotePull.base !== delivery.base
    || (remotePull.currentMain && remotePull.currentMain !== delivery.base)))
  const mergeBlocked = !remotePull ? (pullRead.isFetching ? 'Checking the PR in GitHub…' : 'Refresh the PR to verify its current state.')
    : remotePull.state !== 'open' ? 'This PR is no longer open.'
    : remotePull.draft ? 'This PR is still a draft.'
    : remotePull.head !== target?.head ? 'The PR changed in GitHub. The current head needs new checks.'
    : mainAdvanced ? 'Main advanced since this commit was tested. Prepare a fresh plan before merging.'
    : !remotePull.currentMain ? 'Prism could not verify main. Refresh the PR before merging.'
    : remotePull.mergeable === false ? 'GitHub reports that this PR cannot be merged. Check the current PR and resolve any conflicts.' : null
  const ready = ['ReadyToPublish', 'PublishPartial', 'PublishUnknown'].includes(delivery.state) && evidence?.diff && evidence.run.commit
  const checksPassed = evidence?.run.status === 'Passed'
  const checkedSpecs = evidence?.specs
  const specsPending = Boolean(specs && (checkedSpecs?.revision !== specs.revision || checkedSpecs.head !== evidence?.run.commit
    || !checkedSpecs.automaticPassed || specs.document.rules.some(rule => rule.kind === 'manual') && !checkedSpecs.manual))
  const failedRun = delivery.state === 'Blocked' ? evidence?.run : undefined
  const canFix = failedRun?.status === 'ChecksFailed'
  const canRetry = delivery.state === 'Blocked' && ['RunnerUnavailable', 'BaseUnavailable', 'RunnerFailed', 'NoImplementation', 'ChecksFailed', 'DiffUnavailable', 'BranchFailed', 'StaleBase', 'Unavailable'].includes(evidence?.run.status ?? '')
  const boardColumn = remotePull?.state === 'merged' ? 'Done' : remotePull?.state === 'open' ? 'In Review' : undefined
  const tested = evidence?.diff && evidence.run.commit ? { repository: delivery.repository, base: delivery.base, head: evidence.run.commit, diff: evidence.diff } : null
  const issueUrl = publication?.issueUrl
  const linkedBoard = boardTarget && boardColumn && pull && issueUrl && ['Published', 'PublishPartial', 'PublishUnknown'].includes(delivery.state)
   const boardReviewTarget = !tracker.data?.active?.autoSync && !delivery.revisionPendingPublication && linkedBoard && tested && checksPassed && pull.head === tested.head && remotePull?.head === tested.head
    ? { column: boardColumn, url: boardTarget, repository: tested.repository, base: tested.base, head: tested.head,
      branch: evidence?.run.branch, pullNumber: pull.number, issueUrl } satisfies BoardReviewTarget
    : undefined
  // A board update must use the same issue, PR and tested revision the operator reviewed.
  const boardChanged = Boolean(confirmBoard && (!boardReviewTarget || confirmBoard.column !== boardReviewTarget.column
    || confirmBoard.url !== boardReviewTarget.url || confirmBoard.repository !== boardReviewTarget.repository
    || confirmBoard.base !== boardReviewTarget.base || confirmBoard.head !== boardReviewTarget.head
    || confirmBoard.branch !== boardReviewTarget.branch || confirmBoard.pullNumber !== boardReviewTarget.pullNumber
    || confirmBoard.issueUrl !== boardReviewTarget.issueUrl))
  const implementing = implementationStages.includes(delivery.state)
  const publishing = publicationStages.includes(delivery.state)
  const active = implementing || publishing || publish.isPending || adjust.isPending
  const checks = !implementing && evidence ? implementationChecks(evidence.run) : undefined
  const publishTitle = publishing ? deliveryStatusLabels[delivery.state] : 'Submitting approval'
  const boardOnly = delivery.state === 'BoardUpdating' || confirmBoard || (publish.isPending && publish.variables?.mode === 'board')
  const pendingSteps = boardOnly ? ['Verify linked PR', 'Sync board'] : publicationSteps
  const pendingStep = boardOnly ? (delivery.state === 'BoardUpdating' ? 1 : 0) : Math.max(0, publicationStages.indexOf(delivery.state))
  const publishDetail = publishing ? 'Prism is verifying each GitHub step. You can return to this feature later.'
    : 'Prism is verifying the reviewed target. The external changes are not yet confirmed.'
  const codeChanged = codeReview != null && (!tested || tested.repository !== codeReview.repository || tested.base !== codeReview.base
    || tested.head !== codeReview.head || tested.diff !== codeReview.diff)
  const canPublish = Boolean(ready && (!pull || revisedLocal))
  const previewLocal = canPublish && checksPassed && Boolean(evidence?.run.branch)
  const previewPull = Boolean(pull && !pull.merged && checksPassed && ['Published', 'PublishPartial'].includes(delivery.state)
    && pull.head === tested?.head && remotePull?.state === 'open' && remotePull.head === tested?.head)
  const adjustmentHead = delivery.canRequestRevision ? tested?.head : delivery.canReplaceRevision ? delivery.revisionFromHead : undefined
  const canAdjust = Boolean(adjustmentHead && canManage && account?.account.canManageWorkstation && !merged
    && (!pull || (remotePull?.state === 'open' && remotePull.head === adjustmentHead && !mainAdvanced)))
  const adjustmentChanged = Boolean(adjustment && (!canAdjust || adjustment.base !== delivery.base || adjustment.head !== adjustmentHead))
  const pullNeedsAuthorization = pullRead.data?.status === 'SignInRequired'
  const needsAuthorization = [resume.error, publish.error, merge.error, reconcile.error, adjust.error].some(repositoryAccessRejected)
    || publication?.status === 'RepositoryAuthorization' || pullNeedsAuthorization
  const authResult = params.get('repositoryAuth')
  const authorizationFailed = authResult !== null && authResult !== 'connected'
  const canAuthorize = canManage && account?.account.canManageWorkstation
  const repositoryRecovery = delivery.managed ? <div className="notice">
    <p>Delivery needs access to the private GitHub repository. The GitHub Projects connection does not grant repository access.</p>
    {canAuthorize ? <div className="button-row">
      <button type="button" className="button button-secondary" aria-busy={authorize.isPending} disabled={authorize.isPending || active || merge.isPending}
        onClick={() => authorize.mutate()}>{authorize.isPending ? <><Spinner small /> Opening GitHub authorization…</> : 'Authorize GitHub repository access'}</button>
    </div> : <p>Ask a workstation manager for this project to authorize the repository.</p>}
    {authorize.error ? <p role="alert">{authorize.error.message}</p> : null}
  </div> : null
  const deliveryStatus = merged ? 'Merged into main' : remotePull?.state === 'closed' ? 'PR closed without merge'
    : delivery.revisionPendingPublication && implementing ? 'Reimplementing feature'
    : ready && specsPending ? 'Project Specs checks required'
    : revisedLocal && delivery.state === 'ReadyToPublish' ? 'Revision ready to review'
    : delivery.revisionPendingPublication && delivery.state === 'Blocked' ? 'Adjustment needs attention'
    : remotePull?.draft ? 'Draft PR' : pull && !remotePull ? 'PR status not verified'
    : remotePull?.state === 'open' ? 'PR open' : deliveryStatusLabels[delivery.state] ?? delivery.state
  const deliveryTone = merged || (!pull && delivery.state === 'ReadyToPublish' && !specsPending) || (remotePull?.state === 'open' && !remotePull.draft && delivery.state === 'Published') ? 'good'
    : active || delivery.state === 'Legacy' ? 'neutral' : 'warning'
  return <section className="panel" aria-label="Feature delivery">
    <div className="panel-heading"><div><h2>Delivery</h2><p>{delivery.repository} · main @ <code>{delivery.base.slice(0, 12)}</code></p></div>
      <span role="status"><Badge tone={deliveryTone}>{deliveryStatus}</Badge></span></div>
    {delivery.managed && authResult ? <p role="status">{authResult === 'connected'
      ? 'Repository access confirmed. Reopen the review and confirm the current tested changes to continue.'
      : authResult === 'cancelled' ? 'Repository authorization was cancelled. You can try again.'
        : 'GitHub did not confirm access to the repository. Sign in as the repository owner and try again.'}</p> : null}
    {needsAuthorization || authorizationFailed ? repositoryRecovery : null}
    {merged && delivery.managed ? <div className="delivery-next"><div><h3>View the merged changes</h3>
      <p>Open App preview and restart from main to load the verified merged code.</p></div>
      <Link className="button button-secondary" to={`/projects/${projectId}/preview`}>App preview</Link>
    </div> : merged ? <MergedFeaturePreview projectId={projectId} canManage={canManage} /> : null}
    {implementing ? <FeatureActivity title={deliveryStatusLabels[delivery.state]} detail="Prism records each stage as it starts. You can leave this page and come back."
      steps={delivery.state === 'CheckingProjectSpecs' ? [...implementationSteps, 'Project Specs'] : implementationSteps}
      current={delivery.state === 'CheckingProjectSpecs' ? implementationSteps.length : implementationStep[delivery.state] ?? 0} /> : null}
    {checks && (checks.backend || checks.frontend) ? <div className="delivery-checks" role="group" aria-label="Check results">
      {checks.backend ? <Badge tone={checks.backend === 'Passed' ? 'good' : checks.backend === 'Failed' ? 'warning' : 'neutral'}>{backendChecks}: {checks.backend}</Badge> : null}
      {checks.frontend ? <Badge tone={checks.frontend === 'Passed' ? 'good' : checks.frontend === 'Failed' ? 'warning' : 'neutral'}>{frontendChecks}: {checks.frontend}</Badge> : null}
    </div> : null}
    {resume.isPending ? <BusyStatus>Checking the runner before resuming implementation…</BusyStatus> : null}
    {review.isPending ? <BusyStatus>IBM is reviewing the tested diff…</BusyStatus> : null}
    {publishing || publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
    {failedRun ? <DeliveryFailure run={failedRun} hasPull={Boolean(pull)} canFix={canManage && canFix}
      pending={resume.isPending} error={canFix ? resume.error : null} onRetry={() => resume.mutate(delivery.base)} />
      : evidence && !implementing ? <p>{evidence.run.message}</p> : null}
    {publication ? <p className={['PublishPartial', 'PublishUnknown'].includes(delivery.state) ? 'notice' : undefined}>{publication.message}</p> : null}
    {specs && checksPassed && evidence?.run.commit && !merged ? <ProjectSpecsChecks key={`${specs.revision}:${evidence.run.commit}`}
      projectId={projectId} featureId={featureId} current={specs} checks={checkedSpecs} head={evidence.run.commit}
      canManage={canManage} busy={active || merge.isPending} onBusy={setCheckingSpecs} /> : null}
    {canManage && account?.account.canManageWorkstation && !merged && !integration && (previewLocal || pull || delivery.revisionPendingPublication) ? <FeatureBranchPreview projectId={projectId}
      featureId={featureId} number={revisedLocal ? undefined : pull?.number} branch={evidence?.run.branch} head={tested?.head}
      canStart={!active && (previewLocal || previewPull)} onAuthorize={delivery.managed ? () => authorize.mutate() : undefined} /> : null}
    {canAdjust && adjustmentHead ? <div className="delivery-next"><span className="icon-tile"><Icon name="code" /></span><div>
      <h3>{delivery.canReplaceRevision ? 'Revise the adjustment' : 'Need a change?'}</h3><p>Describe a behavior or UI adjustment. Prism starts from the last tested version and runs the checks again.</p>
    </div><div className="wizard-inline-actions delivery-next-actions"><button type="button" className="button wizard-blue" aria-haspopup="dialog" disabled={active || merge.isPending || review.isPending}
      onClick={() => { adjust.reset(); setAdjustment({ base: delivery.base, head: adjustmentHead, feedback: '' }) }}>{delivery.canReplaceRevision ? 'Change feedback' : 'Request adjustment'}</button></div></div> : null}
     {canManage && ['PublishUnknown', 'PublishPartial'].includes(delivery.state) && !active ? <div className="delivery-next">
       <div><h3>Verify the publication outcome</h3><p>Some changes may already exist in GitHub. Check the original branch, issue and pull request before repeating a write.</p></div>
        <button type="button" className="button button-primary" aria-busy={reconcile.isPending} disabled={reconcile.isPending} onClick={() => reconcile.mutate()}>{reconcile.isPending ? <><Spinner small /> Checking GitHub…</> : 'Verify publication'}</button>
      {canPublish && tested && reconcile.isSuccess && reconcile.data.updatedAt === delivery.updatedAt ?
          <button type="button" className="button button-secondary" onClick={() => { publish.reset(); setCodeReview({ ...tested, mode: 'publish' }) }}>{revisedLocal ? 'Review and retry PR update' : 'Review and retry publishing'}</button> : null}
     </div> : canManage && canPublish && tested ? <div className="delivery-next">
      <span className="icon-tile"><Icon name="code" /></span><div><span className="eyebrow">Next step</span><h3>Review the tested changes</h3>
       <p>{revisedLocal ? `Try the revised commit locally, then review the diff before updating PR #${pull?.number}.` : 'Try the local preview, then review the diff and checks before opening the pull request.'}</p></div>
       <div className="wizard-inline-actions delivery-next-actions"><button type="button" className="button wizard-blue" aria-haspopup="dialog" disabled={active || review.isPending || merge.isPending}
         onClick={() => { publish.reset(); setCodeReview({ ...tested, mode: 'publish' }) }}>
         {revisedLocal ? 'Review changes and update PR' : 'Review changes and publish'} <Icon name="arrow" />
       </button></div>
    </div> : canManage && target && !merged ? <div className="delivery-next">
      <span className="icon-tile"><Icon name="branch" /></span><div><span className="eyebrow">Next step</span><h3>Merge the pull request</h3>
       <p>{mergeBlocked ?? 'You can test the feature locally or request an adjustment before merging.'}</p></div>
       <div className="wizard-inline-actions delivery-next-actions"><button type="button" className="button wizard-blue" aria-haspopup="dialog" disabled={active || review.isPending || merge.isPending || Boolean(mergeBlocked)}
         onClick={() => openIntegration(target)}>Review and merge <Icon name="arrow" /></button></div>
    </div> : null}
    <DeliveryArtifacts projectId={projectId} featureId={featureId} delivery={delivery} pullRead={pullRead} pullVerified={Boolean(remotePull)} />
    {canManage && !active && selectedBoard && (delivery.publication?.issueUrl || delivery.state === 'ReadyToPublish') && !delivery.publication?.boardUrl
      ? <FeatureBriefPublication projectId={projectId} featureId={featureId} delivery={delivery} /> : null}
    {checksPassed ? <p className="secondary">{delivery.checkProfile ? `${deliveryCheckProfiles[delivery.checkProfile]}. ` : ''}Other criteria may need manual verification.</p> : null}
    <DeliveryCriteriaCoverage delivery={delivery} head={remotePull?.head ?? evidence?.run.commit} />
    {evidence?.run.output ? <details><summary>Build and test output</summary><pre className="delivery-diff" tabIndex={0}>{evidence.run.output}</pre></details> : null}
    {evidence?.diff && !tested ? <details><summary>Recorded diff</summary><pre className="delivery-diff" tabIndex={0}>{evidence.diff}</pre></details> : null}
     <div className="button-row form-divider">
       {tested && (!canManage || !canPublish) ? <button type="button" className="button button-secondary" aria-haspopup="dialog"
        onClick={() => setCodeReview({ ...tested, mode: 'inspect' })}><Icon name="code" /> View tested diff</button> : null}
        {canManage && (delivery.state === 'Interrupted' || (canRetry && !canFix)) ? <button type="button" className="button button-primary" aria-busy={resume.isPending} disabled={resume.isPending}
         onClick={() => resume.mutate(delivery.base)}>{resume.isPending ? 'Starting…' : canRetry ? 'Retry implementation' : 'Resume implementation'}</button> : null}
       {canManage && publication?.status === 'BoardPermissionRequired' ? <Link to={`/projects/${projectId}/connections?provider=github`}>Authorize board writing</Link> : null}
       {canManage && boardReviewTarget ? <button type="button" className="button button-secondary" disabled={active || review.isPending || merge.isPending}
         onClick={() => {
           publish.reset()
           setConfirmBoard(boardReviewTarget)
         }}>Update board to {boardReviewTarget.column}</button> : null}
       {linkedBoard && publication?.boardUrl && delivery.boardStatus !== 'Done'
        ? <a className="text-link" href={publication.boardUrl} target="_blank" rel="noreferrer">Open GitHub project</a> : null}
        {canManage && checksPassed && !active && delivery.state !== 'Legacy' && !merged ? <button type="button" className="button button-secondary" aria-busy={review.isPending} disabled={review.isPending || publish.isPending || merge.isPending} onClick={() => review.mutate()}>
         {review.isPending ? 'Reviewing…' : 'Review with IBM AI'}</button> : null}
    </div>
     {!canFix && resume.error ? <p className="notice error" role="alert">{resume.error.message}</p> : null}
     {reconcile.error ? <p className="notice error" role="alert">{reconcile.error.message}</p> : null}
    {review.error ? <p className="notice error" role="alert">{review.error.message}</p> : null}
    {adjustment ? <CreateDialog title="Request an adjustment" description="Describe what should change and what should stay the same. Prism sends the feedback and scoped code context to IBM when you confirm."
      className="feature-adjustment-dialog" submitLabel="Reimplement feature" pendingLabel="Queuing adjustment…" submitIcon="arrow"
      pending={adjust.isPending} error={adjust.error} submitDisabled={adjustmentChanged || !adjustment.feedback.trim()}
      onDismiss={() => setAdjustment(undefined)} onSubmit={event => {
        event.preventDefault()
        if (!adjustmentChanged && adjustment.feedback.trim()) adjust.mutate({ ...adjustment, feedback: adjustment.feedback.trim() },
          { onSuccess: () => setAdjustment(undefined) })
      }}>
      <p className="secondary">Starting point: tested commit <code>{adjustment.head.slice(0, 12)}</code>. Publishing the revised code requires separate approval.</p>
      <div className="form-field"><label htmlFor="delivery-adjustment-feedback">What should change?</label>
        <textarea id="delivery-adjustment-feedback" required maxLength={2200} rows={6} value={adjustment.feedback} disabled={adjust.isPending}
          placeholder="For example: move the contact details into a compact footer and keep the existing navigation."
          onChange={event => setAdjustment({ ...adjustment, feedback: event.target.value })} /></div>
      {adjust.error instanceof FeatureRequestError && adjust.error.code === 'RepositoryAuthorization' ? <p className="secondary">Close this dialog and reconnect GitHub from Delivery.</p> : null}
      {adjustmentChanged && !adjust.isPending ? <p className="notice" role="status">The tested delivery changed. Reopen the adjustment for the current commit.</p> : null}
    </CreateDialog> : null}
    {evidence?.review && evidence.review.head === evidence.run.commit ? <section className="form-divider" aria-label="Prism review">
      <h3>Prism review · <code>{evidence.review.head.slice(0, 12)}</code></h3><p className="record-text">{evidence.review.notes}</p>
    </section> : null}
     {confirmBoard && canManage ? <DeliveryBoardReview target={confirmBoard} changed={boardChanged}
       pending={publish.isPending} authorizing={authorize.isPending} error={publish.error} onDismiss={() => setConfirmBoard(undefined)}
      onApprove={() => publish.mutate({ mode: 'board', base: confirmBoard.base, head: confirmBoard.head,
        boardColumn: confirmBoard.column, boardUrl: confirmBoard.url })}>
       {publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
       {repositoryAccessRejected(publish.error) ? repositoryRecovery : null}
    </DeliveryBoardReview> : null}
    {codeReview ? <FeatureCodeReview key="code-review" title="Review tested changes"
       description={codeReview.mode === 'publish' ? revisedLocal ? 'Check the exact tested diff before updating the existing pull request.' : 'Check the exact diff before pushing this commit and opening a pull request.' : 'Inspect the patch recorded for the tested commit.'}
      tested={codeReview} branch={!codeChanged ? evidence?.run.branch : undefined} checksPassed={!codeChanged && checksPassed}
      onDismiss={() => setCodeReview(undefined)}
       action={codeReview.mode === 'publish' && canManage ? {
         label: revisedLocal ? 'Push update to this PR' : 'Push changes and open PR', pendingLabel: 'Publishing…', pending: publish.isPending,
         disabled: codeChanged || !canPublish || active || authorize.isPending || checkingSpecs || specsPending,
        note: revisedLocal ? 'Pushes the tested revision to the existing PR branch. Merge requires a separate review.' : 'Pushes the tested branch, creates or reuses the issue, and opens the PR. Prism does not update the board or merge at this step.',
        onApprove: () => publish.mutate({ mode: 'publish', base: codeReview.base, head: codeReview.head }),
      } : undefined}
      context={<>
        {delivery.board ? <p className="secondary">Board: {delivery.board}</p> : null}
        <details><summary>{codeReview.mode === 'publish' ? 'GitHub issue content' : 'Feature acceptance criteria'}</summary>
          <p><strong>{delivery.proposal.title}</strong></p><p>{delivery.proposal.description}</p>
          <ul>{delivery.proposal.acceptanceCriteria.map((criterion, index) => <li key={index}>{criterion}</li>)}</ul>
        </details>
         {!codeChanged && evidence?.run.output ? <details><summary>Build and test output</summary><pre className="delivery-diff" tabIndex={0}>{evidence.run.output}</pre></details> : null}
        {!codeChanged ? <DeliveryCriteriaCoverage delivery={delivery} head={codeReview.head} /> : null}
      </>}>
      {publish.isPending ? <FeatureActivity title={publishTitle} detail={publishDetail} steps={pendingSteps} current={pendingStep} /> : null}
      {codeChanged && !publish.isPending ? <p className="notice error" role="alert">The delivery changed. Close this review and open the current tested changes.</p> : null}
       {codeReview.mode === 'publish' && publish.error ? <p className="notice error" role="alert">{publish.error.message}</p> : null}
       {codeReview.mode === 'publish' && repositoryAccessRejected(publish.error) ? repositoryRecovery : null}
       {codeReview.mode === 'publish' && specsPending ? <p className="notice">Return to Delivery to complete Project Specs checks before publishing.</p> : null}
    </FeatureCodeReview> : null}
    {integration && canManage ? <FeatureCodeReview key="integration" title={`Review PR #${integration.number} before merging`}
      description="Confirm the tested changes before merging directly into main. GitHub’s merge requirements still apply."
      tested={integration} branch={!integrationChanged ? evidence?.run.branch : undefined} checksPassed={!integrationChanged && checksPassed}
      onDismiss={() => setIntegration(null)}
       action={{ label: 'Merge into main', pendingLabel: 'Merging…', pending: merge.isPending, disabled: integrationChanged || Boolean(mergeBlocked) || authorize.isPending || checkingSpecs || specsPending,
        note: 'This applies the reviewed commit to main.', onApprove: () => merge.mutate(integration) }}
       context={<>{!integrationChanged ? <DeliveryCriteriaCoverage delivery={delivery} head={remotePull?.head ?? integration.head} /> : null}
         {evidence?.review?.head === integration.head ? <details><summary>Prism review notes</summary><p className="record-text">{evidence.review.notes}</p></details> : null}</>}>
      {integrationChanged ? <p className="notice error" role="alert">The delivery changed. Close this dialog and review the current pull request.</p> : null}
      {!integrationChanged && mergeBlocked ? <p className="notice" role="status">{mergeBlocked}</p> : null}
       {!integrationChanged && canManage && account?.account.canManageWorkstation ? <FeatureBranchPreview projectId={projectId}
           featureId={featureId} number={integration.number} branch={evidence?.run.branch} head={integration.head}
           canStart={!active && !merge.isPending && previewPull} onAuthorize={delivery.managed ? () => authorize.mutate() : undefined} /> : null}
        {merge.isPending ? <BusyStatus>GitHub is checking and merging the reviewed pull request…</BusyStatus> : null}
        {merge.error ? <p className="notice error" role="alert">{merge.error.message}</p> : null}
        {repositoryAccessRejected(merge.error) || pullNeedsAuthorization ? repositoryRecovery : null}
        {specsPending ? <p className="notice">Return to Delivery to complete Project Specs checks before merging.</p> : null}
    </FeatureCodeReview> : null}
    {canManage && (delivery.state === 'NeedsNewPlan' || delivery.state === 'Blocked' || delivery.state === 'Interrupted') && !publication?.branchUrl && !pull
      ? <p><Link className="text-link" to={`/projects/${projectId}/features/new?brief=${featureId}`}>Review a fresh plan for this feature</Link></p> : null}
    {mainAdvanced || (delivery.state === 'NeedsNewPlan' && (publication?.branchUrl || pull)) ? <p className="notice">Reconcile the existing branch and pull request before continuing. Prism will not create a replacement feature or PR from this delivery.</p> : null}
    <p className="secondary">{delivery.state === 'Legacy' ? 'Plan originally approved' : 'Last recorded'}: {new Date(delivery.updatedAt).toLocaleString()}</p>
  </section>
}
