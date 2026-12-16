// ADR-36. Redacted state for the local Grafana MCP connection.
import { useQuery } from '@tanstack/react-query'
import { featureDeliveryRequest } from './featureDeliveryApi'
import { useWorkspaceSession } from './workspaceSessionContext'

export const grafanaPath = '/api/v1/mcp/grafana'
export const grafanaStatusKey = ['grafana-local-status'] as const
export type GrafanaStatus = { configured: boolean; canEdit: boolean; state: string; checkedAt?: string }

export const grafanaStatuses: Record<string, string> = {
  NotConnected: 'Token required', NotChecked: 'Token saved · check required', Connected: 'Connected to MCP',
  TokenRejected: 'Token rejected or expired', AccessDenied: 'Dashboard access denied', Unavailable: 'Local MCP unavailable',
  TimedOut: 'MCP verification timed out', McpAccessDenied: 'MCP server rejected the connection',
  ToolUnavailable: 'Dashboard search tool unavailable', ReadFailed: 'Grafana dashboard search failed',
  UnverifiedResponse: 'Unexpected MCP response', StorageUnreadable: 'Protected token unreadable',
}

/** Fetches redacted workstation status without contacting Grafana. */
export function useGrafanaStatus() {
  const session = useWorkspaceSession()
  return useQuery({ queryKey: [...grafanaStatusKey, session?.account.id], enabled: session?.account.canManageWorkstation === true,
    retry: false, queryFn: ({ signal }) => featureDeliveryRequest<GrafanaStatus>(`${grafanaPath}/status`, { signal }) })
}

/** Derives the card badge from a completed provider read, rather than the presence of a token. */
export function grafanaCardStatus(status: ReturnType<typeof useGrafanaStatus>) {
  if (status.isError) return { label: 'Status unavailable', tone: 'warning' } as const
  if (status.isPending) return { label: 'Loading…', tone: 'neutral' } as const
  const state = status.data.state
  const tone = state === 'Connected' ? 'good' : state === 'NotConnected' || state === 'NotChecked' ? 'neutral' : 'warning'
  return { label: grafanaStatuses[state] ?? 'MCP not verified', tone } as const
}
