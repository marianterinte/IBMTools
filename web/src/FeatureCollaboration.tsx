// Spec: Documentation V2.0/09-demo-echipa.md. Project discussion and revision-bound rating review.
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState, type FormEvent } from 'react'
import { Badge, Icon } from './WorkspaceUi'

type CommentList = { items: { id: string; author: string; text: string; createdAt: string }[]; truncated: boolean }
type Source = 'requirement' | 'repository'
type Review = { reviewer: string; confirmed: boolean; reviewedAt: string }
type Check = { status: string; message: string; decision?: { key: string; revision: number; text: string };
  compared?: { source: string; revision: string; text: string; url?: string }; fingerprint?: string; review?: Review }

/** Uses the packaged app's authenticated, same-origin JSON surface. */
async function request<T>(url: string, body?: object, signal?: AbortSignal): Promise<T> {
  const response = await fetch(url, body ? { method: 'POST', cache: 'no-store', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }
    : { signal, cache: 'no-store' })
  if (response.status === 409) throw new Error('The evidence or review changed. Run the check again.')
  if (!response.ok) throw new Error('This workspace operation could not be completed.')
  return response.json()
}

/** Shows a shared discussion and a focused, opt-in rule check. */
export function FeatureCollaboration({ projectId, featureId }: { projectId: string; featureId: string }) {
  const path = `/api/v1/projects/${projectId}/features/${featureId}`
  const key = ['project', projectId, 'comments', featureId]
  const cache = useQueryClient()
  const [text, setText] = useState('')
  const comments = useQuery({ queryKey: key, queryFn: ({ signal }) => request<CommentList>(`${path}/comments`, undefined, signal), refetchInterval: 15_000 })
  const add = useMutation({ mutationFn: (text: string) => request(`${path}/comments`, { text }), onSuccess: async () => {
    setText('')
    await cache.invalidateQueries({ queryKey: key })
  } })

  /** Writes only on explicit form submission. */
  function post(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!add.isPending && text.trim()) add.mutate(text)
  }

  return <>
    <section className="panel" aria-labelledby="comments-title">
      <div className="panel-heading"><span className="icon-tile"><Icon name="chat" /></span><div><h2 id="comments-title">Team discussion</h2><p>Comments are visible to project members in Prism.</p></div></div>
      {comments.isPending ? <p role="status">Loading comments…</p> : null}
      {comments.isError ? <p role="alert">Comments could not be loaded.</p> : null}
      {comments.data?.items.length ? <ul className="decision-list">{comments.data.items.map(item => <li className="decision-item" key={item.id}>
        <div className="decision-title"><strong>{item.author}</strong><time dateTime={item.createdAt}>{new Date(item.createdAt).toLocaleString()}</time></div>
        <p className="record-text">{item.text}</p></li>)}</ul> : comments.isSuccess ? <p>No comments yet.</p> : null}
      {comments.data?.truncated ? <p className="notice">Showing the latest 50 comments.</p> : null}
      <form className="form-divider" onSubmit={post}>
        <div className="form-field"><label htmlFor="feature-comment">Comment</label><textarea id="feature-comment" required maxLength={2000} rows={3} value={text} onChange={event => setText(event.target.value)} /></div>
        <button className="button button-primary" type="submit" aria-busy={add.isPending} disabled={add.isPending || !text.trim()}>{add.isPending ? 'Posting…' : 'Post comment'}</button>
        {add.error ? <p role="alert">{add.error.message}</p> : null}
      </form>
    </section>
    <RatingRuleCheck path={path} />
  </>
}

/** Displays the exact compared evidence and records one human verdict per revision set. */
function RatingRuleCheck({ path }: { path: string }) {
  const check = useMutation({ mutationFn: (source: Source) => request<Check>(`${path}/rating-conflict/check`, { source }) })
  const review = useMutation({ mutationFn: (input: { source: Source; fingerprint: string; confirmed: boolean }) =>
    request<Review>(`${path}/rating-conflict/review`, input) })
  const result = check.data
  const pending = check.isPending || review.isPending
  const verdict = review.data ?? result?.review
  return <section className="panel" aria-labelledby="rating-check-title">
    <div className="panel-heading"><span className="icon-tile"><Icon name="book" /></span><div><h2 id="rating-check-title">Business rule check</h2><p>Demo coverage: half-star ratings only. No AI call.</p></div></div>
    <div className="button-row">{(['requirement', 'repository'] as const).map(source => <button key={source} type="button" className="button button-secondary" aria-busy={check.isPending && check.variables === source} disabled={pending}
      onClick={() => { review.reset(); check.mutate(source) }}>{source === 'requirement' ? 'Check local requirement' : 'Check GitHub main'}</button>)}</div>
    {check.isPending ? <p role="status">Checking sources…</p> : null}
    {check.error ? <p role="alert">{check.error.message}</p> : null}
    {result ? <div className="form-divider">
      <Badge tone={result.status === 'Candidate' ? 'warning' : 'neutral'}>{result.status === 'Candidate' ? 'Possible conflict' : result.status === 'NotDetected' ? 'No match in this check' : 'Check unavailable'}</Badge>
      <p role="status">{result.message}</p>
      {result.decision ? <><a href="#decision-memory">{result.decision.key} · revision {result.decision.revision}</a><p className="record-text">{result.decision.text}</p></> : null}
      {result.compared ? <><p><strong>{result.compared.url ? <a href={result.compared.url} target="_blank" rel="noreferrer">{result.compared.source}</a> : result.compared.source}</strong> · <code>{result.compared.revision}</code></p>
        <p className="record-text">{result.compared.text}</p></> : null}
      {verdict ? <p role="status"><strong>{verdict.confirmed ? 'Confirmed conflict' : 'Dismissed'}</strong> by {verdict.reviewer} · <time dateTime={verdict.reviewedAt}>{new Date(verdict.reviewedAt).toLocaleString()}</time></p> : null}
      {result.fingerprint && check.variables && !verdict ? <div className="button-row">{[true, false].map(confirmed => <button key={String(confirmed)} type="button" className="button button-secondary" aria-busy={review.isPending && review.variables?.confirmed === confirmed} disabled={pending}
        onClick={() => result.fingerprint && check.variables && review.mutate({ source: check.variables, fingerprint: result.fingerprint, confirmed })}>{confirmed ? 'Confirm conflict' : 'Dismiss candidate'}</button>)}</div> : null}
      {review.error ? <p role="alert">{review.error.message}</p> : null}
    </div> : null}
  </section>
}
