import { useQuery } from '@tanstack/react-query'
import { providerStatusInterval, providerStatusSignal, useRecentVerification } from './providerVerification'

export const penpotApi = '/api/v1/mcp/penpot'
export const penpotStatusKey = ['penpot-local-status'] as const

export type PenpotStatus = { configured: boolean; canEdit: boolean; unreadable: boolean; connected: boolean; state: string; checkedAt: string | null; version: string }

export async function penpotRequest<T>(path: string, options?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error', credentials: 'same-origin' })
  if (!response.ok) {
    const problem = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
    throw new Error((problem?.errors ? Object.values(problem.errors).flat()[0] : problem?.title) ?? 'Operația Penpot nu a reușit.')
  }
  return response.json()
}

export function usePenpotStatus(enabled = true) {
  const status = useQuery({ queryKey: penpotStatusKey, enabled,
    queryFn: ({ signal }) => penpotRequest<PenpotStatus>(`${penpotApi}/status`, { signal: providerStatusSignal(signal, 15_000) }),
    staleTime: 5_000, retry: false, refetchInterval: query => providerStatusInterval(query.state.data?.state) })
  const recent = useRecentVerification(status.data?.checkedAt, status.dataUpdatedAt)
  return { ...status, recent }
}

export function penpotCardStatus(status: ReturnType<typeof usePenpotStatus>) {
  if (status.isPending) return { label: 'Loading…', tone: 'neutral' } as const
  if (status.isError) return { label: 'Status unavailable', tone: 'warning' } as const
  if (status.data?.connected && status.recent) return { label: 'Account API verified', tone: 'good' } as const
  if (status.data?.unreadable) return { label: 'Token storage unavailable', tone: 'warning' } as const
  if (!status.data?.configured) return { label: 'Setup required', tone: 'warning' } as const
  if (status.data.state === 'NotChecked') return { label: 'Checking saved token', tone: 'neutral' } as const
  if (status.data.state === 'SignInRequired') return { label: 'Token invalid or expired', tone: 'warning' } as const
  if (status.data.state === 'NotAccessible') return { label: 'Account access denied', tone: 'warning' } as const
  if (status.data.state === 'RateLimited') return { label: 'Rate limited · will retry', tone: 'warning' } as const
  if (status.data.state === 'VerificationStale' || status.data.connected) return { label: 'Verification pending', tone: 'warning' } as const
  return { label: 'API not verified · will retry', tone: 'warning' } as const
}
