// Spec: 03_UI_UX_SPEC and 12_SECURITY_AND_OPERATIONS. Write-only IBM key settings.
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { type FormEvent, useId, useRef, useState } from 'react'
import { Badge, ContextCard, Icon, PageIntro, WorkspaceColumns } from './WorkspaceUi'
import { credentialInputType, validIbmKey } from './credentialInput'

type Profile = {
  id: 'ica' | 'coding-agents'; client: string | null; modelId: string | null
  keyStored: boolean; canEdit: boolean; unreadable: boolean
  testStatus: 'ContractUnverified' | 'StorageUnreadable' | 'KeyRequired' | 'ModelRequired' | 'Ready'
}
type TestResult = { status: string; elapsedMs: number; inputTokens: number | null; outputTokens: number | null }
type CatalogResult = { status: string; modelIds: string[]; truncated: boolean }

const icaUnavailable = 'ICA model discovery and testing are not enabled. Prism does not yet have a verified ICA catalog URL and authentication method. No ICA key has been sent to IBM from Prism.'
const readinessMessages = {
  ContractUnverified: 'Model discovery and testing are currently supported only for IBM Coding Agents keys issued for OpenCode.',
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
  Busy: 'Another IBM request is already running. Try again when it finishes.',
  KeyRequired: readinessMessages.KeyRequired,
  ModelRequired: readinessMessages.ModelRequired,
  StorageUnreadable: readinessMessages.StorageUnreadable,
  ContractUnverified: readinessMessages.ContractUnverified,
}
const catalogMessages: Record<string, string> = {
  ...testMessages,
  KeyRequired: 'Enter the API key issued for OpenCode, or keep your existing saved OpenCode key.',
  ReplacementRequired: 'Enter a new key issued for OpenCode, not the saved key for another client.',
  NoModels: 'IBM accepted the key but returned no usable model IDs. You can enter an approved Model ID manually.',
  AccessDenied: 'IBM did not grant access to the OpenCode model catalog for this key.',
  RequestRejected: 'IBM rejected the catalog request. Check the OpenCode registration.',
  TimedOut: 'Loading models timed out. No retry was made.',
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
      <p>Neither profile uses IBM Cloud IAM. Use OpenCode for model discovery, synthetic testing and opt-in feature drafting in Project chat. A successful text test does not verify feature drafts or coding-agent capabilities.</p>
    </ContextCard>}>
      {profiles.isPending ? <p className="panel" role="status">Loading AI profiles…</p> : null}
      {profiles.isError ? <p className="notice error" role="alert">IBM profile settings are unavailable.</p> : null}
      {profiles.data?.map((profile) => <ProfilePanel key={profile.id} profile={profile} />)}
    </WorkspaceColumns>
  </>
}

