// Spec: 06_CONNECTORS_AND_SYNC and 09_CHAT_AND_ACTIONS. Explicit read-only source previews in Project Chat.
import { useMutation, useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { Link } from 'react-router'

type Selection = { id: string; provider: string; sourceUrl: string }
type Observation = {
  provider: string; sourceUrl: string; status: string; observedAt: string; title?: string | null
  items: { id: string; title: string; state?: string | null; url?: string | null; revision?: number | null }[]
  limited: boolean; hidden: boolean
}

const providerName: Record<string, string> = { AzureDevOpsBoards: 'Azure DevOps', Figma: 'Figma', GitHubProjects: 'GitHub Projects' }
const explanation: Record<string, string> = {
  FrameResponseReceived: 'The selected frame returned a response. Open it in Figma for details; chat does not render the raw context or claim a native revision.',
  SignInRequired: 'Connect the provider before reading this source.',
  AccessDenied: 'The provider denied access to this source.',
  BoardNotAccessible: 'The selected board was not accessible.',
  Disabled: 'This provider profile is disabled for the project.',
  EndpointRequired: 'Configure this provider’s remote MCP profile first.',
  OrganizationMismatch: 'The saved Boards item is outside the configured organization.',
  WorkItemRequired: 'Save a link to a specific Azure DevOps work item to read it from chat.',
  FrameRequired: 'Save a Figma link to a specific node to read it from chat.',
  ReadRejected: 'The provider rejected the read. Check its access and settings.',
  RateLimited: 'The provider rate limit was reached. Try again later.',
  ReadTimedOut: 'The read timed out. Try again when the provider is available.',
  ReadToolUnavailable: 'The remote profile did not expose the required read tool.',
  UnsupportedReadSchema: 'The remote tool did not expose a supported read schema.',
  UnsupportedTools: 'The remote profile did not expose the required read tools.',
  UnverifiedResponse: 'The result did not verify the requested source.',
  UnverifiedBoard: 'The result did not verify the requested board.',
}

/** Fetches a transient result from one saved source; the result is not copied into the composer. */
export function ChatMcpReads({ projectId, sessionPath, disabled }: { projectId: string; sessionPath: string; disabled: boolean }) {
  const id = useId()
  const [selected, setSelected] = useState('')
  const connections = `/projects/${projectId}/connections`
  const selections = useQuery({ queryKey: ['project', projectId, 'chat-sources'], retry: false,
    queryFn: async ({ signal }) => {
      const response = await fetch(`/api/v1/projects/${projectId}/source-selections`, { signal, cache: 'no-store', redirect: 'error' })
      if (!response.ok) throw new Error('Could not load saved sources.')
      return response.json() as Promise<{ items: Selection[]; truncated: boolean }>
    },
  })
  const read = useMutation({ gcTime: 0, mutationFn: async (selectionId: string) => {
    const response = await fetch(`${sessionPath}/sources/${selectionId}/read`, { method: 'POST', cache: 'no-store', redirect: 'error' })
    if (response.status === 404) throw new Error('This source or session no longer exists.')
    if (response.status === 409) {
      const problem = await response.json().catch(() => null) as { title?: string } | null
      throw new Error(problem?.title ?? 'The source is busy or its settings changed. Try again.')
    }
    if (!response.ok) throw new Error('The workspace could not complete this read.')
    return response.json() as Promise<Observation>
  } })
  const source = selections.data?.items.find((item) => item.id === selected)
  const result = source && !read.isPending ? read.data : undefined

  return <details className="form-divider">
    <summary>Read a saved source (MCP)</summary>
    <p className="secondary">Reads from the provider using its existing connection. Results are temporary and are not sent to IBM.</p>
    {selections.isPending ? <p role="status">Loading saved sources…</p> : null}
    {selections.isError ? <p role="alert">{selections.error.message}</p> : null}
    {selections.data?.items.length ? <>
      <div className="form-field"><label htmlFor={id}>MCP source</label>
        <select id={id} value={source?.id ?? ''} disabled={disabled || read.isPending}
          onChange={(event) => { setSelected(event.target.value); read.reset() }}>
          <option value="">Choose a source</option>
          {selections.data.items.map((item) => <option key={item.id} value={item.id}>{providerName[item.provider]} · {item.sourceUrl}</option>)}
        </select></div>
      <button className="button button-secondary" type="button" aria-busy={read.isPending} disabled={!source || disabled || read.isPending}
        onClick={() => { if (source) read.mutate(source.id) }}>{read.isPending ? 'Reading source…' : 'Read source'}</button>
    </> : selections.isSuccess ? <p>No saved sources in this project.</p> : null}
    {selections.data?.truncated ? <p className="secondary">Only the first 100 saved sources are listed.</p> : null}
    <p><Link className="text-link" to={connections}>Manage project connections</Link></p>
    {read.isError ? <p role="alert" className="notice error">{read.error.message}</p> : null}
    {result ? <div className="review-panel" role="region" aria-label="MCP source result">
      <p><a className="text-link" href={result.sourceUrl} target="_blank" rel="noreferrer">{result.title ?? providerName[result.provider]} · Open original</a></p>
      <p className="secondary">Observed {new Date(result.observedAt).toLocaleString()}</p>
      {result.status === 'ReadSucceeded' ? <>
        {result.items.length ? <ul className="compact-list">{result.items.map((item) => <li key={item.id}>
          {item.url ? <a className="text-link" href={item.url} target="_blank" rel="noreferrer">{item.title}</a> : item.title}
          {item.state ? ` · ${item.state}` : ''}{item.revision ? ` · Revision ${item.revision}` : ''}
        </li>)}</ul> : <p>{result.hidden || result.limited ? 'No visible items in this preview.' : 'No items in this source.'}</p>}
        {result.hidden ? <p>Some item details are hidden by the provider.</p> : null}
        {result.limited ? <p>This is a partial preview, not the full board.</p> : null}
      </> : <p role="status">{Object.hasOwn(explanation, result.status) ? explanation[result.status] : 'Provider read is currently unavailable.'}</p>}
    </div> : null}
  </details>
}
