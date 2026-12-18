// Spec: 03_UI_UX_SPEC. Single accessible control for binary preferences.
import type { ReactNode } from 'react'
import './ToggleSwitch.css'

/** A native checkbox supplies keyboard, focus and disabled behavior. */
export function ToggleSwitch({ checked, onChange, disabled, describedBy, children }: {
  checked: boolean; onChange?: (checked: boolean) => void; disabled?: boolean; describedBy?: string; children: ReactNode
}) {
  return <label className="toggle-switch">
    <input type="checkbox" role="switch" checked={checked} disabled={disabled} aria-describedby={describedBy}
      onChange={onChange ? event => onChange(event.target.checked) : undefined} />
    <span className="toggle-switch-track" aria-hidden="true" />
    <span>{children}</span>
  </label>
}
