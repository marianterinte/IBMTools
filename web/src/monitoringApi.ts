// ADR-37. Project-scoped monitoring settings shared by Monitoring and Ask Prism.
import { useQuery } from '@tanstack/react-query'
import { featureDeliveryRequest } from './featureDeliveryApi'

type Profile = { configured: boolean; dashboardUrl?: string; previewUrl?: string }

export function useMonitoringProfile(projectId: string) {
  return useQuery({ queryKey: ['project', projectId, 'monitoring'], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<Profile>(`/api/v1/projects/${projectId}/monitoring`, { signal }) })
}
