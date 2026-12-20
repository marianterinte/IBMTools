// Documentation V3/04-lucru-in-echipa.md — project-scoped member directory for collaboration.
import { useQuery } from '@tanstack/react-query'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Member = { id: string; name: string }

/** Shares project member names with assignment and attribution controls. */
export function useTeamMembers(projectId: string) {
  return useQuery({ queryKey: ['project', projectId, 'team-members'], queryFn: ({ signal }) =>
    featureDeliveryRequest<Member[]>(`/api/v1/projects/${projectId}/team/members`, { signal }) })
}
