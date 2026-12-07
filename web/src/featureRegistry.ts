// Spec: 03_UI_UX_SPEC and 09_CHAT_AND_ACTIONS. Shared local registry filters and pages.
export type FeatureKind = 'feature' | 'user-story'
export type RegistryFilter = { search: string; kind?: FeatureKind | null }
export type Feature = { id: string; key: string; name: string; description: string; version: number; kind: FeatureKind }
export type RegistryPage = { items: Feature[]; nextCursor: string | null; truncated: boolean }

/** Defaults older chat snapshots and records to the original feature type. */
export function kindLabel(kind?: FeatureKind | null) {
  return kind === 'user-story' ? 'User Story' : 'Feature'
}

/** A filter contains only bounded text and an explicit registry kind, never a query expression. */
export function registryParams({ search, kind }: RegistryFilter, after?: string | null) {
  const params = new URLSearchParams()
  if (search) params.set('search', search)
  if (kind) params.set('kind', kind)
  if (after) params.set('after', after)
  return params
}
