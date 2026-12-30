// Spec: 03_UI_UX_SPEC and 06_CONNECTORS_AND_SYNC. Share redacted provider status between the cards and workspace shortcuts.
import { skipToken, useMutationState, useQuery } from '@tanstack/react-query'
import { useFigmaRestToken } from './figmaRestApi'
import { penpotCardStatus, usePenpotStatus } from './penpotLocalApi'

export type McpProvider = 'AzureDevOpsBoards' | 'Figma'
export type McpProfile = {
  provider: McpProvider; endpoint: string | null; transport: string; enabled: boolean
  scope: 'default' | 'global' | 'project'; ownVersion: string | null; effectiveVersion: string | null
  authorizationConfigured: boolean; status: string; checkedAt: string | null
}
export type DesktopObservation = { status: 'Connected' | 'ToolNotFound' | 'Unavailable'; checkedAt: string }
export const desktopCheckKey = ['figma-desktop-check'] as const

/** Uses the exact profile scope for saved status and explicit connection checks. */
export function profilesPath(projectId?: string) {
  return projectId ? `/api/v1/projects/${encodeURIComponent(projectId)}/mcp/profiles` : '/api/v1/mcp/profiles'
}

/** Calls Prism locally without caching connection responses in the browser. */
export async function mcpRequest<T>(path: string, options?: RequestInit): Promise<T> {
  const result = await fetch(path, { cache: 'no-store', ...options })
  if (result.status === 400) throw new Error('Use the official MCP endpoint for this provider.')
  if (result.status === 409) throw new Error('Settings changed or another MCP operation is running. Refresh and try again.')
  if (result.status === 404) throw new Error('This MCP profile or source could not be found.')
  if (!result.ok) throw new Error('MCP settings are temporarily unavailable.')
  return result.json()
}

/** Reads profile metadata, not a new provider probe. */
export function useMcpProfiles(projectId?: string, enabled = true) {
  return useQuery({ queryKey: ['mcp-profiles', projectId ?? null], enabled, retry: false,
    queryFn: ({ signal }) => mcpRequest<McpProfile[]>(profilesPath(projectId), { signal }) })
}

/** Scope and enablement are part of the observed connection status. */
export function isMcpConnected(profile?: McpProfile) {
  return Boolean(profile?.enabled && profile.status === 'Connected')
}

/** Observes the latest explicit desktop check; never calls the desktop service itself. */
export function useFigmaDesktopCheckState() {
  const observations = useMutationState({ filters: { mutationKey: desktopCheckKey, exact: true },
    select: mutation => ({ status: mutation.state.status, data: mutation.state.data as DesktopObservation | undefined,
      error: mutation.state.error instanceof Error ? mutation.state.error : undefined }) })
  return observations.at(-1)
}

/** Temporary evidence is tied to both the checked project and the current credential revision. */
export function figmaFrameEvidenceKey(projectId?: string, version?: string) {
  return ['figma-frame-verification', projectId ?? null, version ?? null] as const
}

/** Shares verified link IDs in memory. No read is triggered by observing this evidence. */
export function useFigmaFrameEvidence(projectId?: string, version?: string) {
  return useQuery<readonly string[]>({ queryKey: figmaFrameEvidenceKey(projectId, version), queryFn: skipToken })
}

/** Reuses scope-specific read evidence; green does not establish file access or design write permission. */
export function useDesignProviders(projectId?: string, figmaProjectId = projectId) {
  const profiles = useMcpProfiles(projectId)
  const penpot = usePenpotStatus()
  const token = useFigmaRestToken()
  const desktop = useFigmaDesktopCheckState()
  const version = token.isSuccess && token.data.configured && !token.data.unreadable ? token.data.version : undefined
  const frames = useFigmaFrameEvidence(figmaProjectId, version)
  const scoped = profiles.isSuccess ? profiles.data : []
  const figma = version && frames.data?.length ? 'figma-rest'
    : isMcpConnected(scoped.find(profile => profile.provider === 'Figma')) ? 'figma-mcp'
      : desktop?.status === 'success' && desktop.data?.status === 'Connected' ? 'figma-desktop' : undefined
  const penpotStatus = penpotCardStatus(penpot)
  return [
    { id: 'Figma', name: 'Figma', provider: figma ?? 'figma', connected: Boolean(figma), editor: 'https://www.figma.com/files/' },
    { id: 'PenpotLocal', name: 'Penpot', provider: 'penpot', connected: penpotStatus.tone === 'good', configured: penpot.data?.configured === true,
      label: penpotStatus.label, editor: 'http://127.0.0.1:9001/' },
  ] as const
}
