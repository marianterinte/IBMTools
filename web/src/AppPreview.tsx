// Spec: 03_UI_UX_SPEC and ADR-26. The project view reflects the local Podman preview's observed state.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

const labels = {
  NotConfigured: 'Not configured', Stopped: 'Stopped', Starting: 'Starting',
  Ready: 'Ready', Stopping: 'Stopping', Unavailable: 'Unavailable', Failed: 'Start failed',
} as const

type PreviewStatus = { state: keyof typeof labels; message: string; url: string | null; canStart: boolean; canStop: boolean }

/** Reads or requests the fixed project preview without contacting a different browser origin. */
async function previewRequest(path: string, options: RequestInit = {}): Promise<PreviewStatus> {
  const response = await fetch(path, { cache: 'no-store', ...options })
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { title?: string } | null
    throw new Error(problem?.title ?? 'Could not check the project preview.')
  }
  return response.json()
}

/** Starts, stops or opens the actual application from the active project's preview page. */
export function AppPreview({ projectId }: { projectId: string }) {
  const cache = useQueryClient()
  const path = `/api/v1/projects/${projectId}/app-preview`
  const key = ['project', projectId, 'app-preview'] as const
  const status = useQuery({ queryKey: key, queryFn: ({ signal }) => previewRequest(path, { signal }),
    refetchInterval: query => {
      const state = query.state.data?.state
      return state === 'Starting' || state === 'Stopping' ? 1200 : state === 'Ready' ? 15000 : false
    }, refetchOnWindowFocus: true })
  const change = useMutation({
    mutationFn: (action: 'start' | 'stop') => previewRequest(`${path}/${action}`, { method: 'POST' }),
    onMutate: () => cache.cancelQueries({ queryKey: key }),
    onSuccess: result => cache.setQueryData(key, result),
  })
  const data = status.isSuccess ? status.data : undefined
  const active = data?.state === 'Starting' || data?.state === 'Stopping'
  const appUrl = data?.state === 'Ready' && data.url === 'http://127.0.0.1:5181/' ? data.url : null

  return <>
    <PageIntro eyebrow="Project / Runtime" title="App" accent="preview" description="Run the local DishRating application in Podman and open it in a new browser tab." />
    <WorkspaceColumns context={<ContextCard title="Local runtime" icon="info">
      <p>The preview runs on this workstation, using a snapshot of the configured DishRating checkout. Restart it to pick up code changes.</p>
    </ContextCard>}>
      <section className="panel" aria-labelledby="app-preview-title">
        <div className="panel-heading">
          <span className="icon-tile"><Icon name="play" /></span>
          <div><h2 id="app-preview-title">DishRating</h2><p>React frontend and .NET API</p></div>
          <div className="app-preview-status" role="status"><Badge tone={data?.state === 'Ready' ? 'good'
            : data?.state === 'Failed' || data?.state === 'Unavailable' || status.isError ? 'warning' : 'neutral'}>
            {data ? labels[data.state] : status.isError ? 'Status unavailable' : 'Checking…'}
          </Badge></div>
        </div>
        {data ? <p className="secondary">{data.message}</p> : null}
        {status.isError || change.isError ? <p className="notice error" role="alert">{(change.error ?? status.error)?.message}</p> : null}
        <div className="button-row">
          {data?.canStart ? <button type="button" className="button button-primary" disabled={change.isPending} onClick={() => change.mutate('start')}><Icon name="play" /> Start preview</button> : null}
          {appUrl && !change.isPending ? <a className="button button-primary" href={appUrl} target="_blank" rel="noopener noreferrer">Open DishRating <Icon name="arrow" /></a> : null}
          {data?.canStop ? <button type="button" className="button button-secondary" disabled={change.isPending} onClick={() => change.mutate('stop')}>Stop preview</button> : null}
          {!active ? <button type="button" className="button button-secondary" disabled={status.isFetching || change.isPending}
            onClick={() => { change.reset(); void status.refetch() }}><Icon name="refresh" /> Check status</button> : null}
        </div>
      </section>
    </WorkspaceColumns>
  </>
}
