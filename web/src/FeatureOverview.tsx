// Spec: 03_UI_UX_SPEC. Saved specification, publication status and feature collaboration.
import { DecisionMemory } from './DecisionMemory'
import { FeatureBoardLinks } from './FeatureBoardLinks'
import { FeatureBrief } from './FeatureBrief'
import { FeatureBriefPublication } from './FeatureBriefPublication'
import { FeatureCollaboration } from './FeatureCollaboration'
import { FeatureIssue } from './FeatureSourceDetails'
import { IssueDelivery } from './IssueDelivery'
import type { Delivery } from './featureDeliveryApi'
import type { Feature } from './featureRegistry'
import { Badge, Icon } from './WorkspaceUi'
import { TeamFeatureSummary } from './TeamReview'

/** Presents the saved feature and keeps unresolved publication visible before implementation. */
export function FeatureOverview({ projectId, item, delivery, canManage, canWork, canCreateIssue, justSaved, openPublicationReview, awaitingReconciliation }: {
  projectId: string; item: Feature; delivery?: Delivery | null
  canManage: boolean; canWork: boolean; canCreateIssue: boolean
  justSaved: boolean; openPublicationReview: boolean; awaitingReconciliation: boolean
}) {
  const featureId = item.id
  const isBrief = delivery?.state.startsWith('Brief') ?? false
  return <>
    <section className="panel" aria-labelledby="feature-overview-title">
      <div className="panel-heading"><span className="icon-tile"><Icon name="layers" /></span><div><h2 id="feature-overview-title">{isBrief ? 'Feature brief' : 'Feature overview'}</h2><p>Stored in this workspace.</p></div><Badge tone="accent">{isBrief ? 'Saved brief' : 'Local record'}</Badge></div>
      {isBrief && justSaved ? <p className="notice" role="status">Brief saved in Prism. No implementation was started.</p> : null}
      {delivery ? <FeatureBrief delivery={delivery} /> : <>
        <p className="record-text">{item.description || 'No description has been recorded.'}</p>
        {canWork && canCreateIssue ? <IssueDelivery key={featureId} item={item} projectId={projectId} /> : null}
      </>}
      {canWork && isBrief && delivery?.manualBrief ? <FeatureBriefPublication projectId={projectId} featureId={featureId} delivery={delivery}
        openReview={openPublicationReview} /> : null}
      {awaitingReconciliation ? <p className="notice">Reconcile the earlier GitHub attempt before preparing implementation.</p> : null}
      {isBrief && delivery?.publication?.issueUrl ? <FeatureIssue projectId={projectId} featureId={featureId} /> : null}
      {delivery?.state === 'BriefPending' && !delivery.manualBrief ? <p className="notice">{delivery.publication?.message ?? 'The earlier issue publication was not confirmed.'} Open the wizard to continue with this feature; publication will verify the existing issue separately.</p> : null}
    </section>
    <TeamFeatureSummary projectId={projectId} featureId={featureId} />
    <FeatureBoardLinks projectId={projectId} featureId={featureId} canManage={canManage} />
    <DecisionMemory projectId={projectId} featureId={featureId} canManage={canManage} />
    <FeatureCollaboration projectId={projectId} featureId={featureId} />
  </>
}
