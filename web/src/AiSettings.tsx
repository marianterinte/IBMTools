// Spec: 03_UI_UX_SPEC and 12_SECURITY_AND_OPERATIONS. Write-only IBM key settings.
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId, useState } from 'react'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'

type Profile = {
  id: 'ica' | 'coding-agents'; client: string | null; modelId: string | null
  keyStored: boolean; canEdit: boolean; unreadable: boolean
  testStatus: 'ContractUnverified' | 'StorageUnreadable' | 'KeyRequired' | 'ModelRequired' | 'Ready'
}
type TestResult = { status: string; elapsedMs: number; inputTokens: number | null; outputTokens: number | null }

const readinessMessages = {
  ContractUnverified: 'Test unavailable: the IBM inference contract for this registration is not verified.',
  StorageUnreadable: 'Replace or remove the unreadable local key before testing.',
  KeyRequired: 'Save the OpenCode API key before testing.',
  ModelRequired: 'Save the exact Model ID approved for this OpenCode registration before testing.',
  Ready: 'Tests the saved OpenCode profile with a fixed synthetic prompt. No project data is sent. Run only if your organization allows direct API calls.',
} as const
const testMessages: Record<string, string> = {
  Succeeded: 'IBM responded with the exact synthetic marker.',
  MarkerMismatch: 'IBM returned text, but it did not match the test prompt. The direct text call worked.',
  AuthenticationRejected: 'IBM rejected authentication. Check the OpenCode key or replace it.',
  AccessDenied: 'IBM denied access to this model or registration.',
  RequestRejected: 'IBM rejected the test request. Check the approved Model ID and client configuration.',
  RateLimited: 'IBM reported a rate or quota limit. No retry was made.',
  ProviderUnavailable: 'The IBM gateway did not complete the text request.',
  NoAssistantText: 'IBM replied without usable assistant text.',
  InvalidResponse: 'IBM replied in an unexpected format.',
  TransportFailed: 'Could not read a bounded response from the IBM gateway.',
  TimedOut: 'The IBM test timed out. No retry was made.',
  Busy: 'Another IBM test is already running.',
  KeyRequired: readinessMessages.KeyRequired,
  ModelRequired: readinessMessages.ModelRequired,
  StorageUnreadable: readinessMessages.StorageUnreadable,
  ContractUnverified: readinessMessages.ContractUnverified,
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
      <p>Neither profile uses IBM Cloud IAM. Only OpenCode is enabled for the synthetic text test; it does not verify agent or project chat capabilities.</p>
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
  const [testing, setTesting] = useState(false)
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>()
  const busy = pending || testing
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
    if (busy) return
    const fields = new FormData(event.currentTarget)
    const input = event.currentTarget.elements.namedItem('apiKey')
    if (input instanceof HTMLInputElement) input.value = ''
    void change('PUT', JSON.stringify({ client: coding ? fields.get('client') : null, modelId: fields.get('modelId'), apiKey: fields.get('apiKey') || null }))
  }

  /** Runs the saved profile once and displays only the backend's fixed classifications and numeric metrics. */
  async function test(form: HTMLFormElement | null) {
    if (busy || profile.testStatus !== 'Ready' || !form) return
    const fields = new FormData(form)
    if (fields.get('client') !== profile.client || String(fields.get('modelId') ?? '').trim() !== profile.modelId || fields.get('apiKey')) {
      setNotice({ error: true, text: 'Save your edits before testing this profile.' })
      return
    }
    setTesting(true)
    setNotice(undefined)
    try {
      const response = await fetch(`${profilesUrl}/${profile.id}/test`, { method: 'POST', cache: 'no-store', redirect: 'error' })
      if (response.status === 409) {
        const result = await response.json() as { code?: string }
        setNotice({ error: true, text: result.code && Object.hasOwn(testMessages, result.code) ? testMessages[result.code] : 'The saved profile cannot be tested.' })
        await cache.invalidateQueries({ queryKey: profilesKey })
        return
      }
      const result = await response.json() as TestResult
      const message = Object.hasOwn(testMessages, result.status) ? testMessages[result.status] : 'The IBM test did not finish.'
      const metrics = [Number.isFinite(result.elapsedMs) ? `${result.elapsedMs} ms` : '',
        Number.isInteger(result.inputTokens) ? `${result.inputTokens} input tokens` : '',
        Number.isInteger(result.outputTokens) ? `${result.outputTokens} output tokens` : ''].filter(Boolean).join(' · ')
      setNotice({ error: !response.ok, text: metrics ? `${message} ${metrics}` : message })
    } catch { setNotice({ error: true, text: 'The local IBM test endpoint is unavailable.' }) }
    finally { setTesting(false) }
  }

  return <section className="panel" aria-labelledby={`${id}-title`}>
    <div className="panel-heading"><span className="icon-tile"><Icon name="prism" /></span><div>
      <h2 id={`${id}-title`}>{title}</h2>
      <p>{coding ? 'Select the exact client for which the key was issued.' : 'Use the general ICA key, not a Coding Agents key.'}</p>
    </div><Badge tone={profile.unreadable ? 'warning' : 'neutral'}>{profile.unreadable ? 'Storage unreadable' : profile.keyStored ? 'Key stored' : 'No key'}</Badge></div>
    {profile.canEdit ? <form key={`${profile.client ?? ''}/${profile.modelId ?? ''}`} method="post" autoComplete="off" onSubmit={save} aria-label={`${title} settings`}>
      <div className="field-grid">
        {coding ? <div className="form-field"><label htmlFor={`${id}-client`}>Issued for</label>
          <select id={`${id}-client`} name="client" defaultValue={profile.client ?? ''} required disabled={busy}>
            <option value="">Select a client</option>{agents.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select></div> : null}
        <div className="form-field"><label htmlFor={`${id}-model`}>Model ID <span>(optional)</span></label>
          <input id={`${id}-model`} name="modelId" defaultValue={profile.modelId ?? ''} maxLength={160} spellCheck={false} disabled={busy} /></div>
      </div>
      <div className="form-field"><label htmlFor={`${id}-key`}>{profile.keyStored ? 'Replacement API key' : 'API key'}</label>
        <input id={`${id}-key`} name="apiKey" type="password" autoComplete="new-password" autoCapitalize="off" spellCheck={false}
          placeholder={profile.keyStored ? 'Leave blank to keep the current key' : 'Enter key locally'} minLength={16} maxLength={512} disabled={busy} /></div>
      <div className="form-actions ai-actions">
        <button type="submit" className="button button-primary" disabled={busy}>{pending ? 'Updating…' : 'Save profile'}</button>
        <button type="button" className="button button-secondary" disabled={busy || (!profile.keyStored && !profile.unreadable)} onClick={() => void change('DELETE')}>Remove local key</button>
        <button type="button" className="button button-secondary" disabled={busy || profile.testStatus !== 'Ready'} aria-describedby={`${id}-test`}
          onClick={(event) => void test(event.currentTarget.form)}>{testing ? 'Testing…' : 'Test model'}</button>
      </div>
    </form> : <p className="notice">Editing requires Windows current-user storage.</p>}
    <p id={`${id}-test`} className="notice">{readinessMessages[profile.testStatus]}</p>
    {notice ? <p className={notice.error ? 'notice error' : 'notice'} role={notice.error ? 'alert' : 'status'}>{notice.text}</p> : null}
  </section>
}
