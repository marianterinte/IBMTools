import { useQuery } from '@tanstack/react-query'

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
  return useQuery({ queryKey: penpotStatusKey, enabled, queryFn: ({ signal }) => penpotRequest<PenpotStatus>(`${penpotApi}/status`, { signal }), retry: false })
}

export function penpotCardStatus(status: ReturnType<typeof usePenpotStatus>) {
  if (status.isPending) return { label: 'Loading…', tone: 'neutral' } as const
  if (status.isError) return { label: 'Status unavailable', tone: 'warning' } as const
  if (status.data?.connected) return { label: 'Connected', tone: 'good' } as const
  if (status.data?.unreadable) return { label: 'Token storage unavailable', tone: 'warning' } as const
  if (!status.data?.configured) return { label: 'Setup required', tone: 'warning' } as const
  if (status.data.state === 'NotChecked') return { label: 'Token saved', tone: 'neutral' } as const
  if (status.data.state === 'SignInRequired' || status.data.state === 'NotAccessible') return { label: 'Sign in required', tone: 'warning' } as const
  return { label: 'Not connected', tone: 'warning' } as const
}
