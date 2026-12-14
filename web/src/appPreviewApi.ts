// ADR-26. Shares the local preview state between App preview and feature delivery.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'

type PreviewState = 'NotConfigured' | 'PodmanStopped' | 'StartingPodman' | 'Stopped' | 'Starting' | 'Ready' | 'Stopping' | 'Restarting' | 'Unavailable' | 'Failed'
type PreviewStatus = {
  state: PreviewState; message: string; url: string | null; canStart: boolean; canStop: boolean
  canRestartFromMain: boolean; revision?: string | null; refreshFailed: boolean
}

export const appPreviewKey = (projectId: string) => ['project', projectId, 'app-preview'] as const

/** Reports whether the preview is building or changing containers. */
export function previewInProgress(state?: PreviewState) {
  return state === 'StartingPodman' || state === 'Starting' || state === 'Stopping' || state === 'Restarting'
}

/** Reads or changes the preview via the scoped, same-origin Prism API. */
async function previewRequest(path: string, options?: RequestInit): Promise<PreviewStatus> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error' })
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { title?: string } | null
    throw new Error(problem?.title ?? 'Could not check the project preview.')
  }
  return response.json()
}

/** Watches active preview work and verifies the URL before allowing navigation. */
export function useAppPreview(projectId: string) {
  const cache = useQueryClient()
  const path = `/api/v1/projects/${projectId}/app-preview`
  const key = appPreviewKey(projectId)
  const status = useQuery({ queryKey: key, queryFn: ({ signal }) => previewRequest(path, { signal }),
    retry: false, refetchInterval: query => previewInProgress(query.state.data?.state) ? 1200 : 15000 })
  const change = useMutation({
    mutationFn: (action: 'podman/start' | 'start' | 'stop' | 'restart') => previewRequest(`${path}/${action}`, { method: 'POST' }),
    onMutate: () => cache.cancelQueries({ queryKey: key, exact: true }),
    onSuccess: result => { cache.setQueryData(key, result) },
  })
  const data = status.isSuccess ? status.data : undefined
  const active = previewInProgress(data?.state) || change.isPending
  const appUrl = !active && data?.state === 'Ready' && data.url === 'http://127.0.0.1:5181/' ? data.url : null
  return { status, change, data, active, appUrl }
}
