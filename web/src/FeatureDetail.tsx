// Spec: 03_UI_UX_SPEC and Documentation V2.0/01-workspace.md. Feature tabs, access state and lifecycle actions.
import { useState } from 'react'
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router'
import { DecisionHighlights } from './DecisionMemory'
import { FeatureLifecycleActions, FeatureLifecycleDialog, FeatureStatus, type LifecycleAction } from './FeatureLifecycle'
import { FeatureOverview } from './FeatureOverview'
import { FeatureDeliveryView } from './FeatureDeliveryView'
import { FeatureDesign } from './FeatureSourceDetails'
import { FeatureVisualDesign } from './FeatureVisualDesign'
import { useFeatureVisual } from './featureVisualApi'
import { implementationStages, publicationStages, useFeatureDelivery } from './featureDeliveryApi'
import { FeatureAccessError, useFeatureRecord } from './featureRegistryApi'
import { kindLabel, type Feature } from './featureRegistry'
import { ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'
import { TeamReview } from './TeamReview'
import { FeatureTrackerSync } from './FeatureTrackerSync'
import { useTrackerSettings } from './projectTrackerApi'

/** Opens a persisted feature and distinguishes missing import support from an empty source. */
export function FeatureDetail({ projectId, featureId, page, prismOnly, githubBoard, canManage, penpotSpaceUrl, penpotCanvasUrl }: {
  projectId: string; featureId: string; page: string; prismOnly: boolean; githubBoard: boolean; canManage: boolean; penpotSpaceUrl?: string; penpotCanvasUrl?: string
}) {
  const feature = useFeatureRecord(projectId, featureId)
  const tracker = useTrackerSettings(projectId)
  const featureData = feature.error instanceof FeatureAccessError ? undefined : feature.data
  const visual = useFeatureVisual(projectId, featureId, Boolean(featureData))
  const navigate = useNavigate()
  const [changing, setChanging] = useState<{ item: Feature; action: LifecycleAction }>()
  const delivery = useFeatureDelivery(projectId, featureId)
  const [params] = useSearchParams()
  const { state } = useLocation()
  const listSearch = typeof state?.featureListSearch === 'string' ? state.featureListSearch : undefined
  const selectedTab = params.get('publicationAuth') ? 'overview' : params.get('tab')
  const isBrief = delivery.data?.state.startsWith('Brief') ?? false
  const awaitingReconciliation = delivery.data?.manualBrief && ['BriefWriteStarted', 'IssueUnconfirmed'].includes(delivery.data.publication?.status ?? '')
  const deliveryTab = selectedTab === 'delivery'
  const designTab = selectedTab === 'design'
  const teamTab = selectedTab === 'team-review'
  const deliveryState = delivery.data?.state ?? ''
  const workOpen = Boolean(featureData && !featureData.archivedAt && !featureData.doneAt)
  const canWork = canManage && workOpen && !feature.isError
  const deliveryBusy = implementationStages.includes(deliveryState) || publicationStages.includes(deliveryState)
  const canImplement = canWork && delivery.isSuccess && (!delivery.data || isBrief && !awaitingReconciliation)
  const failedDelivery = ['Blocked', 'Interrupted', 'NeedsNewPlan'].includes(deliveryState)
  const savedDesign = state?.designSaved === 'penpot' ? 'Feature saved with an editable Penpot frame.'
    : state?.designSaved === 'preview' ? 'Feature and design preview saved in Prism.'
      : state?.designSaved === 'link' ? 'Feature and design link saved in Prism.'
        : state?.designSaved === 'brief' || state?.featureBriefSaved ? 'Feature brief saved in Prism.' : undefined
  const implementPath = `${page}/new?brief=${featureId}`
  const designPath = `${page}/${featureId}?tab=design`
  const savedVisual = visual.query.isError ? undefined : visual.query.data
  const penpotFrame = savedVisual?.implementationPenpotUrl ?? (savedVisual?.frame?.provider === 'PenpotLocal' ? savedVisual.frame.url : undefined)
  const penpotFile = savedVisual?.reference?.provider === 'PenpotLocal' ? savedVisual.reference.url : undefined
  const featuresPath = listSearch !== undefined ? { pathname: page, search: listSearch }
    : delivery.data?.manualBrief && isBrief ? `${page}?view=prism` : page
  return (
    <>
      <PageIntro eyebrow="Project / Features / Detail" title={featureData?.name ?? 'Feature details'} description="Feature brief, linked sources and decisions."
        action={<div className="button-row">
          {featureData && !designTab ? <Link className="button button-secondary" to={designPath} state={state}><Icon name="layers" /> Open design</Link> : null}
           {featureData && !designTab ? <a className="button button-secondary" href={penpotFrame ?? penpotFile ?? penpotCanvasUrl ?? penpotSpaceUrl ?? 'http://127.0.0.1:9001/'} target="_blank" rel="noreferrer">
             {penpotFrame ? 'Open frame in Penpot' : penpotFile ? 'Open linked file in Penpot' : penpotCanvasUrl ? 'Open design file in Penpot' : penpotSpaceUrl ? 'Open project in Penpot' : 'Open Penpot'}</a> : null}
          {featureData ? <Link className="button button-secondary" to={`/projects/${projectId}/chat?feature=${featureId}`}><Icon name="chat" /> Ask about this feature</Link> : null}
          {isBrief && delivery.data?.publication?.issueUrl ? <a className="text-link" href={delivery.data.publication.issueUrl} target="_blank" rel="noreferrer">Open original issue</a> : null}
           {canImplement && !savedDesign ? <Link className="button button-primary" to={implementPath}>Implement feature <Icon name="arrow" /></Link> : null}
           {delivery.data && !isBrief && !deliveryTab ? <Link className={`button ${deliveryState === 'ReadyToPublish' || canWork && failedDelivery ? 'button-primary' : 'button-secondary'}`} to={`${page}/${featureId}?tab=delivery`} state={state}>{deliveryState === 'ReadyToPublish' ? 'Review delivery' : canWork && failedDelivery ? 'Continue implementation' : 'View delivery'}</Link> : null}
          {canManage && deliveryTab ? <Link className="button button-secondary" to={`${page}/new`}><Icon name="plus" /> New feature</Link> : null}
          {canManage && featureData ? <FeatureLifecycleActions item={featureData} busy={deliveryBusy}
            onAction={action => setChanging({ item: featureData, action })} /> : null}
            <Link className="button button-secondary" to={featuresPath}><Icon name="back" /> Features</Link>
        </div>} />
      {featureData && isBrief && savedDesign ? <section className="panel feature-save-receipt" aria-label="Feature saved">
        <h2 role="status">{savedDesign}</h2>
        <p>{state?.designSaved === 'preview' ? 'The preview is saved in Prism. Open Design to regenerate it or create an editable frame in Penpot.'
          : awaitingReconciliation ? 'Review the earlier GitHub publication before implementing.' : 'Open implementation now, or return to the feature list and continue later.'}</p>
        <div className="button-row">
          {canImplement ? <Link className="button button-primary" to={implementPath}>Implement feature <Icon name="arrow" /></Link> : null}
          <Link className="button button-secondary" to={featuresPath}>Back to features</Link>
        </div>
      </section> : null}
      {featureData && state?.savedLocalRecord === true ? <p className="notice feature-save-receipt" role="status">Feature saved in Prism. Add a design, plan implementation or attach a pull request in Review &amp; evidence.</p> : null}
      <WorkspaceColumns inspector context={featureData ? <>
          <ContextCard title="Feature record" icon="layers"><dl className="record-fields"><div><dt>Prism status</dt><dd><FeatureStatus item={featureData} /></dd></div><div><dt>Type</dt><dd>{kindLabel(featureData.kind)}</dd></div><div><dt>Key</dt><dd>{featureData.key}</dd></div><div><dt>Local revision</dt><dd>{featureData.version}</dd></div></dl></ContextCard>
          <DecisionHighlights projectId={projectId} featureId={featureId} />
      </> : undefined}>
        {feature.isPending ? <p className="panel" role="status">Loading feature…</p> : null}
        {feature.isError ? <p className="notice error" role="alert">{feature.error.message}</p> : null}
        {delivery.error ? <p className="notice error" role="alert">{delivery.error.message} <button type="button" className="button button-secondary" aria-busy={delivery.isFetching} disabled={delivery.isFetching} onClick={() => void delivery.refetch()}>Retry loading delivery</button></p> : null}
         {featureData ? <>
           <FeatureTrackerSync key={featureId} projectId={projectId} featureId={featureId} canManage={canManage} archived={!!featureData.archivedAt} />
          {!workOpen ? <p className="notice">{featureData.archivedAt ? 'This item is archived in Prism. Restore it to continue working.' : 'This item is marked done in Prism. Reopen it to continue working.'}</p> : null}
           <nav className="connectivity-tabs" aria-label="Feature views">
             <Link aria-current={!deliveryTab && !designTab && !teamTab ? 'page' : undefined} to={`${page}/${featureId}?tab=overview`} state={state}>Overview</Link>
             <Link aria-current={designTab ? 'page' : undefined} to={designPath} state={state}>Design</Link>
             <Link aria-current={teamTab ? 'page' : undefined} to={`${page}/${featureId}?tab=team-review`} state={state}>Review &amp; evidence</Link>
             <Link aria-current={deliveryTab ? 'page' : undefined} to={`${page}/${featureId}?tab=delivery`} state={state}>Delivery</Link>
          </nav>
           {teamTab ? <TeamReview projectId={projectId} featureId={featureId} closed={!workOpen} canManage={canManage}
              localProposal={delivery.isSuccess && !delivery.data ? featureData : undefined} /> : deliveryTab ? (
                delivery.data && !isBrief ? <FeatureDeliveryView key={featureId} projectId={projectId} featureId={featureId} delivery={delivery.data} canManage={canWork} />
                  : delivery.isPending ? <p className="panel" role="status">Loading delivery…</p>
                  : delivery.isSuccess ? <section className="panel"><h2>No implementation run yet</h2><p>A pull request from your IDE can be reviewed in Prism without a runner.</p>
                    <Link className="text-link" to={`${page}/${featureId}?tab=team-review`} state={state}>Open review &amp; evidence</Link></section> : null
              ) : designTab ? <>
               <FeatureVisualDesign key={featureId} projectId={projectId} featureId={featureId} source={visual} canManage={canWork} hasLegacyDesign={delivery.data?.hasDesign === true} penpotSpaceUrl={penpotSpaceUrl} penpotCanvasUrl={penpotCanvasUrl} />
            {delivery.data?.hasDesign ? <FeatureDesign key={featureId} projectId={projectId} featureId={featureId} canManage={canWork} /> : null}
          </> : <>
             <FeatureOverview projectId={projectId} item={featureData} delivery={delivery.data}
                 canManage={canManage} canWork={canWork} canCreateIssue={prismOnly && delivery.isSuccess} githubBoard={githubBoard && delivery.isSuccess}
                 autoSync={tracker.data?.active?.autoSync === true}
                openPublicationReview={state?.reviewBriefPublication === true}
               awaitingReconciliation={Boolean(awaitingReconciliation)} />
          </>}
        </> : null}
      </WorkspaceColumns>
      {changing ? <FeatureLifecycleDialog projectId={projectId} {...changing} onDismiss={() => setChanging(undefined)}
        onChanged={() => {
          if (changing.action === 'archive') void navigate(`${page}?view=prism`, { replace: true })
          setChanging(undefined)
        }} /> : null}
    </>
  )
}
