// Spec: 09_CHAT_AND_ACTIONS and 10_AGENT_ORCHESTRATION. Operator-driven GitHub delivery handoff.
import { useId, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { kindLabel, type FeatureKind } from './featureRegistry'
import type { DeliveryProject } from './ProjectDelivery'

type WorkItem = { key?: string; name: string; description: string; kind?: FeatureKind | null }

/** Accepts only an explicit GitHub owner/repository; a project board is not a repository mapping. */
function repository(value: string) {
  const [owner, name, extra] = value.trim().split('/')
  return extra === undefined && /^[A-Za-z0-9-]{1,39}$/.test(owner) && /^[A-Za-z0-9_.-]{1,100}$/.test(name ?? '')
    && name !== '.' && name !== '..' ? `${owner}/${name}` : null
}

/** Supports simple branch names, including slash-separated names, without enabling Git commands. */
function branch(value: string) {
  return value.length <= 100 && /^[A-Za-z0-9][A-Za-z0-9_-]*(?:\/[A-Za-z0-9][A-Za-z0-9_-]*)*$/.test(value)
}

/** Prepares reviewable GitHub and Cline handoffs. Only GitHub can confirm creation or publication. */
export function IssueDelivery({ item, projectId, designUrl, showNextStep = false }: { item: WorkItem; projectId: string; designUrl?: string; showNextStep?: boolean }) {
  const id = useId()
  const settings = useQueryClient().getQueryData<DeliveryProject>(['project', projectId])
  const [target, setTarget] = useState(settings?.gitHubRepository ?? '')
  const [issueNumber, setIssueNumber] = useState('')
  const [base, setBase] = useState('')
  const [head, setHead] = useState('')
  const [reviewed, setReviewed] = useState(false)
  const [pullNumber, setPullNumber] = useState('')
  const [showExistingPr, setShowExistingPr] = useState(false)
  const repo = repository(target)
  const repoUrl = repo ? `https://github.com/${repo}` : null
  const issueUrl = repoUrl && /^[1-9][0-9]{0,9}$/.test(issueNumber) ? `${repoUrl}/issues/${issueNumber}` : null
  const compareUrl = repoUrl && issueUrl && reviewed && branch(base) && branch(head) && base !== head
    ? `${repoUrl}/compare/${encodeURIComponent(base)}...${encodeURIComponent(head)}?expand=1` : null
  const pullUrl = repoUrl && /^[1-9][0-9]{0,9}$/.test(pullNumber) ? `${repoUrl}/pull/${pullNumber}` : null
  const issueBody = `${kindLabel(item.kind)}${item.key ? ` · ${item.key}` : ''}\n\n${item.description || 'Confirm the scope and acceptance criteria before implementation.'}${designUrl ? `\n\nDesign reference: ${designUrl}` : ''}`
  const newIssueUrl = repoUrl ? `${repoUrl}/issues/new?${new URLSearchParams({ title: item.name, body: issueBody })}` : null

  return <>
    {showNextStep && newIssueUrl ? <p className="chat-delivery-next"><a className="button button-secondary" href={newIssueUrl} target="_blank" rel="noreferrer">Review new issue on GitHub</a></p> : null}
    <details className="form-divider">
    <summary>Issue → code → draft PR (manual)</summary>
    <p className="secondary">Use an authorized GitHub repository. This handoff prepares text and links; Prism cannot verify that an issue, branch or PR exists.</p>
    <div className="form-field"><label htmlFor={`${id}-repo`}>Target repository</label>
      <input id={`${id}-repo`} value={target} maxLength={140} placeholder="owner/repo" autoComplete="off" spellCheck={false}
        onChange={(event) => { setTarget(event.target.value); setIssueNumber(''); setBase(''); setHead(''); setPullNumber(''); setReviewed(false) }} /></div>
    <ol className="compact-list">
      <li><strong>Create the issue in GitHub</strong>
        <div className="form-field"><label htmlFor={`${id}-title`}>Issue title</label><input id={`${id}-title`} value={item.name} readOnly /></div>
        <div className="form-field"><label htmlFor={`${id}-issue-body`}>Issue body</label><textarea id={`${id}-issue-body`} value={issueBody} readOnly rows={4} /></div>
        {newIssueUrl && !showNextStep ? <p><a className="text-link" href={newIssueUrl} target="_blank" rel="noreferrer">Review new issue on GitHub</a></p> : null}
        <div className="form-field"><label htmlFor={`${id}-issue`}>Created issue number</label>
          <small>After creating the issue on GitHub, enter its number here.</small>
          <input id={`${id}-issue`} value={issueNumber} inputMode="numeric" maxLength={10} disabled={!repoUrl}
            onChange={(event) => { setIssueNumber(event.target.value); setReviewed(false) }} /></div>
        {issueUrl ? <p><a className="text-link" href={issueUrl} target="_blank" rel="noreferrer">Open issue #{issueNumber} on GitHub</a></p> : null}
      </li>
      {issueUrl ? <><li><strong>Implement and check the change</strong>
        <div className="form-field"><label htmlFor={`${id}-task`}>Coding task</label>
          <textarea id={`${id}-task`} rows={5} readOnly value={`Repository: ${repo}\nIssue: ${issueUrl}\n\n${item.name}\n\n${issueBody}\n\nWork on a separate branch. Review the diff and run the repository checks before publishing. Report the checks you ran and any failures.`} />
        </div>
      </li>
      <li><strong>Review the branch and open a draft PR</strong>
        <div className="form-field"><label htmlFor={`${id}-base`}>Base branch</label><input id={`${id}-base`} value={base} maxLength={100}
            onChange={(event) => { setBase(event.target.value); setReviewed(false) }} /></div>
          <div className="form-field"><label htmlFor={`${id}-head`}>Published branch</label><input id={`${id}-head`} value={head} maxLength={100}
            onChange={(event) => { setHead(event.target.value); setReviewed(false) }} /></div>
          <div className="form-field"><label className="check-row"><input type="checkbox" checked={reviewed} onChange={(event) => setReviewed(event.target.checked)} /> I reviewed the diff and the check results for these branches</label></div>
          {compareUrl ? <>
            <p><a className="text-link" href={compareUrl} target="_blank" rel="noreferrer">Open branch comparison on GitHub</a></p>
            <p>Select <strong>Create draft pull request</strong> on GitHub. Add <code>Refs #{issueNumber}</code> and your check results to the description.</p>
          </> : <p>Enter two different branch names and confirm the review to open the comparison.</p>}
      </li></> : null}
    </ol>
    <details className="form-divider" onToggle={event => setShowExistingPr(event.currentTarget.open)}>
      <summary>Already have a pull request?</summary>
      {showExistingPr ? <>
        <div className="form-field"><label htmlFor={`${id}-pull`}>Pull request number</label>
          <input id={`${id}-pull`} value={pullNumber} inputMode="numeric" maxLength={10} disabled={!repoUrl}
            onChange={event => setPullNumber(event.target.value)} /></div>
        {pullUrl ? <a className="text-link" href={pullUrl} target="_blank" rel="noreferrer">Review PR #{pullNumber} on GitHub</a> : null}
      </> : null}
    </details>
  </details>
  </>
}
