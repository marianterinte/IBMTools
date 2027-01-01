import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type FormEvent, type ReactNode } from 'react'

const providers = {
  AzureDevOpsBoards: {
    title: 'Azure DevOps',
    hint: 'Paste a project or a specific Boards work item link.',
    placeholder: 'https://dev.azure.com/organization/project/_workitems/edit/123',
  },
  Figma: {
    title: 'Figma',
    hint: 'Paste a design file link, or copy a link to a specific frame to select that frame.',
    placeholder: 'https://www.figma.com/design/ExampleFileKey/Design?node-id=1-2',
  },
  GitHubProjects: {
    title: 'GitHub Project',
    hint: 'Paste a GitHub Projects link from a personal account or an organization. A board view link also works.',
    placeholder: 'https://github.com/users/example/projects/1',
  },
  PenpotLocal: {
    title: 'Penpot',
    hint: 'Copiază linkul editorului Penpot local. Linkul se salvează numai în acest proiect.',
    placeholder: 'http://127.0.0.1:9001/?screen=workspace&file-id=…',
  },
} as const

type Provider = keyof typeof providers
type Selection = { id: string; provider: Provider; sourceUrl: string }
type SelectionList = { items: Selection[]; truncated: boolean }

async function request(path: string, init?: RequestInit) {
  const response = await fetch(path, { cache: 'no-store', ...init })
  if (response.status === 400) {
    const problem = await response.json().catch(() => null) as { errors?: Record<string, string[]> } | null
    throw new Error(problem?.errors?.sourceUrl?.[0] ?? 'Enter a supported source link for this provider.')
  }
  if (response.status === 404) throw new Error('This project or source link is no longer available. Refresh the page to see the latest list.')
  if (response.status === 409) {
    const problem = await response.json().catch(() => null) as { title?: string } | null
    throw new Error(problem?.title || 'This link conflicts with existing connection data.')
  }
  if (!response.ok) throw new Error('Unable to access saved source links. Try again.')
  return response
}

/** Lists and edits project sources; the global test names the project before saving a link. */
export function ProviderSourceLinks({ projectId, provider, active, renderReadCheck, renderReadHint, onRemoved, linkHint, testProjectName }: {
  projectId: string; provider: Provider; active: boolean; renderReadCheck: (selectionId: string, sourceUrl: string) => ReactNode
  renderReadHint?: (sourceUrls: string[], status: 'pending' | 'error' | 'success') => ReactNode
  onRemoved?: (selectionId: string) => void
  linkHint?: string
  testProjectName?: string
}) {
  const api = `/api/v1/projects/${encodeURIComponent(projectId)}/source-selections`
  const queryKey = ['project', projectId, 'source-selections'] as const
  const client = useQueryClient()
  const fieldId = useId()
  const [status, setStatus] = useState('')
  const [url, setUrl] = useState('')
  const { title, hint, placeholder } = providers[provider]
  const selections = useQuery({
    queryKey,
    enabled: active,
    queryFn: async ({ signal }): Promise<SelectionList> => (await request(api, { signal })).json(),
  })
  const links = selections.data?.items.filter((item) => item.provider === provider) ?? []
  const change = useMutation({
    mutationFn: async (operation: { url: string } | { remove: string }) => {
      if ('remove' in operation) {
        await request(`${api}/${encodeURIComponent(operation.remove)}`, { method: 'DELETE' })
        return
      }
      await request(api, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ provider, sourceUrl: operation.url }),
      })
    },
    onSuccess: async (_, operation) => {
      if ('url' in operation) setUrl('')
      else onRemoved?.(operation.remove)
      await client.invalidateQueries({ queryKey })
      setStatus('remove' in operation ? 'Link removed.' : 'Link saved.')
    },
  })

  function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (change.isPending || !url.trim()) return
    setStatus('')
    change.mutate({ url: url.trim() })
  }

  return <section className="form-divider" aria-labelledby={`${fieldId}-title`}>
    <h3 id={`${fieldId}-title`}>{testProjectName ? `Figma links for ${testProjectName}` : 'Project source links'}</h3>
    <form onSubmit={save}>
      <div className="form-field">
        <label htmlFor={fieldId}>{title} URL</label>
        <input id={fieldId} type="url" value={url} onChange={(event) => setUrl(event.target.value)} required maxLength={2048}
          placeholder={placeholder} aria-describedby={`${fieldId}-hint`} disabled={change.isPending} autoComplete="off" spellCheck={false} />
        <small id={`${fieldId}-hint`} className="secondary">{linkHint ?? hint}</small>
      </div>
      <button className="button button-primary" type="submit" aria-busy={change.isPending && change.variables && 'url' in change.variables} disabled={change.isPending}>
        {change.isPending && change.variables && 'url' in change.variables ? 'Saving link…' : testProjectName ? 'Save link to project' : 'Save link'}
      </button>
    </form>
    {change.isError ? <p className="notice error" role="alert">{change.error.message}</p> : null}
    {status ? <p className="notice" role="status">{status}</p> : null}
    {selections.isPending ? <p className="notice" role="status">Loading saved links…</p> : null}
    {selections.isError ? <p className="notice error" role="alert">{selections.error.message}</p> : null}
    {selections.data?.truncated ? <p className="notice">Showing results from the first 100 saved links for this project.</p> : null}
    {renderReadHint?.(links.map(link => link.sourceUrl), selections.status)}
    {links.length ? <ul className="compact-list saved-source-links" aria-label={`Saved ${title} links`}>
      {links.map(({ id, sourceUrl }) => <li key={id}>
        <a className="text-link" href={sourceUrl} target="_blank" rel="noopener noreferrer">{sourceUrl}</a>
        {renderReadCheck(id, sourceUrl)}
        {!testProjectName ? <button className="button button-secondary" type="button" aria-busy={change.isPending && change.variables && 'remove' in change.variables && change.variables.remove === id} disabled={change.isPending}
          aria-label={`Remove link ${sourceUrl}`} onClick={() => { setStatus(''); change.mutate({ remove: id }) }}>
          {change.isPending && change.variables && 'remove' in change.variables && change.variables.remove === id ? 'Removing…' : 'Remove'}
        </button> : null}
      </li>)}
    </ul> : selections.isSuccess ? <p className="notice">No links saved for this provider yet.</p> : null}
  </section>
}
