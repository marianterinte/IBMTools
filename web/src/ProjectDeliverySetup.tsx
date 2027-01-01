// Spec: ADR-42. Explicit project bootstrap and repository authorization in Prism.
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Link, useLocation } from 'react-router'
import { appPreviewKey, previewInProgress, useAppPreview } from './appPreviewApi'
import { BusyStatus, Spinner } from './WorkspaceUi'
import { FeatureActivity } from './FeatureActivity'
import { authorizeDeliveryRepository, completeDeliverySetup } from './projectDeliverySetupApi'
import type { DeliveryProject } from './ProjectDelivery'

export function ProjectDeliverySetup({ project, canManage }: { project: DeliveryProject; canManage: boolean }) {
  const cache = useQueryClient()
  const location = useLocation()
  const stored = project.deliverySetup
  const { data: preview, appUrl } = useAppPreview(project.id, Boolean(stored))
  const resume = useMutation({ mutationFn: () => completeDeliverySetup(project), onSuccess: async () => {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ['project', project.id], exact: true }),
      cache.invalidateQueries({ queryKey: appPreviewKey(project.id) }),
      cache.invalidateQueries({ queryKey: ['project', project.id, 'feature-wizard'] }),
    ])
  } })
  const authorize = useMutation({ mutationFn: () => authorizeDeliveryRepository(project.id) })
  if (!stored) return null
  const state = resume.data ?? stored
  const published = stored.status === 'CodePublished' || state.status === 'CodePublished'
  const commit = state.commit ?? stored.commit
  const previewReady = Boolean(commit && preview?.state === 'Ready' && preview.revision && appUrl)
  const callback = new URLSearchParams(location.search).get('repositoryAuth')
  return <section className="panel" aria-label="Delivery setup">
    <h2>Delivery setup</h2>
    <dl className="record-fields">
      <div><dt>Private repository</dt><dd>{stored.repository}</dd></div>
      <div><dt>Starter code on main</dt><dd>{commit ? <code>{commit.slice(0, 12)}</code> : 'Not confirmed'}</dd></div>
      <div><dt>App preview</dt><dd>{previewReady ? <>Ready on <code>{preview!.revision!.slice(0, 12)}</code></>
        : previewInProgress(preview?.state) ? <BusyStatus>{preview?.message}</BusyStatus> : 'Not verified'}</dd></div>
    </dl>
    {resume.isPending ? <FeatureActivity title="Resuming delivery setup"
      detail="Prism is verifying the existing repository, preparing the runner and checking the starter in Podman."
      waitingHint="The project and its briefs are already saved. Wait for Prism to confirm the setup result." />
      : state.message ? <p role="status">{state.message}</p> : null}
    {authorize.isPending ? <BusyStatus>Opening GitHub authorization…</BusyStatus> : null}
    {callback && !resume.data ? <p role="status">{callback === 'connected' ? published
      ? 'GitHub authorized. You can return to App preview or Features.' : 'GitHub authorized. Resume setup to continue.'
      : 'GitHub authorization was not confirmed.'}</p> : null}
    {!published && canManage ? <>
      <p>Resume setup to build and test the starter, add the initial application files to this repository’s README-only main, prepare the local runner and start the preview. Existing code is not replaced.</p>
      <div className="button-row">
        <button className="button button-primary" type="button" aria-busy={resume.isPending} disabled={resume.isPending || authorize.isPending} onClick={() => resume.mutate()}>
          {resume.isPending ? <><Spinner small /> Preparing delivery…</> : 'Resume setup'}</button>
        {state.status === 'RepositoryAuthorization' ? <button className="button button-secondary" type="button" aria-busy={authorize.isPending} disabled={authorize.isPending}
          onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
      </div>
    </> : null}
    {published ? <div className="button-row">
      {canManage ? <Link className="button button-primary" to={`/projects/${project.id}/features/new`}>New feature</Link> : null}
      <Link className="button button-secondary" to={`/projects/${project.id}/preview`}>App preview</Link>
      {canManage ? <button className="button button-secondary" type="button" aria-busy={authorize.isPending} disabled={authorize.isPending}
        onClick={() => authorize.mutate()}>Authorize GitHub repository access</button> : null}
      {previewReady && appUrl ? <a className="text-link" href={appUrl} target="_blank" rel="noopener noreferrer">View live</a> : null}
    </div> : null}
    {resume.error || authorize.error ? <p role="alert">{(resume.error ?? authorize.error)?.message}</p> : null}
  </section>
}
