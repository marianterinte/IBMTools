// Spec: 03_UI_UX_SPEC. Remember navigation, not credentials or project records.
const selectionKey = 'devprism.workspace.project'
const returnKey = 'devprism.workspace.return'
const guid = '[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}'
const projectPattern = new RegExp(`^${guid}$`, 'i')
const routePattern = new RegExp(`^/projects/(${guid})/(?:features(?:/${guid})?|code|preview|chat|delivery|connections|sync)/?$`, 'i')
const wizardPattern = new RegExp(`^/projects/(${guid})/features/(?:new|design)/?$`, 'i')
const featurePattern = new RegExp(`/features/${guid}/?$`, 'i')
export const projectsKey = ['operator-projects'] as const

/** Forget only a deleted project; another tab may have already selected a different one. */
export function forgetProject(id: string) {
  try {
    for (const store of [sessionStorage, localStorage]) {
      if (store.getItem(selectionKey) === id) store.removeItem(selectionKey)
    }
    const path = sessionStorage.getItem(returnKey)?.split('?', 1)[0]
    if (path && routePattern.exec(path)?.[1] === id) sessionStorage.removeItem(returnKey)
    for (const key of Object.keys(sessionStorage)) {
      if ((key.startsWith('devprism.wizard.') || key.startsWith('devprism.penpot.review.')) && key.split('.').includes(id))
        sessionStorage.removeItem(key)
    }
    for (const key of Object.keys(localStorage)) {
      if (key === `devprism.chat.active.${id}` || key.startsWith(`devprism.chat.sources.${id}.`)) localStorage.removeItem(key)
    }
  } catch { /* Navigation still works without browser storage. */ }
}

/** Restore only a project identifier; the project API must still resolve it. */
export function rememberedProject() {
  try {
    const id = sessionStorage.getItem(selectionKey) ?? localStorage.getItem(selectionKey)
    return id && projectPattern.test(id) ? id : undefined
  } catch { return undefined }
}

/** Store a validated internal return path per tab; never remember an OAuth query or arbitrary URL. */
export function rememberProject(id: string, pathname: string, query: string) {
  const workRoute = routePattern.exec(pathname)
  if ((workRoute ?? wizardPattern.exec(pathname))?.[1]?.toLowerCase() !== id.toLowerCase()) return
  const current = new URLSearchParams(query)
  try {
    sessionStorage.setItem(selectionKey, id)
    localStorage.setItem(selectionKey, id)
    // OAuth, project settings and the new-item wizard can select a project without replacing its working view.
    if (!workRoute || current.has('githubAuth') || current.has('mcpAuth') || current.has('repositoryAuth') || current.get('settings') === '1') return
    const safe = new URLSearchParams()
    for (const [key, length] of [['view', 10], ['kind', 16], ['after', 80], ['search', 120], ['provider', 12]] as const) {
      const value = current.get(key)
      if (value && value.length <= length) safe.set(key, value)
    }
    const boardView = current.get('boardView')
    if (boardView === 'list' || boardView === 'github') safe.set('boardView', boardView)
    if (featurePattern.test(pathname) && current.get('tab') === 'delivery') safe.set('tab', 'delivery')
    sessionStorage.setItem(returnKey, pathname + (safe.size ? `?${safe}` : ''))
  } catch { /* Navigation still works without browser storage. */ }
}

/** A remembered location is usable only for the active project and a known internal route. */
export function projectReturn(id: string) {
  try {
    const saved = sessionStorage.getItem(returnKey)
    if (saved && routePattern.exec(saved.split('?', 1)[0])?.[1]?.toLowerCase() === id.toLowerCase()) return saved
  } catch { /* Use the project home. */ }
  return `/projects/${encodeURIComponent(id)}/features`
}