/** Keeps the unsaved key in the field, not React state. Discovery never writes it to the profile or cache. */
function ProfilePanel({ profile }: { profile: Profile }) {
  const id = useId()
  const cache = useQueryClient()
  const [pending, setPending] = useState(false)
  const [testing, setTesting] = useState(false)
  const [notice, setNotice] = useState<{ text: string; error?: boolean }>()
  const [loadingModels, setLoadingModels] = useState(false)
  const [catalog, setCatalog] = useState<CatalogResult>()
  const [useManual, setUseManual] = useState(false)
  const [client, setClient] = useState(profile.client ?? '')
  const [model, setModel] = useState(profile.modelId ?? '')
  const [editingKey, setEditingKey] = useState(false)
  const modelBeforeKeyEdit = useRef('')
  const keyField = useRef<HTMLInputElement>(null)
  const busy = pending || testing || loadingModels
  const coding = profile.id === 'coding-agents'
  const openCode = coding && client === 'opencode'
  const hasSavedKeyForClient = profile.keyStored && profile.client === (client || null)
  const needsKey = !hasSavedKeyForClient || editingKey
  const usePicker = openCode && !!catalog?.modelIds.length && !useManual
  const title = coding ? 'IBM Coding Agents' : 'IBM Consulting Advantage (ICA)'

  /** Removes results tied to a previous draft credential or client. */
  function resetCatalog() {
    setCatalog(undefined)
    setUseManual(false)
    setNotice(undefined)
  }

  /** Updates the redacted cache only and never retains a key in mutation state. */
  async function change(method: 'PUT' | 'DELETE', body?: string) {
    setPending(true)
    setNotice(undefined)
    try {
      const response = await fetch(`${profilesUrl}/${profile.id}${method === 'DELETE' ? '/key' : ''}`, {
        method, body, headers: body ? { 'Content-Type': 'application/json' } : undefined, cache: 'no-store', redirect: 'error',
      })
      if (!response.ok) {
        const error = await response.json().catch(() => null) as { title?: string; errors?: Record<string, string[]> } | null
        const detail = error?.errors ? Object.values(error.errors).flat()[0] : error?.title
        setNotice({ error: true, text: detail || 'The profile could not be updated.' })
        return
      }
      const next = await response.json() as Profile
      if (keyField.current) keyField.current.value = ''
      setEditingKey(false)
      setClient(next.client ?? '')
      setModel(next.modelId ?? '')
      setCatalog(undefined)
      setUseManual(false)
      await cache.cancelQueries({ queryKey: profilesKey })
      cache.setQueryData<Profile[]>(profilesKey, (values) => values?.map((value) => value.id === next.id ? next : value))
      setNotice({ text: method === 'PUT' ? 'Profile saved locally.' : 'Local key removed.' })
    } catch {
      setNotice({ error: true, text: 'The profile could not be updated.' })
    } finally { setPending(false) }
  }

  /** Without a key field, saving changes only the model settings; no saved secret enters the form. */
  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (busy) return
    const apiKey = keyField.current?.value.trim() || null
    if (needsKey && !validIbmKey(apiKey)) {
      setNotice({ error: true, text: 'Paste only the API key (16–512 visible ASCII characters, with no internal spaces). The model ID goes in its own field. IBM has not been contacted.' })
      return
    }
    void change('PUT', JSON.stringify({ client: coding ? client : null, modelId: model, apiKey }))
  }

  /** Uses the saved OpenCode key only when the operator is not entering a new one. */
  async function loadModels() {
    if (!openCode || busy) return
    const input = keyField.current
    const apiKey = input?.value.trim() || null
    if (needsKey && !apiKey) {
      resetCatalog()
      setNotice({ error: true, text: catalogMessages.KeyRequired })
      input?.focus()
      return
    }
    if (input && !input.reportValidity()) return
    if (apiKey && !validIbmKey(apiKey)) {
      setNotice({ error: true, text: 'Paste only the API key (16–512 visible ASCII characters, with no internal spaces). IBM has not been contacted.' })
      return
    }
    resetCatalog()
    setLoadingModels(true)
    try {
      const response = await fetch(`${profilesUrl}/${profile.id}/models`, {
        method: 'POST', cache: 'no-store', redirect: 'error', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ client, apiKey }),
      })
      const result = await response.json() as CatalogResult & { code?: string }
      if (response.ok && result.status === 'Succeeded' && result.modelIds?.length) {
        const current = model.trim()
        const keepSelection = result.modelIds.includes(current)
        setCatalog(result)
        setModel(keepSelection ? current : result.modelIds[0])
        setNotice({ text: `Key accepted for model discovery. ${result.modelIds.length} ${result.modelIds.length === 1 ? 'model' : 'models'} loaded${result.truncated ? ' (list limited)' : ''}. ${keepSelection ? 'Current selection kept.' : 'First model preselected.'} No changes saved.` })
      } else {
        const code = result.code ?? result.status
        setNotice({ error: !response.ok, text: Object.hasOwn(catalogMessages, code) ? catalogMessages[code]
          : response.status === 400 ? 'Enter an OpenCode key without spaces or control characters.' : 'The IBM model catalog could not be loaded.' })
      }
    } catch { setNotice({ error: true, text: 'The local IBM catalog endpoint is unavailable.' }) }
    finally { setLoadingModels(false) }
  }

  /** Runs the saved profile once and displays only the backend's fixed classifications and numeric metrics. */
  async function test() {
    if (busy || !openCode || profile.testStatus !== 'Ready') return
    if (editingKey || client !== profile.client || model.trim() !== profile.modelId) {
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
    {profile.canEdit ? <form method="post" autoComplete="off" onSubmit={save} aria-label={`${title} settings`}>
      <div className="field-grid">
        {coding ? <div className="form-field"><label htmlFor={`${id}-client`}>Issued for</label>
          <select id={`${id}-client`} name="client" value={client} required disabled={busy} onChange={(event) => {
            if (keyField.current) keyField.current.value = ''
            setEditingKey(false)
            setClient(event.target.value)
            setModel(event.target.value === profile.client ? profile.modelId ?? '' : '')
            resetCatalog()
          }}>
            <option value="">Select a client</option>{agents.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select></div> : null}
        {needsKey ? <div className="form-field"><label htmlFor={`${id}-key`}>{editingKey ? 'New API key' : 'API key'}</label>
          <input id={`${id}-key`} ref={keyField} className="masked-credential" type={credentialInputType()} autoComplete="off" autoCapitalize="off" spellCheck={false}
            placeholder={editingKey ? 'Enter the new key' : 'Enter key locally'} required maxLength={520} disabled={busy} onChange={resetCatalog} />
          {editingKey ? <button type="button" className="button button-secondary" disabled={busy} onClick={() => {
            setEditingKey(false)
            setModel(modelBeforeKeyEdit.current)
            resetCatalog()
          }}>Cancel key edit</button> : null}
        </div> : <div className="form-field">
          <span className="secondary">Key saved on this PC; it is not shown again. To rotate, generate a new key at IBM, select Edit key, save the replacement, then revoke the old key at IBM.</span>
          <button type="button" className="button button-secondary" disabled={busy} onClick={() => {
            modelBeforeKeyEdit.current = model
            resetCatalog()
            setEditingKey(true)
          }}>Edit key</button>
        </div>}
      </div>
      {openCode ? <div className="form-field">
        <button type="button" className="button button-secondary" disabled={busy} aria-describedby={`${id}-catalog-note`}
          onClick={() => void loadModels()}>{loadingModels ? 'Checking IBM…' : 'Check key & load models'}</button>
        <small id={`${id}-catalog-note`}>Checks the key against IBM without saving it or sending project data. Use only if your organization allows direct API calls.</small>
      </div> : !coding ? <div className="form-field">
        <button type="button" className="button button-secondary" disabled aria-describedby={`${id}-test`}>Check key & load models</button>
      </div> : null}
      <div className="form-field"><label htmlFor={`${id}-model`}>Model ID{openCode ? null : <span> (optional)</span>}</label>
        {usePicker ? <select id={`${id}-model`} name="modelId" value={model} disabled={busy} required onChange={(event) => setModel(event.target.value)}>
          <option value="">Choose a model</option>{catalog?.modelIds.map((value) => <option key={value} value={value}>{value}</option>)}
        </select> : <input id={`${id}-model`} name="modelId" value={model} maxLength={160} spellCheck={false} disabled={busy}
          required={openCode} placeholder={openCode ? 'Load models above or enter an approved ID' : undefined} onChange={(event) => setModel(event.target.value)} />}
        {catalog?.modelIds.length ? <button type="button" className="button button-secondary" disabled={busy} onClick={() => {
          if (useManual && !catalog.modelIds.includes(model)) setModel(catalog.modelIds[0])
          setUseManual(!useManual)
        }}>{useManual ? 'Choose from catalog' : 'Enter model ID manually'}</button> : null}
      </div>
      <div className="form-actions ai-actions">
        <button type="submit" className="button button-primary" disabled={busy}>{pending ? 'Updating…' : 'Save profile'}</button>
        <button type="button" className="button button-secondary" disabled={busy || (!profile.keyStored && !profile.unreadable)} onClick={() => void change('DELETE')}>Remove local key</button>
        <button type="button" className="button button-secondary" disabled={busy || !openCode || profile.testStatus !== 'Ready'} aria-describedby={`${id}-test`}
          onClick={() => void test()}>{testing ? 'Testing…' : 'Test model'}</button>
      </div>
    </form> : <p className="notice">Editing requires Windows current-user storage.</p>}
    <p id={`${id}-test`} className="notice">{!coding ? icaUnavailable : openCode && profile.client !== 'opencode'
      ? 'Load models with your OpenCode key, then save the profile before testing inference.'
      : readinessMessages[profile.testStatus]}</p>
    {notice ? <p className={notice.error ? 'notice error' : 'notice'} role={notice.error ? 'alert' : 'status'}>{notice.text}</p> : null}
  </section>
}
