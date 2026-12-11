// Spec: 03_UI_UX_SPEC. Remember navigation, not credentials or project records.
const selectionKey = 'devprism.workspace.project'
const returnKey = 'devprism.workspace.return'
const guid = '[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}'
const projectPattern = new RegExp(`^${guid}$`, 'i')
const routePattern = new RegExp(`^/projects/(${guid})/(?:features(?:/${guid})?|preview|chat|connections|sync)$`, 'i')

/** Restore only a project identifier; the project API must still resolve it. */
export function rememberedProject() {
  try {
    const id = sessionStorage.getItem(selectionKey) ?? localStorage.getItem(selectionKey)
    return id && projectPattern.test(id) ? id : undefined
  } catch { return undefined }
}

/** Store a validated internal return path per tab; never remember an OAuth query or arbitrary URL. */
export function rememberProject(id: string, pathname: string, query: string) {
  if (routePattern.exec(pathname)?.[1]?.toLowerCase() !== id) return
  const current = new URLSearchParams(query)
  try {
    sessionStorage.setItem(selectionKey, id)
    localStorage.setItem(selectionKey, id)
    // OAuth returns and the settings tab can select a project, but must not replace its working view.
    if (current.has('githubAuth') || current.has('mcpAuth') || current.get('settings') === '1') return
    const safe = new URLSearchParams()
    for (const [key, length] of [['view', 10], ['kind', 16], ['after', 80], ['search', 120], ['provider', 12]] as const) {
      const value = current.get(key)
      if (value && value.length <= length) safe.set(key, value)
    }
    sessionStorage.setItem(returnKey, pathname + (safe.size ? `?${safe}` : ''))
  } catch { /* Navigation still works without browser storage. */ }
}

/** The operator can explicitly exit the current project from the selector. */
export function clearRememberedProject() {
  try {
    sessionStorage.setItem(selectionKey, '')
    sessionStorage.removeItem(returnKey)
    localStorage.removeItem(selectionKey)
  } catch { /* Storage access is optional. */ }
}

/** A remembered location is usable only for the active project and a known internal route. */
export function projectReturn(id: string) {
  try {
    const saved = sessionStorage.getItem(returnKey)
    if (saved && routePattern.exec(saved.split('?', 1)[0])?.[1]?.toLowerCase() === id) return saved
  } catch { /* Use the project home. */ }
  return `/projects/${encodeURIComponent(id)}/features`
}
