// Spec: 03_UI_UX_SPEC. A browser-local palette preference shared across the workspace.
import { useId, useRef, useSyncExternalStore } from 'react'

const themes = [
  { id: 'graphite', name: 'Graphite', description: 'Charcoal and blue' },
  { id: 'midnight', name: 'Midnight Blue', description: 'Navy and sky blue' },
  { id: 'dark', name: 'Dark Violet', description: 'Original dark theme' },
  { id: 'light', name: 'Light', description: 'White and blue' },
] as const

type Theme = typeof themes[number]['id']
const storageKey = 'dev-prism-theme'
const changes = new EventTarget()

function initialTheme(): Theme {
  try {
    const stored = localStorage.getItem(storageKey)
    return themes.find(option => option.id === stored)?.id ?? 'dark'
  }
  catch { return 'dark' }
}

let theme = initialTheme()
document.documentElement.dataset.theme = theme

function subscribe(listener: () => void) {
  changes.addEventListener('change', listener)
  return () => changes.removeEventListener('change', listener)
}

function setTheme(next: Theme) {
  theme = next
  document.documentElement.dataset.theme = next
  try { localStorage.setItem(storageKey, next) } catch { /* Theme still applies in this tab. */ }
  changes.dispatchEvent(new Event('change'))
}

export function ThemeToggle() {
  const current = useSyncExternalStore(subscribe, () => theme)
  const pickerId = useId()
  const currentId = useId()
  const picker = useRef<HTMLDivElement>(null)

  return <>
    <button className="theme-trigger" type="button" popoverTarget={pickerId} aria-describedby={currentId}>Change theme</button>
    <span id={currentId} className="visually-hidden" role="status">Current theme: {themes.find(option => option.id === current)?.name}</span>
    <div className="theme-picker" id={pickerId} popover="auto" ref={picker} role="group" aria-label="Theme options">
      {themes.map(option => <button key={option.id} type="button" className="theme-option" aria-pressed={option.id === current}
        onClick={() => { setTheme(option.id); picker.current?.hidePopover() }}>
        <span className="theme-swatch" data-preview-theme={option.id} aria-hidden="true" />
        <span><strong>{option.name}</strong><small>{option.description}</small></span>
        {option.id === current ? <svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2"><path d="m5 12 4 4L19 6" /></svg> : null}
      </button>)}
    </div>
  </>
}
