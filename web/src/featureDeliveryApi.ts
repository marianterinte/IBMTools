// Spec: feature-delivery-poc/03. Workspace queries for the feature implementation flow.
import { useIsMutating, useQuery } from '@tanstack/react-query'
import { featureRegistryKey } from './featureRegistryApi'

/** Shares the delivery identity between polling and mutation callbacks. */
export const featureDeliveryKey = (projectId: string, featureId: string) => [...featureRegistryKey(projectId), 'delivery', featureId] as const

/** Polling uses this identity while an approved publication request is outstanding. */
export const featurePublishKey = (projectId: string, featureId: string) => ['publish-feature', projectId, featureId] as const

/** All current provider observations for one saved delivery. */
export const deliverySourceKey = (projectId: string, featureId: string) => ['project', projectId, 'delivery-source', featureId] as const

/** Same-origin endpoint for a feature's delivery and its actions. */
export const featureDeliveryPath = (projectId: string, featureId: string) => `/api/v1/projects/${projectId}/features/${featureId}/delivery`

export type FeatureProposal = {
  kind: string; title: string; description: string; acceptanceCriteria: string[]; assumptions: string[]
  tasks: { id: string; area: string; title: string; details: string; dependsOn: string[] }[]
}
export type SpecsChecks = { revision: number; head: string; automaticPassed: boolean; results: { title: string; status: string }[]
  manual?: { actor: string; reviewedAt: string } }
export type Delivery = {
  state: string; repository: string; base: string; board: string; request: string; proposal: FeatureProposal
  evidence?: { run: { status: string; message: string; branch?: string; commit?: string; output?: string; failedStage?: string;
    diagnostic?: { code: string; detail: string; nextStep: string; elapsedMs?: number | null } }; diff?: string; review?: { head: string; notes: string }; specs?: SpecsChecks }
  publication?: { status: string; message: string; issueUrl?: string; boardUrl?: string; branchUrl?: string; pullRequest?: { url: string; number: number; head: string; merged: boolean } }
  boardStatus?: string; updatedAt: string; hasDesign: boolean; featureId?: string; checkProfile?: string; manualBrief?: boolean; hasPenpotFrame?: boolean
  criteriaCoverage?: { status: string; detail: string; commit?: string }[]
  managed?: boolean
  canRequestRevision?: boolean; canReplaceRevision?: boolean; revisionPendingPublication?: boolean; revisionFromHead?: string
}

export const deliveryCheckProfiles: Record<string, string> = { Standard: 'Standard BA and FE checks', CreateDish: 'Create dish checks', DeleteDish: 'Delete dish checks' }

export const implementationStages = ['Queued', 'Implementing', 'PreparingTask', 'StartingTask', 'WritingCode', 'RecoveringEdit', 'FixingChecks', 'CheckingStructure', 'TestingApi', 'TestingWeb', 'SavingCommit', 'CheckingProjectSpecs']
export const publicationStages = ['Publishing', 'PushingBranch', 'ConfirmingIssue', 'OpeningPullRequest', 'SyncingBoard', 'BoardUpdating']

type Pull = { status: string; pull?: { number: number; title: string; state: string; head: string; base: string; currentMain: string | null; observedAt: string; draft: boolean; mergeable: boolean | null } }
const pauseRefresh = ['AccessDenied', 'AccessUnconfirmed', 'SignInRequired', 'RateLimited', 'ContentHidden', 'TargetUnconfirmed']
const mcpBusy = 'Another MCP operation is in progress'

/** Checks only linked records on the current page; slows or pauses polling on provider failures. */
export function useLiveGitHubArtifact<T extends { status: string }>(projectId: string, featureId: string, artifact: 'issue' | 'pull' | 'board', enabled: boolean, interval = 60_000, identity?: number) {
  return useQuery({
    queryKey: [...deliverySourceKey(projectId, featureId), artifact, identity ?? null], enabled, gcTime: 0,
    retry: (attempt, error) => artifact === 'board' && error.message === mcpBusy && attempt < 2,
    retryDelay: attempt => 1500 * (attempt + 1),
    queryFn: ({ signal }) => featureDeliveryRequest<T>(`${featureDeliveryPath(projectId, featureId)}/${artifact}/read`, { method: 'POST', signal }),
    refetchInterval: query => {
      const { data } = query.state
      if (data && pauseRefresh.includes(data.status)) return false
      return query.state.status === 'error' || (data && !['ReadSucceeded', 'NotOnBoard'].includes(data.status)) ? interval * 3 : interval
    },
    refetchOnWindowFocus: query => !pauseRefresh.includes(query.state.data?.status ?? ''),
    refetchOnReconnect: query => !pauseRefresh.includes(query.state.data?.status ?? ''),
  })
}

/** Shares the current PR observation between the status card and the merge controls. */
export function useLivePull(projectId: string, featureId: string, number?: number) {
  return useLiveGitHubArtifact<Pull>(projectId, featureId, 'pull', number !== undefined, 60_000, number)
}

/** Reports same-origin validation errors without losing the operator's edits. */
export class FeatureRequestError extends Error {
  readonly code?: string

  constructor(message: string, code?: string) {
    super(message)
    this.code = code
  }
}

export function featureDeliveryRequest(path: string, options: RequestInit, noContent: true): Promise<void>
export function featureDeliveryRequest<T>(path: string, options?: RequestInit): Promise<T>
export async function featureDeliveryRequest<T>(path: string, options?: RequestInit, noContent = false): Promise<T | void> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error' })
  if (!response.ok) {
    const error = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]>; code?: string } | null
    throw new FeatureRequestError((error?.errors ? Object.values(error.errors).flat()[0] : error?.title) ?? 'Prism could not complete the request. Try again.', error?.code)
  }
  if (noContent && response.status === 204) return
  return response.json()
}

export function deliveryPost(body: object): RequestInit {
  return { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
}

/** Gives the wizard its current server-side setup state, without contacting providers. */
export function useFeatureWizard(projectId: string, enabled = true) {
  return useQuery({ queryKey: ['project', projectId, 'feature-wizard'], retry: false, enabled,
    queryFn: ({ signal }) => featureDeliveryRequest<{ enabled: boolean; reason?: string; blocker?: string; runner?: string;
      runnerDiagnostic?: { message: string; canStartPodman: boolean };
      prerequisites?: { repositoryConfigured: boolean; model: string; runner: string; boardConfigured: boolean } }>(`/api/v1/projects/${projectId}/feature-plans/availability`, { signal }) })
}

/** Does not poll when the local work has reached a stable state. */
export function useFeatureDelivery(projectId: string, featureId: string) {
  const path = featureDeliveryPath(projectId, featureId)
  const publishing = useIsMutating({ mutationKey: featurePublishKey(projectId, featureId) }) > 0
  return useQuery({ queryKey: featureDeliveryKey(projectId, featureId), retry: false,
    queryFn: async ({ signal }): Promise<Delivery | null> => {
      const response = await fetch(path, { signal, cache: 'no-store' })
      if (response.status === 404) return null
      if (!response.ok) throw new Error('Delivery information could not be loaded.')
      return response.json()
    }, refetchInterval: query => publishing || [...implementationStages, ...publicationStages].includes(query.state.data?.state ?? '') ? 1200 : false })
}
