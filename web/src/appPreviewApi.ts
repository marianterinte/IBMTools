// ADR-26. Shares the local preview state between App preview and feature delivery.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { FeatureRequestError } from './featureDeliveryApi'

type PreviewState = 'NotConfigured' | 'PodmanStopped' | 'StartingPodman' | 'Stopped' | 'Starting' | 'Ready' | 'Stopping' | 'Restarting' | 'Unavailable' | 'Failed'
type PreviewStatus = {
  state: PreviewState; message: string; url: string | null; canStart: boolean; canStop: boolean
  canRestartFromMain: boolean; revision?: string | null; refreshFailed: boolean
  source?: 'Starter' | null; canInitialize?: boolean; repositoryAuthorizationRequired?: boolean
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
    const problem = await response.json().catch(() => null) as { title?: string; code?: string } | null
    throw new FeatureRequestError(problem?.title ?? 'Could not check the project preview.', problem?.code)
  }
  return response.json()
}

/** Watches active preview work and verifies the URL before allowing navigation. */
export function useAppPreview(projectId: string, enabled = true) {
  const cache = useQueryClient()
  const path = `/api/v1/projects/${projectId}/app-preview`
  const key = appPreviewKey(projectId)
  const status = useQuery({ queryKey: key, enabled, queryFn: ({ signal }) => previewRequest(path, { signal }),
    retry: false, refetchInterval: query => previewInProgress(query.state.data?.state) ? 1200 : 15000 })
  const change = useMutation({
    mutationFn: (action: 'podman/start' | 'start' | 'stop' | 'restart' | 'initialize') => previewRequest(`${path}/${action}`, { method: 'POST' }),
    onMutate: () => cache.cancelQueries({ queryKey: key, exact: true }),
    onSuccess: (result, action) => {
      cache.setQueryData(key, result)
      if (action === 'initialize') void cache.invalidateQueries({ queryKey: ['project', projectId], exact: true })
    },
  })
  const data = status.isSuccess ? status.data : undefined
  const active = previewInProgress(data?.state) || change.isPending
  const port = data?.source === 'Starter' && data.url ? Number(/^http:\/\/127\.0\.0\.1:([1-9]\d{0,4})\/$/.exec(data.url)?.[1]) : 0
  const safeUrl = data?.source === 'Starter' ? port >= 1024 && port <= 65535 : data?.url === 'http://127.0.0.1:5181/'
  const appUrl = !active && data?.state === 'Ready' && safeUrl ? data.url : null
  return { status, change, data, active, appUrl }
}
