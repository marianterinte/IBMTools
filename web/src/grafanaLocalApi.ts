// ADR-36. Redacted state for the local Grafana MCP connection.
import { useQuery } from '@tanstack/react-query'
import { featureDeliveryRequest } from './featureDeliveryApi'
import { useWorkspaceSession } from './workspaceSessionContext'
import { providerStatusInterval, providerStatusSignal, useRecentVerification } from './providerVerification'

export const grafanaPath = '/api/v1/mcp/grafana'
export const grafanaStatusKey = ['grafana-local-status'] as const
export type GrafanaStatus = { configured: boolean; canEdit: boolean; state: string; checkedAt?: string }

export const grafanaStatuses: Record<string, string> = {
  NotConnected: 'Token required', NotChecked: 'Checking saved token', Connected: 'Dashboard search verified',
  TokenRejected: 'Token rejected or expired', AccessDenied: 'Dashboard access denied', Unavailable: 'Local MCP unavailable · will retry',
  TimedOut: 'Verification timed out · will retry', McpAccessDenied: 'MCP server rejected the connection',
  VerificationStale: 'Verification pending', RateLimited: 'Rate limited · will retry',
  ToolUnavailable: 'Dashboard search tool unavailable', ReadFailed: 'Grafana dashboard search failed',
  UnverifiedResponse: 'Unexpected MCP response', StorageUnreadable: 'Protected token unreadable',
}

/** Reads the shared verification; the server probes Grafana only when due. */
export function useGrafanaStatus() {
  const session = useWorkspaceSession()
  const status = useQuery({ queryKey: [...grafanaStatusKey, session?.account.id], enabled: session?.account.canManageWorkstation === true,
    staleTime: 5_000, retry: false,
    queryFn: ({ signal }) => featureDeliveryRequest<GrafanaStatus>(`${grafanaPath}/status`, { signal: providerStatusSignal(signal, 15_000) }),
    refetchInterval: query => providerStatusInterval(query.state.data?.state) })
  const recent = useRecentVerification(status.data?.checkedAt, status.dataUpdatedAt)
  return { ...status, recent }
}

/** Derives the card badge from a completed provider read, rather than the presence of a token. */
export function grafanaCardStatus(status: ReturnType<typeof useGrafanaStatus>) {
  if (status.isError) return { label: 'Status unavailable', tone: 'warning' } as const
  if (status.isPending) return { label: 'Loading…', tone: 'neutral' } as const
  const state = status.data.state === 'Connected' && !status.recent ? 'VerificationStale' : status.data.state
  const tone = state === 'Connected' ? 'good' : state === 'NotConnected' || state === 'NotChecked' ? 'neutral' : 'warning'
  return { label: grafanaStatuses[state] ?? 'MCP not verified', tone } as const
}
