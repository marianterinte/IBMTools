// Spec: 03_UI_UX_SPEC. Reads and caches the project-scoped Prism registry.
import { useQuery } from '@tanstack/react-query'
import { registryParams, type Feature, type RegistryFilter, type RegistryPage } from './featureRegistry'

export class FeatureAccessError extends Error {}

/** Shares the registry prefix across reads and lifecycle mutations. */
export const featureRegistryKey = (projectId: string) => ['project', projectId, 'features'] as const

/** Identifies one filtered page; chat and the registry read the same records. */
export const featureListKey = (projectId: string, filter: RegistryFilter, after: string | null) =>
  [...featureRegistryKey(projectId), 'list', filter.search, filter.kind ?? null, after, filter.status ?? null, filter.mine === true] as const

/** Identifies the saved record separately from its filtered list and delivery. */
export const featureRecordKey = (projectId: string, featureId: string) => [...featureRegistryKey(projectId), 'detail', featureId] as const

/** Distinguishes a missing feature or invalid filter from an unavailable registry. */
async function requestFeature<T>(path: string, signal: AbortSignal): Promise<T> {
  const response = await fetch(path, { cache: 'no-store', signal })
  if ([401, 403, 404].includes(response.status)) throw new FeatureAccessError('Feature data is not available to this session.')
  if (response.status === 400) throw new Error('Enter a search term of at most 120 characters.')
  if (!response.ok) throw new Error('Local feature data is unavailable.')
  return response.json()
}

/** Fetches one registry page using the filters selected in the URL. */
export function useFeatureList(projectId: string, filter: RegistryFilter, after: string | null) {
  return useQuery({
    queryKey: featureListKey(projectId, filter, after),
    queryFn: ({ signal }) => requestFeature<RegistryPage>(`/api/v1/projects/${projectId}/features?${registryParams(filter, after)}`, signal),
  })
}

/** Fetches the local record independently of any delivery or provider. */
export function useFeatureRecord(projectId: string, featureId: string) {
  return useQuery({
    queryKey: featureRecordKey(projectId, featureId),
    queryFn: ({ signal }) => requestFeature<Feature>(`/api/v1/projects/${projectId}/features/${encodeURIComponent(featureId)}`, signal),
  })
}
