// ADR-42. Technology choices shared by project creation and Delivery settings.
import { useId } from 'react'

const backends = ['.NET', 'Node.js', 'Python', 'Java', 'Go']
const frontends = ['React', 'Angular', 'Vue', 'Svelte']

export function TechnologyStackFields({ backend, frontend, onBackend, onFrontend, disabled }: {
  backend: string; frontend: string; onBackend: (value: string) => void; onFrontend: (value: string) => void; disabled?: boolean
}) {
  const id = useId()
  return <div className="field-grid">
    <div className="form-field"><label htmlFor={`${id}-backend`}>Backend</label>
      <select id={`${id}-backend`} disabled={disabled} value={backend} onChange={event => onBackend(event.target.value)}>
        <option value="">Not configured</option>{backends.map(value => <option key={value}>{value}</option>)}
      </select></div>
    <div className="form-field"><label htmlFor={`${id}-frontend`}>Frontend</label>
      <select id={`${id}-frontend`} disabled={disabled} value={frontend} onChange={event => onFrontend(event.target.value)}>
        <option value="">Not configured</option>{frontends.map(value => <option key={value}>{value}</option>)}
      </select></div>
  </div>
}
