import { useId, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { Link, useNavigate } from 'react-router'
import { deliveryPost, FeatureRequestError, featureDeliveryRequest } from './featureDeliveryApi'
import type { SuggestionCard, SuggestionMatch, SuggestionSource } from './FeatureSuggestions'
import { Badge, CreateDialog, EmptyState, Icon } from './WorkspaceUi'

type Lane = { name: string; tone: string; empty: string; cards: SuggestionCard[] }
type ConflictCheck = { reviewId: string; duplicate?: SuggestionMatch | null; matches: SuggestionMatch[]; partial: boolean }

export function SuggestionBoard({ api, page, cards, sources, canManage, onChanged, onSaved }: {
  api: string; page: string; cards: SuggestionCard[]; sources: SuggestionSource[]; canManage: boolean
  onChanged: () => Promise<void>; onSaved: () => Promise<void>
}) {
  const [showDismissed, setShowDismissed] = useState(false)
  const [opened, setOpened] = useState<string>()
  const selected = cards.find(card => card.id === opened)
  const dismissed = cards.filter(card => card.dismissed && !card.featureId)
  const lanes: Lane[] = [
    { name: 'To explore', tone: 'blue', empty: 'No ideas waiting for review.', cards: cards.filter(card => !card.dismissed && !card.featureId) },
    { name: 'Saved as features', tone: 'green', empty: 'Saved ideas will appear here.', cards: cards.filter(card => card.featureId) },
  ]
  if (showDismissed && dismissed.length) lanes.push({ name: 'Dismissed', tone: 'muted', empty: '', cards: dismissed })
  if (!cards.length) return <div className="suggestion-empty"><EmptyState title="No supported new suggestions" icon="sparkles">
    Refresh the project context when there’s more work to draw from.
  </EmptyState></div>

  return <>
    {dismissed.length > 0 ? <label className="suggestion-dismissed"><input type="checkbox" checked={showDismissed}
      onChange={event => setShowDismissed(event.target.checked)} /> Show dismissed ({dismissed.length})</label> : null}
    <div className="suggestion-board">
      {lanes.map(lane => <section className="suggestion-lane" data-tone={lane.tone} key={lane.name} aria-label={lane.name}>
        <header><h3>{lane.name}</h3><span className="suggestion-count">{lane.cards.length}</span></header>
        {lane.cards.length ? <ul className="suggestion-cards">{lane.cards.map(card => <li key={card.id}>
          <article className="suggestion-card" data-kind={card.draft.kind}>
            <div className="suggestion-card-tags"><SuggestionKind card={card} />{card.match && !card.featureId ? <Badge tone="warning">{card.match.kind === 'Possible conflict' ? 'Possible conflict' : 'Possible overlap'}</Badge> : null}</div>
            <h4><button type="button" aria-haspopup="dialog" onClick={() => setOpened(card.id)}>{card.draft.title}</button></h4>
            <p className="suggestion-card-summary">{card.draft.description}</p>
            <div className="suggestion-card-footer"><span><Icon name="file" /> {card.draft.criteria.length} criteria</span>
              <span><Icon name="book" /> {card.draft.sourceIds.length} {card.draft.sourceIds.length === 1 ? 'source' : 'sources'}</span>
              <span className="suggestion-card-arrow"><Icon name="arrow" /></span></div>
          </article>
        </li>)}</ul> : <p className="suggestion-lane-empty">{lane.empty}</p>}
      </section>)}
    </div>
    {selected ? <SuggestionDetails key={selected.id} api={api} page={page} card={selected} canManage={canManage}
      sources={sources.filter(source => selected.draft.sourceIds.includes(source.id))} onClose={() => setOpened(undefined)}
      onChanged={onChanged} onSaved={onSaved} /> : null}
  </>
}

function SuggestionKind({ card }: { card: SuggestionCard }) {
  return <span className="suggestion-kind" data-kind={card.draft.kind}><Icon name={card.draft.kind === 'extension' ? 'layers' : 'sparkles'} />
    {card.draft.kind === 'extension' ? 'Extension' : 'New feature'}</span>
}

function SuggestionDetails({ api, page, card, sources, canManage, onClose, onChanged, onSaved }: {
  api: string; page: string; card: SuggestionCard; sources: SuggestionSource[]; canManage: boolean; onClose: () => void
  onChanged: () => Promise<void>; onSaved: () => Promise<void>
}) {
  const id = useId()
  const navigate = useNavigate()
  const [editing, setEditing] = useState(false)
  const [title, setTitle] = useState(card.draft.title)
  const [description, setDescription] = useState(card.draft.description)
  const [criteria, setCriteria] = useState(card.draft.criteria)
  const [reviewed, setReviewed] = useState<string>()
  const lines = criteria.map(item => item.trim())
  const brief = { title, description, criteria: lines, expectedRevision: card.revision }
  const checkConflicts = useMutation({ mutationFn: () => featureDeliveryRequest<ConflictCheck>(`${api}/${card.id}/conflict-check`, deliveryPost(brief)),
    onSuccess: () => { save.reset(); setReviewed(undefined) } })
  const save = useMutation({ mutationFn: async (_implement: boolean) => {
    const response = await fetch(`${api}/${card.id}/adopt`, { ...deliveryPost({ ...brief, reviewId: reviewed }),
      cache: 'no-store', redirect: 'error' })
    const data = await response.json().catch(() => null) as { featureId?: string; title?: string; code?: string; check?: ConflictCheck; errors?: Record<string, string[]> } | null
    if (!response.ok || !data?.featureId) throw Object.assign(new FeatureRequestError(
      (data?.errors ? Object.values(data.errors).flat()[0] : data?.title) ?? 'Could not save the feature.', data?.code), { check: data?.check })
    return data.featureId
  }, onSuccess: async (featureId, implement) => {
    await onSaved()
    if (implement) void navigate(`${page}/new?brief=${featureId}&design=suggestion`, { state: { featureListSearch: '?view=suggestions' } })
  } })
  const choice = useMutation({ mutationFn: () => featureDeliveryRequest(`${api}/${card.id}/disposition`,
    { ...deliveryPost({ expectedRevision: card.revision, dismissed: !card.dismissed }), method: 'PUT' }),
    onSuccess: async () => { onClose(); await onChanged() }, onError: () => { void onChanged() } })
  const check = (save.error && 'check' in save.error ? save.error.check as ConflictCheck | undefined : undefined) ?? checkConflicts.data
  const savedId = save.data ?? card.featureId
  const editable = canManage && !card.dismissed && !savedId && !choice.isPending
  const editMode = editing && editable
  const invalidBrief = !title.trim() || !description.trim() || lines.some(line => !line || line.length > 140)
  const invalid = invalidBrief || checkConflicts.isPending || !!check?.duplicate || (!!check?.matches.length && check.reviewId !== reviewed)

  function resetReview() {
    setReviewed(undefined)
    checkConflicts.reset()
    save.reset()
  }

  return <CreateDialog className="suggestion-dialog" title={save.data ? title.trim() : card.draft.title}
    description={editMode ? 'Review the brief and criteria before saving it in Prism.' : 'Suggested work item'}
    cancelLabel="Close" submitLabel={editMode ? 'Save as feature' : undefined} pendingLabel={choice.isPending ? 'Updating suggestion…' : 'Saving feature…'}
    pending={save.isPending || choice.isPending} error={save.error ?? checkConflicts.error ?? choice.error} onDismiss={onClose}
    submitDisabled={invalid}
    onSubmit={event => { event.preventDefault(); save.mutate(false) }}
    actions={savedId ? <Link className="button wizard-blue" to={`${page}/${savedId}`}>Open saved feature <Icon name="arrow" /></Link> : editMode ?
      <button className="button wizard-blue" type="button" disabled={invalid || save.isPending}
        onClick={event => { if (event.currentTarget.form?.reportValidity()) save.mutate(true) }}>
        Save &amp; implement feature <Icon name="arrow" />
      </button> : <>
      {canManage ? <button className="button button-secondary" type="button" disabled={choice.isPending}
        onClick={() => choice.mutate()}>{card.dismissed ? 'Restore' : 'Dismiss'}</button> : null}
      {editable ? <button className="button wizard-blue" type="button" onClick={() => {
        setEditing(true)
        requestAnimationFrame(() => document.getElementById(`${id}-title`)?.focus())
      }}>Edit specification <Icon name="arrow" /></button> : null}
    </>}>
    <div className="suggestion-dialog-meta"><SuggestionKind card={card} /><span>{card.draft.area}</span>
      {savedId ? <Badge tone="good">Saved as feature</Badge> : card.dismissed ? <Badge>Dismissed</Badge> : null}</div>
    {save.data ? <p role="status" className="notice">Feature saved. You can prepare implementation from its feature page.</p> : null}
    {card.match && !check && !savedId ? <p className="notice">At generation · {card.match.kind}: <Link to={`${page}/${card.match.featureId}`} target="_blank" rel="noreferrer">{card.match.title}</Link></p> : null}
    <div className="suggestion-dialog-layout">
      <div className="suggestion-dialog-content">
        {editMode ? <fieldset disabled={save.isPending || checkConflicts.isPending}>
          <div className="form-field"><label htmlFor={`${id}-title`}>Feature name</label><input id={`${id}-title`} required maxLength={120} value={title}
            onChange={event => { setTitle(event.target.value); resetReview() }} /></div>
          <div className="form-field"><label htmlFor={`${id}-description`}>Specification</label><textarea id={`${id}-description`} required maxLength={2000} rows={5} value={description}
            onChange={event => { setDescription(event.target.value); resetReview() }} /></div>
          <h3>Acceptance criteria</h3>
          <ol className="suggestion-criteria">{criteria.map((item, index) => <li key={index}>
            <input aria-label={`Criterion ${index + 1}`} required maxLength={140} value={item} onChange={event => {
              setCriteria(criteria.map((value, position) => position === index ? event.target.value : value)); resetReview()
            }} />
            {criteria.length > 2 ? <button className="button button-secondary" type="button" aria-label={`Remove criterion ${index + 1}`}
              onClick={() => { setCriteria(criteria.filter((_, position) => position !== index)); resetReview() }}><Icon name="close" /></button> : null}
          </li>)}</ol>
          {criteria.length < 4 ? <button className="text-link" type="button" onClick={() => { setCriteria([...criteria, '']); resetReview() }}><Icon name="plus" /> Add criterion</button> : null}
          <div className="button-row"><button className="button button-secondary" type="button" disabled={invalidBrief}
            onClick={() => checkConflicts.mutate()}>{checkConflicts.isPending ? 'Checking for overlaps…' : 'Check for overlaps'}</button></div>
          {check ? <div className="notice" aria-label="Overlap check results">
            {check.duplicate ? <p>Existing feature with the same title: <Link to={`${page}/${check.duplicate.featureId}`} target="_blank" rel="noreferrer">{check.duplicate.title}</Link></p> : null}
            {check.matches.length ? <ul>{check.matches.map((match, index) => <li key={`${match.featureId}-${index}`}>
              {match.kind}: <Link to={`${page}/${match.featureId}`} target="_blank" rel="noreferrer">{match.title}</Link>
              {match.excerpt ? <p>{match.source} · {match.excerpt}</p> : null}
            </li>)}</ul> : !check.duplicate ? <p role="status">No overlap found in the checked project records.</p> : null}
            {check.partial ? <p>The check covers a limited set of project records and matches.</p> : null}
            {check.matches.length && !check.duplicate ? <label><input type="checkbox" checked={reviewed === check.reviewId}
              onChange={event => setReviewed(event.target.checked ? check.reviewId : undefined)} /> I reviewed the matches and this is separate work.</label> : null}
          </div> : null}
        </fieldset> : <>
          <section><h3>Specification</h3><p className="record-text">{save.data ? description : card.draft.description}</p></section>
          <section><h3>Acceptance criteria</h3><ol className="suggestion-criteria">
            {(save.data ? lines : card.draft.criteria).map((item, index) => <li key={index}><span>{item}</span></li>)}
          </ol></section>
        </>}
        {card.draft.questions.length ? <section><h3>Open questions</h3><ul>{card.draft.questions.map((item, index) => <li key={index}>{item}</li>)}</ul></section> : null}
      </div>
      <aside className="suggestion-evidence" aria-label="Suggestion evidence">
        <section><h3>Why this suggestion?</h3><p>{card.draft.why}</p></section>
        <section><h3>Sources <span className="suggestion-count">{sources.length}</span></h3>
          <ul>{sources.map(source => <li key={source.id}><a href={source.link} target="_blank" rel="noreferrer">{source.label}</a>
            <span>{source.kind.startsWith('repository-') ? 'Repository excerpt' : source.kind === 'project-spec' ? 'Project Specs' : source.kind === 'feature' ? 'Feature registry' : 'Approved decision'}</span></li>)}</ul>
        </section>
      </aside>
    </div>
  </CreateDialog>
}
