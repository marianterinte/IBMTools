// Spec: Documentation V2.0/01-workspace.md. Multiple views of a GitHub board with optional status editing.
import { useId, useRef, useState, type DragEvent, type ReactNode } from 'react'
import { Link } from 'react-router'
import { Badge, Icon } from './WorkspaceUi'
import './GitHubBoardView.css'

/** An item from the current GitHub Projects snapshot, optionally linked to Prism. */
export type Card = { id: string; title: string; status: string | null; kind: string; url: string | null; detailsUnavailable: boolean; linkProof?: string | null; linkedFeatureId?: string | null; nodeId?: string | null }
/** Provider statuses in their original order and the items visible to the connected account. */
export type Board = { title: string; url: string; statuses: string[]; items: Card[]; truncated: boolean }
/** A presentation choice that does not change the source or its status field. */
export type BoardLayout = 'workflow' | 'list' | 'github'
type Column = { id: string; title: string; tone: string; items: Card[]; targets: string[] }
type StatusEditor = { disabled: boolean; onMove: (card: Card, status: string) => void; onChoose: (card: Card, statuses: string[]) => void }
const dragType = 'application/x-prism-board-card'

const workflow = [
  { id: 'todo', title: 'To do', tone: 'todo' },
  { id: 'progress', title: 'In progress', tone: 'progress' },
  { id: 'review', title: 'Review / Waiting', tone: 'review' },
  { id: 'done', title: 'Done', tone: 'done' },
] as const

const statusGroups: ReadonlyMap<string, string> = new Map([
  ...['todo', 'to do', 'new', 'backlog', 'ready', 'open', 'proposed'].map(label => [label, 'todo'] as const),
  ...['in progress', 'doing', 'active', 'working', 'implementation', 'implementing', 'committed'].map(label => [label, 'progress'] as const),
  ...['in review', 'review', 'review / waiting', 'in qa', 'testing', 'waiting', 'pending review', 'waiting for review', 'blocked', 'on hold', 'resolved'].map(label => [label, 'review'] as const),
  ...['done', 'closed', 'completed', 'complete', 'merged', 'shipped'].map(label => [label, 'done'] as const),
])

/** Groups provider labels for display only; unknown or absent statuses stay visible in Other. */
function workflowGroup(status: string | null) {
  return statusGroups.get(status?.trim().toLowerCase().replace(/[-_\s]+/g, ' ') ?? '') ?? 'other'
}

/** Duplicate provider names cannot identify a unique status option. */
function writableStatuses(statuses: string[]) {
  const duplicates = new Set(statuses.filter((status, index) => statuses.indexOf(status) !== index))
  return statuses.filter(status => status.trim() && !duplicates.has(status))
}

/** Keeps empty configured columns and places every visible item in exactly one column. */
function boardColumns(board: Board, layout: Exclude<BoardLayout, 'list'>, statuses: string[]): Column[] {
  if (layout === 'workflow') {
    const columns: Column[] = workflow.map(lane => ({ ...lane, items: [], targets: statuses.filter(status => workflowGroup(status) === lane.id) }))
    const other: Column = { id: 'other', title: 'Other', tone: 'other', items: [], targets: [] }
    for (const item of board.items) {
      const group = workflowGroup(item.status)
      const column = columns.find(lane => lane.id === group) ?? other
      column.items.push(item)
    }
    if (other.items.length) columns.push(other)
    return columns
  }
  const columns = new Map<string | null, Card[]>(board.statuses.map(status => [status, []]))
  for (const item of board.items) {
    const items = columns.get(item.status)
    if (items) items.push(item)
    else columns.set(item.status, [item])
  }
  return [...columns].map(([status, items]) => ({ id: status === null ? 'unset' : `status:${status}`, title: status ?? 'No status',
    tone: workflowGroup(status), items, targets: status !== null && statuses.includes(status) ? [status] : [] }))
}

const cardKinds: ReadonlyMap<string, string> = new Map([['issue', 'Issue'], ['pullrequest', 'Pull request'], ['draftissue', 'Draft']])

/** Uses the existing Prism link when linked; keeps provider links and actions in every view. */
function BoardCard({ card, featurePath, actions, showStatus, move, drag, moveDisabled }: {
  card: Card; featurePath?: string; actions?: ReactNode; showStatus: boolean; move?: () => void;
  moveDisabled?: boolean;
  drag?: { active: boolean; start: (event: DragEvent) => void; end: () => void }
}) {
  return <li className="github-board-card" data-status-tone={workflowGroup(card.status)} data-dragging={drag?.active || undefined}>
    <div className="github-board-card-meta"><span>{cardKinds.get(card.kind.toLowerCase().replace(/_/g, '')) ?? 'Work item'}</span>
      {showStatus ? <span className="github-board-card-status">{card.status || 'No status'}</span> : null}
      {move ? <button className="github-board-move" type="button" aria-label={`Move ${card.title} to another status`}
        aria-haspopup="dialog" disabled={moveDisabled} onClick={move} draggable={Boolean(drag)} onDragStart={drag?.start} onDragEnd={drag?.end}
        title={drag ? 'Drag to move, or click to select a status' : undefined}>
        {drag ? <span className="github-board-grip" aria-hidden="true" /> : null}Move to
      </button> : null}</div>
    {featurePath && card.linkedFeatureId ? <Link className="text-link" to={`${featurePath}/${card.linkedFeatureId}`}>{card.title}</Link>
      : card.url ? <a className="text-link" href={card.url} target="_blank" rel="noopener noreferrer">{card.title}</a> : <strong>{card.title}</strong>}
    {card.detailsUnavailable ? <small>GitHub did not expose item details.</small> : null}
    {actions}
  </li>
}

