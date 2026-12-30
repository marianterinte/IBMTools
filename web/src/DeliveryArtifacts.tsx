// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Recorded code, issue, board and PR links alongside live status.
import { FeatureBoardStatus, FeatureIssue, FeaturePull } from './FeatureSourceDetails'
import type { Delivery, useLivePull } from './featureDeliveryApi'

/** Renders saved references without passing off unverified provider state as current. */
export function DeliveryArtifacts({ projectId, featureId, delivery, pullRead, pullVerified }: {
  projectId: string; featureId: string; delivery: Delivery; pullVerified: boolean
  pullRead: ReturnType<typeof useLivePull>
}) {
  const { evidence, publication } = delivery
  const pull = publication?.pullRequest
  return <>
    <div className="delivery-artifacts">
      <article className="delivery-artifact"><strong>Code</strong><p>{evidence?.run.branch ? <code>{evidence.run.branch}</code> : 'Branch not created yet'}</p>
        {evidence?.run.commit ? <p>Tested SHA: <code>{evidence.run.commit.slice(0, 12)}</code></p> : null}
        {delivery.revisionPendingPublication && pull ? <p>Last confirmed PR head: <code>{pull.head.slice(0, 12)}</code>.</p> : null}
        {publication?.branchUrl ? <a href={publication.branchUrl} target="_blank" rel="noreferrer">Open branch in GitHub</a> : null}</article>
      <article className="delivery-artifact"><strong>Issue &amp; board</strong><p>{publication?.issueUrl ? `Issue #${publication.issueUrl.split('/').at(-1)}` : 'Issue not confirmed'}</p>
        {publication?.issueUrl && delivery.board ? <FeatureBoardStatus key={`${publication.issueUrl}:${delivery.boardStatus ?? ''}`}
          projectId={projectId} featureId={featureId} lastColumn={delivery.boardStatus} /> : <p>Board: not confirmed</p>}
        {publication?.issueUrl ? <a href={publication.issueUrl} target="_blank" rel="noreferrer">Open issue in GitHub</a> : null}</article>
      <article className="delivery-artifact"><strong>Pull request</strong><p>{pull ? `PR #${pull.number}${!pullVerified && pull.merged ? ' · Last recorded: merged' : ''}`
        : delivery.state === 'Blocked' ? 'Not attempted · implementation blocked'
          : ['PublishPartial', 'PublishUnknown'].includes(delivery.state) ? 'PR not confirmed' : 'Opens after you publish the tested changes'}</p>
        {publication?.pullRequest ? <a href={publication.pullRequest.url} target="_blank" rel="noreferrer">Open PR in GitHub</a> : null}</article>
    </div>
    {publication?.issueUrl ? <FeatureIssue projectId={projectId} featureId={featureId} /> : null}
    {pull ? <FeaturePull read={pullRead} testedHead={evidence?.run.commit} /> : null}
  </>
}
