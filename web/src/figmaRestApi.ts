// Spec: 06_CONNECTORS_AND_SYNC and 11_API_AND_EVENTS. Figma REST calls go through Prism’s local API.
import { useQuery } from '@tanstack/react-query'

/** Redacted credential status returned by the backend. */
export type TokenStatus = { configured: boolean; canEdit: boolean; unreadable: boolean; version: string }
export const tokenPath = '/api/v1/figma/rest/token'
export const tokenKey = ['figma-rest-token'] as const

/** Calls the local API; diagnostic text is taken only from Prism problem responses. */
export async function restRequest<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(path, { ...init, cache: 'no-store', redirect: 'error' })
  if (response.status === 404) throw new Error('This project or source is no longer available.')
  if (response.status === 400 || response.status === 409 || response.status === 503) {
    const problem = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
    throw new Error(problem?.errors?.token?.[0] ?? problem?.title ?? 'The Figma REST operation could not be completed.')
  }
  if (!response.ok) throw new Error('The Figma REST operation could not be completed.')
  return response.json() as Promise<T>
}

/** Reads only credential presence. Opening settings never calls Figma. */
export function useFigmaRestToken() {
  return useQuery({ queryKey: tokenKey, retry: false,
    queryFn: ({ signal }) => restRequest<TokenStatus>(tokenPath, { signal }) })
}
