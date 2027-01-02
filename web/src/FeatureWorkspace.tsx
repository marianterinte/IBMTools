// Spec: Documentation/dev-prism-ai-specs/03_UI_UX_SPEC.md (local Feature Explorer).
// Decides which feature workspace screen to open from the current route.
import { Link, useSearchParams } from 'react-router'
import { FeatureDetail } from './FeatureDetail'
import { FeatureEntryActions } from './FeatureEntryActions'
import { FeatureListView } from './FeatureListView'
import { ProjectBoard, ProjectTrackerSettings } from './ProjectBoard'
import { OpenPullRequests } from './OpenPullRequests'
import { useTrackerSettings } from './projectTrackerApi'
import { Icon, PageIntro } from './WorkspaceUi'
import { TeamReviewQueue } from './TeamReview'
import { FeatureSuggestions } from './FeatureSuggestions'

/** Opens the project board, tracker settings, local registry, or a feature detail. */
export function FeatureWorkspace({ projectId, featureId, canManage, penpotSpaceUrl, penpotCanvasUrl }: {
  projectId: string; featureId?: string; canManage: boolean; penpotSpaceUrl?: string; penpotCanvasUrl?: string
}) {
  const page = `/projects/${projectId}/features`
  const tracker = useTrackerSettings(projectId)
  const [params] = useSearchParams()
  const view = params.get('view')
  if (featureId) return <FeatureDetail key={`${projectId}:${featureId}`} projectId={projectId} featureId={featureId} page={page} canManage={canManage} prismOnly={tracker.isSuccess && !tracker.data.active} githubBoard={tracker.data?.active?.provider === 'GitHubProjects'} penpotSpaceUrl={penpotSpaceUrl} penpotCanvasUrl={penpotCanvasUrl} />
  if (view === 'review') return <TeamReviewQueue projectId={projectId} page={page} />
  if (view === 'pulls') return <OpenPullRequests key={projectId} projectId={projectId} page={page} />
  if (view === 'suggestions') return <FeatureSuggestions key={projectId} projectId={projectId} page={page} canManage={canManage} />
  if (view === 'tracker' && canManage) return <>
    <PageIntro eyebrow="Project / Features" title="Active tracker" description="Choose the source for this project's board." />
    <Link className="button button-secondary" to={page}><Icon name="back" /> Features</Link>
    <ProjectTrackerSettings key={projectId} projectId={projectId} />
  </>
  if (view !== 'board') return <FeatureListView key={projectId} projectId={projectId} page={page} canManage={canManage} connectedBoard={tracker.data?.active?.boardReadSupported === true} />
  const source = tracker.data?.active
  return <>
    <PageIntro eyebrow="Project / Features" title="Board" description="See work and status from the active tracker. Open a linked feature for its details and decisions in Prism."
      action={<div className="button-row">
           <FeatureEntryActions page={page} />
         <Link className="button button-secondary" to={page}><Icon name="back" /> Features</Link>
          {source?.provider === 'GitHubProjects' ? <Link className="button button-secondary" to={`${page}?view=pulls`}>Open pull requests</Link> : null}
        {canManage ? <Link className="button button-secondary" to={`${page}?view=tracker`}><Icon name="plug" /> Tracker settings</Link> : null}
      </div>} />
    <ProjectBoard key={projectId} projectId={projectId} canManage={canManage} />
  </>
}
