// Spec: 06_CONNECTORS_AND_SYNC. Handles local OAuth credential changes without putting values in query caches.
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { credentialInputType } from './credentialInput'

type FigmaCredentialStatus = { configured: boolean; canEdit: boolean; source: 'None' | 'Local' | 'External' | 'Unreadable' }
const figmaCredentialPath = '/api/v1/mcp/figma-credentials'

async function figmaCredentialRequest(options?: RequestInit): Promise<FigmaCredentialStatus> {
  const result = await fetch(figmaCredentialPath, { ...options, redirect: 'error', cache: 'no-store', credentials: 'same-origin' })
  if (result.status === 400) throw new Error('Enter a Client ID and a Client Secret without spaces or control characters.')
  if (result.status === 409) throw new Error('Credentials cannot be changed right now. Refresh and try again.')
  if (!result.ok) throw new Error('Protected Figma credential storage is temporarily unavailable.')
  return result.json()
}

/** Replaces the workstation client without exposing saved credentials. */
export function FigmaCredentialSetup({ working, setWorking, onUpdated }: {
  working: boolean; setWorking: (value: boolean) => void; onUpdated: () => void
}) {
  const id = useId()
  const client = useQueryClient()
  const credentials = useQuery({ queryKey: ['figma-credential-status'],
    queryFn: ({ signal }) => figmaCredentialRequest({ signal }) })
  const [feedback, setFeedback] = useState<{ text: string; error?: boolean }>()

  async function update(request: Promise<FigmaCredentialStatus>, message: string) {
    setWorking(true)
    setFeedback(undefined)
    try {
      const result = await request
      // Do not let an older in-flight GET overwrite the saved state.
      await client.cancelQueries({ queryKey: ['figma-credential-status'] })
      client.setQueryData(['figma-credential-status'], result)
      onUpdated()
      await client.invalidateQueries({ queryKey: ['mcp-profiles'] })
      setFeedback({ text: message })
    } catch (error) {
      setFeedback({ text: error instanceof Error ? error.message : 'The credential change failed.', error: true })
    } finally {
      setWorking(false)
    }
  }

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (working || !credentials.data?.canEdit) return
    const form = event.currentTarget
    const values = new FormData(form)
    const clientId = String(values.get('clientId') ?? '').trim()
    const clientSecret = String(values.get('clientSecret') ?? '')
    if (![clientId, clientSecret].every((value) => value.length > 0 && value.length <= 512 && !/[\s\p{Cc}]/u.test(value))) {
      setFeedback({ text: 'Enter a Client ID and a Client Secret without spaces or control characters.', error: true })
      return
    }
    // Submit directly; never retain the secret in a React Query mutation cache or browser storage.
    const request = figmaCredentialRequest({ method: 'PUT', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ clientId, clientSecret }) })
    form.reset()
    void update(request, 'Credentials saved on this PC. Select Connect to authorize with Figma.')
  }

  function remove() {
    if (working || !credentials.data?.canEdit || !window.confirm('Remove the local Figma credentials and sign out all Figma profiles on this PC?')) return
    void update(figmaCredentialRequest({ method: 'DELETE' }), 'Local Figma credentials removed.')
  }

  const state = credentials.data
  return <>
    <h3>Figma Remote OAuth client</h3>
    <p>Creating an app in Figma My Apps and registering the callback does not grant MCP access. For a new MCP client, follow <strong>Join the waitlist</strong> in the <a href="https://developers.figma.com/docs/figma-mcp-server/remote-server-installation/" target="_blank" rel="noopener noreferrer">official Figma Remote setup guide</a>.</p>
    <p>Register <code>https://localhost:5081/oauth/mcp/figma</code> for the eligible client. Saving credentials here does not contact Figma or prove approval.</p>
    {credentials.isPending ? <p role="status">Checking local credential setup…</p> : null}
    {credentials.isError ? <p role="alert">Could not load the local credential status.</p> : null}
    {state?.source === 'External' ? <p>These credentials are managed by backend configuration. They cannot be changed here.</p> : null}
    {state && !state.canEdit && state.source !== 'External' ? <p>Saving from this page requires Windows protected storage. Use backend configuration on this system.</p> : null}
    {state?.source === 'Unreadable' ? <p role="status">The saved credentials could not be read. Replace or remove them.</p> : null}
    {state?.canEdit ? <form onSubmit={save} method="post" autoComplete="off" aria-label="Figma Remote credentials">
      <p className="secondary">{state.configured ? 'Credentials are saved on this PC. Enter both values to replace them.' : 'Enter the Client ID and Client Secret provided by Figma.'} The secret is not shown again. Changes sign out all Figma profiles on this PC.</p>
      <div className="form-field">
        <label htmlFor={`${id}-client`}>Client ID</label>
        <input id={`${id}-client`} name="clientId" type="text" autoComplete="off" spellCheck={false} maxLength={512} required disabled={working} />
      </div>
      <div className="form-field">
        <label htmlFor={`${id}-secret`}>Client Secret</label>
        <input id={`${id}-secret`} name="clientSecret" className="masked-credential" type={credentialInputType()} autoComplete="off" autoCapitalize="off" spellCheck={false} maxLength={512} required disabled={working} />
      </div>
      <div className="button-row">
        <button type="submit" className="button button-primary" disabled={working}>Save credentials</button>
        {state.source === 'Local' || state.source === 'Unreadable' ? <button type="button" className="button button-secondary" disabled={working} onClick={remove}>Remove local credentials</button> : null}
      </div>
    </form> : null}
    {feedback ? <p className={`notice${feedback.error ? ' error' : ''}`} role={feedback.error ? 'alert' : 'status'}>{feedback.text}</p> : null}
  </>
}