/** Connections supplies no editor; the active tracker may enable explicit card moves. */
export function GitHubBoard({ board, renderCardActions, featurePath, layout = 'github', onLayoutChange, editor }: {
  board: Board; renderCardActions?: (card: Card) => ReactNode; featurePath?: string;
  layout?: BoardLayout; onLayoutChange?: (layout: BoardLayout) => void; editor?: StatusEditor
}) {
  const heading = useId()
  const [dragging, setDragging] = useState<string>()
  const [over, setOver] = useState<string>()
  const dragCard = useRef<Card>(null)
  const statuses = writableStatuses(board.statuses)
  const columns = layout === 'list' ? [] : boardColumns(board, layout, statuses)
  const canEdit = Boolean(editor && statuses.length)
  /** Only a drag that started in this board can produce a status write. */
  function endDrag() {
    dragCard.current = null
    setDragging(undefined)
    setOver(undefined)
  }
  function dropTargets(event: DragEvent, column: Column) {
    const card = dragCard.current
    if (!editor || editor.disabled || !card || !event.dataTransfer.types.includes(dragType)) return []
    if (layout === 'workflow' && workflowGroup(card.status) === column.id) return []
    return column.targets.filter(status => status !== card.status)
  }
  function cards(items: Card[], showStatus: boolean) {
    return items.map(card => {
      const choices = statuses.filter(status => status !== card.status)
      const move = editor && !card.detailsUnavailable && choices.length ? () => editor.onChoose(card, choices) : undefined
      const drag = move && !editor?.disabled && layout !== 'list' ? { active: dragging === card.id, end: endDrag, start: (event: DragEvent) => {
        dragCard.current = card
        setDragging(card.id)
        event.dataTransfer.setData(dragType, card.id)
        event.dataTransfer.effectAllowed = 'move'
        const element = event.currentTarget.closest('.github-board-card')
        if (element) event.dataTransfer.setDragImage(element, 18, 14)
      } } : undefined
      return <BoardCard key={card.id} card={card} featurePath={featurePath} actions={renderCardActions?.(card)} showStatus={showStatus} move={move} drag={drag} moveDisabled={editor?.disabled} />
    })
  }
  return <section className="form-divider github-board" aria-labelledby={heading}>
    <div className="github-board-heading">
      <div className="github-board-identity">
        <h3 id={heading}>{board.title}</h3><Badge>{canEdit ? 'Status editing' : 'Read only'}</Badge>
        <a className="text-link" href={board.url} target="_blank" rel="noopener noreferrer">Open in GitHub <Icon name="arrow" /></a>
      </div>
      {onLayoutChange ? <label className="github-board-view">View
        <select value={layout} onChange={event => {
          const value = event.target.value
          if (value === 'workflow' || value === 'list' || value === 'github') onLayoutChange(value)
        }}><option value="workflow">Kanban</option><option value="list">List</option><option value="github">GitHub statuses</option></select>
      </label> : null}
    </div>
    <p className="secondary">{board.items.length} {board.items.length === 1 ? 'item' : 'items'} · {layout === 'workflow' ? 'Grouped by Prism workflow. Cards show their GitHub status.'
      : layout === 'list' ? 'All visible cards with their GitHub status.' : 'Grouped by the GitHub project’s Status field.'}</p>
    {canEdit ? <p className="secondary">{layout === 'list' ? 'Use Move to to change a status in GitHub.'
      : 'Drag a card by its Move to handle, or click Move to and choose a GitHub status.'}</p> : null}
    {board.truncated ? <p className="notice">Showing the first 200 project items. Additional items were not loaded.</p> : null}
    {layout === 'list' ? board.items.length ? <ul className="github-board-card-list github-board-list-view" aria-label="Board items">{cards(board.items, true)}</ul>
      : <p className="notice">This board has no visible items.</p> : columns.length ?
      <div className="github-board-grid" role="region" aria-label="Board columns" tabIndex={0}>
        {columns.map(column => <section className="github-board-column" key={column.id} data-status-tone={column.tone} aria-label={column.title}
          data-drop-over={over === column.id || undefined}
          onDragOver={editor ? event => {
            if (!dropTargets(event, column).length) return
            event.preventDefault()
            event.dataTransfer.dropEffect = 'move'
            setOver(column.id)
          } : undefined}
          onDragLeave={editor ? event => {
            if (!(event.relatedTarget instanceof Node) || !event.currentTarget.contains(event.relatedTarget))
              setOver(current => current === column.id ? undefined : current)
          } : undefined}
          onDrop={editor ? event => {
            const card = dragCard.current
            const targets = dropTargets(event, column)
            if (!card || !targets.length || event.dataTransfer.getData(dragType) !== card.id) return
            event.preventDefault()
            endDrag()
            if (targets.length === 1) editor.onMove(card, targets[0])
            else editor.onChoose(card, targets)
          } : undefined}>
          <h4>{column.title}<span aria-label={`${column.items.length} items`}>{column.items.length}</span></h4>
          {editor && !column.targets.length && column.id !== 'other' && column.id !== 'unset' ? <p className="github-board-empty">No writable GitHub status</p> : null}
          {column.items.length ? <ul className="github-board-card-list">{cards(column.items, layout === 'workflow')}</ul>
            : <p className="github-board-empty">No items</p>}
        </section>)}
      </div> : <p className="notice">This board has no visible items.</p>}
  </section>
}
