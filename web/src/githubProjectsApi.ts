import { useQuery } from '@tanstack/react-query'
import { providerStatusInterval, providerStatusSignal, useRecentVerification } from './providerVerification'

export const githubApi = '/api/v1/mcp/github'
export const githubStatusKey = ['github-projects-status'] as const
export type GitHubStatus = { configured: boolean; canEdit: boolean; source: 'Local' | 'External' | 'None' | 'Unreadable'; connected: boolean; canWriteProjects?: boolean;
  sessionSaved?: boolean; state?: string; checkedAt?: string }

export const githubAuthMessages: Record<string, string> = {
  connected: 'GitHub returned from sign-in. The current connection status for this PC is shown below.',
  cancelled: 'GitHub authorization was cancelled or denied.',
  expired: 'The GitHub sign-in request expired or did not match this browser. Start again.',
  unverified: 'GitHub returned from sign-in, but the Projects MCP connection could not be verified.',
  failed: 'GitHub sign-in did not complete. Check the OAuth credentials and callback URL.',
  busy: 'Another GitHub operation is running. Try again.',
}

export async function githubRequest<T>(path: string, options?: RequestInit, isKnownFailure?: (body: unknown) => body is T): Promise<T> {
  const response = await fetch(path, { ...options, cache: 'no-store', redirect: 'error', credentials: 'same-origin' })
  if (!response.ok && isKnownFailure && response.headers.get('Content-Type')?.startsWith('application/json')) {
    const body: unknown = await response.json().catch(() => null)
    if (isKnownFailure(body)) return body
  }
  if (response.status === 400) throw new Error('Check the GitHub setup or board link and try again.')
  if (response.status === 404) throw new Error('This project or saved GitHub board no longer exists.')
  if (response.status === 409) throw new Error('GitHub setup is incomplete or another operation is running. Refresh and try again.')
  if (!response.ok) throw new Error('GitHub Projects is temporarily unavailable in DEV PRISM AI.')
  return response.json()
}

export function useGitHubStatus(enabled = true) {
  const status = useQuery({ queryKey: githubStatusKey, enabled,
    queryFn: ({ signal }) => githubRequest<GitHubStatus>(`${githubApi}/status`, { signal: providerStatusSignal(signal, 35_000) }),
    staleTime: 5_000, retry: false, refetchInterval: query => providerStatusInterval(query.state.data?.state) })
  const recent = useRecentVerification(status.data?.checkedAt, status.dataUpdatedAt)
  return { ...status, recent }
}

const verificationLabels: Record<string, string> = {
  NotChecked: 'Checking saved session', VerificationStale: 'Verification pending', SignInRequired: 'Sign-in required',
  AccessDenied: 'MCP access denied', RateLimited: 'Rate limited · will retry', UnsupportedTools: 'Projects tools unavailable',
  ReadTimedOut: 'Verification timed out · will retry', ProtocolError: 'MCP protocol error · will retry',
}

export function githubCardStatus(status: ReturnType<typeof useGitHubStatus>) {
  if (status.isPending) return { label: 'Loading…', tone: 'neutral' } as const
  if (status.isError) return { label: 'Status unavailable', tone: 'warning' } as const
  if (status.data?.connected && status.recent) return { label: 'MCP verified', tone: 'good' } as const
  if (status.data?.connected) return { label: 'Verification pending', tone: 'warning' } as const
  if (status.data?.sessionSaved || status.data?.connected) return { label: verificationLabels[status.data.state ?? ''] ?? 'MCP not verified · will retry', tone: 'warning' } as const
  if (!status.data?.configured) return { label: 'Setup required', tone: 'warning' } as const
  return { label: 'Not connected', tone: 'neutral' } as const
}
