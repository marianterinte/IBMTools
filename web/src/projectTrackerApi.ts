// Spec: 06_CONNECTORS_AND_SYNC. Active tracker shared by Features and tracker settings.
import { useQuery } from '@tanstack/react-query'

type ActiveTracker = { selectionId: string; version: string; provider: 'GitHubProjects' | 'AzureDevOpsBoards'; sourceUrl: string; boardReadSupported: boolean; autoSync?: boolean }
export type TrackerSettings = { active: ActiveTracker | null }
export const trackerKey = (projectId: string) => ['project', projectId, 'tracker'] as const

/** A grant from New project is usable only by the board it provisioned. */
export function useTrackerGitHubAccess(projectId: string) {
  return useQuery({ queryKey: ['project', projectId, 'tracker', 'github-access'], retry: false, gcTime: 0,
    refetchInterval: 60_000,
    queryFn: async ({ signal }): Promise<{ connected: boolean; canWrite?: boolean }> => {
      const response = await fetch(`/api/v1/projects/${projectId}/tracker/github-access`, { signal, cache: 'no-store' })
      if (!response.ok) throw new Error('Could not check access to the GitHub board.')
      return response.json()
    },
  })
}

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
