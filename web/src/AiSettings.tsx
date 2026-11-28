// Spec: 03_UI_UX_SPEC and 12_SECURITY_AND_OPERATIONS. Write-only IBM key settings.
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId, useState } from 'react'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

type Profile = {
  id: 'ica' | 'coding-agents'; client: string | null; modelId: string | null
  keyStored: boolean; canEdit: boolean; unreadable: boolean; testStatus: 'ContractUnverified'
}
const profilesUrl = '/api/v1/ai/profiles'
const profilesKey = ['ibm-ai-profiles'] as const
const agents = [['cline', 'Cline'], ['opencode', 'OpenCode'], ['codex', 'Codex'], ['ica-edge', 'ICA Edge'], ['claude-code', 'Claude Code']]

/** Loads only redacted IBM profile metadata. */
async function requestProfiles(signal: AbortSignal): Promise<Profile[]> {
  const response = await fetch(profilesUrl, { signal, cache: 'no-store' })
  if (!response.ok) throw new Error('IBM profile settings are unavailable.')
  return response.json()
}

/** Shows independent portal profiles without implying that a saved key is a working connection. */
export function AiSettings() {
  const profiles = useQuery({ queryKey: profilesKey, queryFn: ({ signal }) => requestProfiles(signal), refetchOnWindowFocus: false })
  return <>
    <PageIntro eyebrow="Settings / Providers" title="AI" accent="settings" description="Manage the keys for IBM Consulting Advantage and IBM Coding Agents separately." hero />
    <WorkspaceColumns context={<ContextCard title="Local key storage" icon="info">
      <p>Keys are protected by your Windows user account. Prism never displays a saved key. Removing it from Prism does not revoke it in the IBM portal.</p>
      <p>Neither profile uses IBM Cloud IAM. The model test is disabled until the contract for the exact key type and client is verified.</p>
    </ContextCard>}>
      {profiles.isPending ? <p className="panel" role="status">Loading AI profiles…</p> : null}
      {profiles.isError ? <p className="notice error" role="alert">IBM profile settings are unavailable.</p> : null}
      {profiles.data?.map((profile) => <ProfilePanel key={profile.id} profile={profile} />)}
    </WorkspaceColumns>
  </>
}

/** Sends each replacement once and clears the input before any asynchronous work. */
function ProfilePanel({ profile }: { profile: Profile }) {
  const id = useId()
  const cache = useQueryClient()
  const [pending, setPending] = useState(false)
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>()
  const coding = profile.id === 'coding-agents'
  const title = coding ? 'IBM Coding Agents' : 'IBM Consulting Advantage (ICA)'

  /** Updates the redacted cache only and never retains a key in mutation state. */
  async function change(method: 'PUT' | 'DELETE', body?: string) {
    setPending(true)
    setNotice(undefined)
    try {
      const response = await fetch(`${profilesUrl}/${profile.id}${method === 'DELETE' ? '/key' : ''}`, {
        method, body, headers: body ? { 'Content-Type': 'application/json' } : undefined, cache: 'no-store',
      })
      if (!response.ok) {
        const error = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
        const detail = error?.errors ? Object.values(error.errors).flat()[0] : error?.title
        setNotice({ error: true, text: detail || 'The profile could not be updated.' })
        return
      }
      const next = await response.json() as Profile
      await cache.cancelQueries({ queryKey: profilesKey })
      cache.setQueryData<Profile[]>(profilesKey, (values) => values?.map((value) => value.id === next.id ? next : value))
      setNotice({ text: method === 'PUT' ? 'Profile saved locally.' : 'Local key removed.' })
    } catch {
      setNotice({ error: true, text: 'The profile could not be updated.' })
    } finally { setPending(false) }
  }

  /** Empty key input updates metadata without clearing or retrieving the stored key. */
  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending) return
    const fields = new FormData(event.currentTarget)
    const input = event.currentTarget.elements.namedItem('apiKey')
    if (input instanceof HTMLInputElement) input.value = ''
    void change('PUT', JSON.stringify({ client: coding ? fields.get('client') : null, modelId: fields.get('modelId'), apiKey: fields.get('apiKey') || null }))
  }

  return <section className="panel" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="prism" /></span><div>
      <h2 id={`${id}-title`}>{title}</h2>
      <p>{coding ? 'Select the exact client for which the key was issued.' : 'Use the general ICA key, not a Coding Agents key.'}</p>
    </div><Badge tone={profile.unreadable ? 'warning' : 'neutral'}>{profile.unreadable ? 'Storage unreadable' : profile.keyStored ? 'Key stored' : 'No key'}</Badge></div>
    {profile.canEdit ? <form key={`${profile.client ?? ''}/${profile.modelId ?? ''}`} method="post" autoComplete="off" onSubmit={save} aria-label={`${title} settings`}>
      <div className="field-grid">
        {coding ? <div className="form-field"><label htmlFor={`${id}-client`}>Issued for</label>
          <select id={`${id}-client`} name="client" defaultValue={profile.client ?? ''} required disabled={pending}>
            <option value="">Select a client</option>{agents.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select></div> : null}
        <div className="form-field"><label htmlFor={`${id}-model`}>Model ID <span>(optional)</span></label>
          <input id={`${id}-model`} name="modelId" defaultValue={profile.modelId ?? ''} maxLength={160} spellCheck={false} disabled={pending} /></div>
      </div>
      <div className="form-field"><label htmlFor={`${id}-key`}>{profile.keyStored ? 'Replacement API key' : 'API key'}</label>
        <input id={`${id}-key`} name="apiKey" type="password" autoComplete="new-password" autoCapitalize="off" spellCheck={false}
          placeholder={profile.keyStored ? 'Leave blank to keep the current key' : 'Enter key locally'} minLength={16} maxLength={512} disabled={pending} /></div>
      <div className="form-actions ai-actions">
        <button type="submit" className="button button-primary" disabled={pending}>{pending ? 'Updating…' : 'Save profile'}</button>
        <button type="button" className="button button-secondary" disabled={pending || (!profile.keyStored && !profile.unreadable)} onClick={() => void change('DELETE')}>Remove local key</button>
        <button type="button" className="button button-secondary" disabled aria-describedby={`${id}-test`}>Test model</button>
      </div>
    </form> : <p className="notice">Editing requires Windows current-user storage.</p>}
    <p id={`${id}-test`} className="notice">Test unavailable: IBM has not been contacted. The endpoint, authentication and model for this credential are not verified.</p>
    {notice ? <p className={notice.error ? 'notice error' : 'notice'} role={notice.error ? 'alert' : 'status'}>{notice.text}</p> : null}
  </section>
}
