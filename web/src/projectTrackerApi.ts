// Spec: 06_CONNECTORS_AND_SYNC. Active tracker shared by Features and tracker settings.
import { useQuery } from '@tanstack/react-query'

type ActiveTracker = { selectionId: string; version: string; provider: 'GitHubProjects' | 'AzureDevOpsBoards'; sourceUrl: string; boardReadSupported: boolean }
export type TrackerSettings = { active: ActiveTracker | null }
export const trackerKey = (projectId: string) => ['project', projectId, 'tracker'] as const

/** Reads the selected source without inferring a local fallback from a provider error. */
export function useTrackerSettings(projectId: string) {
  return useQuery({ queryKey: trackerKey(projectId), gcTime: 0, retry: false, refetchOnWindowFocus: false,
    queryFn: async ({ signal }): Promise<TrackerSettings> => {
      const response = await fetch(`/api/v1/projects/${projectId}/tracker`, { signal, cache: 'no-store' })
      if (!response.ok) throw new Error('Could not load project tracker settings.')
      return response.json()
    },
  })
}
