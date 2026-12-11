// Spec: feature-delivery-poc/03. Workspace queries for the feature implementation flow.
import { useIsMutating, useQuery } from '@tanstack/react-query'

export type FeatureProposal = {
  kind: string; title: string; description: string; acceptanceCriteria: string[]; assumptions: string[]
  tasks: { id: string; area: string; title: string; details: string; dependsOn: string[] }[]
}
export type Delivery = {
  state: string; repository: string; base: string; board: string; request: string; proposal: FeatureProposal
  evidence?: { run: { status: string; message: string; branch?: string; commit?: string; output?: string }; diff?: string; review?: { head: string; notes: string } }
  publication?: { status: string; message: string; issueUrl?: string; boardUrl?: string; branchUrl?: string; pullRequest?: { url: string; number: number; head: string; merged: boolean } }
  boardStatus?: string; updatedAt: string; hasDesign: boolean; featureId?: string
}

export const implementationStages = ['Queued', 'Implementing', 'PreparingTask', 'StartingTask', 'WritingCode', 'TestingApi', 'TestingWeb', 'SavingCommit']
export const publicationStages = ['Publishing', 'PushingBranch', 'ConfirmingIssue', 'OpeningPullRequest', 'SyncingBoard']

/** Reports same-origin validation errors without losing the operator's edits. */
export async function featureDeliveryRequest<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error' })
  if (!response.ok) {
    const error = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
    throw new Error((error?.errors ? Object.values(error.errors).flat()[0] : error?.title) ?? 'Prism could not complete the request. Try again.')
  }
  return response.json()
}

export function deliveryPost(body: object): RequestInit {
  return { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
}

/** Gives the wizard its current server-side setup state, without contacting providers. */
export function useFeatureWizard(projectId: string) {
  return useQuery({ queryKey: ['project', projectId, 'feature-wizard'], retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<{ enabled: boolean; reason?: string; blocker?: string }>(`/api/v1/projects/${projectId}/feature-plans/availability`, { signal }) })
}

/** Does not poll when the local work has reached a stable state. */
export function useFeatureDelivery(projectId: string, featureId: string) {
  const path = `/api/v1/projects/${projectId}/features/${featureId}/delivery`
  const publishing = useIsMutating({ mutationKey: ['publish-feature', projectId, featureId] }) > 0
  return useQuery({ queryKey: ['project', projectId, 'features', 'delivery', featureId], retry: false,
    queryFn: async ({ signal }): Promise<Delivery | null> => {
      const response = await fetch(path, { signal, cache: 'no-store' })
      if (response.status === 404) return null
      if (!response.ok) throw new Error('Delivery information could not be loaded.')
      return response.json()
    }, refetchInterval: query => publishing || [...implementationStages, ...publicationStages].includes(query.state.data?.state ?? '') ? 1200 : false })
}
