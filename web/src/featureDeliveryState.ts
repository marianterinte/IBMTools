// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Presentation of recorded stages, failures and tested revisions.
import type { Delivery } from './featureDeliveryApi'

export const deliveryStatusLabels: Record<string, string> = {
  Queued: 'Queued', Implementing: 'Preparing the workspace', PreparingTask: 'Preparing the GitHub task', StartingTask: 'Moving the task to In Progress',
  WritingCode: 'Implementing the change', RecoveringEdit: 'Retrying with a different edit format', FixingChecks: 'Fixing the failed checks', TestingApi: 'Building and testing the API', TestingWeb: 'Building and testing React', SavingCommit: 'Saving the verified commit',
  ReadyToPublish: 'Ready to publish', Publishing: 'Checking the approved changes', PushingBranch: 'Publishing the branch',
  ConfirmingIssue: 'Verifying the GitHub issue', OpeningPullRequest: 'Opening or verifying the PR', SyncingBoard: 'Updating the project board',
  BoardUpdating: 'Updating the project board',
  Published: 'PR published', PublishPartial: 'Publication incomplete', PublishUnknown: 'Publication unconfirmed',
  Blocked: 'Implementation blocked', Interrupted: 'Run interrupted', NeedsNewPlan: 'Needs a fresh plan',
  Legacy: 'Earlier chat delivery',
}
export const implementationSteps = ['Prepare', 'Implement', 'API checks', 'React checks', 'Save commit']
export const publicationSteps = ['Verify', 'Push branch', 'Confirm issue', 'Open PR']
export const implementationStep: Record<string, number> = { WritingCode: 1, RecoveringEdit: 1, FixingChecks: 1, TestingApi: 2, TestingWeb: 3, SavingCommit: 4 }

/** Summarizes the first failing Node test, including for runs saved before stage tracking. */
export function summarizeFailure(run: NonNullable<Delivery['evidence']>['run']) {
  const lines = run.output?.split(/\r?\n/) ?? []
  const failureIndex = lines.findIndex(line => /^\s*test at\s+.+:\d+:\d+\s*$/.test(line))
  const frontendTests = failureIndex !== -1 || lines.some(line => /^\s*> node --test\s*$/.test(line))
  const stage = run.failedStage ?? (frontendTests || run.message.startsWith('The React') ? 'TestingWeb'
    : run.message.startsWith('The .NET') ? 'TestingApi' : undefined)
  const label = stage === 'TestingWeb' ? (frontendTests ? 'Frontend tests' : 'React build and checks')
    : stage === 'TestingApi' ? '.NET build and API checks' : stage ? deliveryStatusLabels[stage] : undefined
  if (failureIndex === -1) return { label }

  const location = lines[failureIndex].trim().slice('test at '.length)
  // Node prefixes test names with a reporter glyph that can differ between terminals.
  const test = lines[failureIndex + 1]?.trim().replace(/^[^\p{L}\p{N}]+/u, '').replace(/\s+\([\d.]+ms\)$/, '')
  const details: string[] = []
  for (const line of lines.slice(failureIndex + 2, failureIndex + 22)) {
    if (/^\s*(?:at\s|test at\s)/.test(line)) break
    details.push(line)
  }
  return { label, location, test, excerpt: details.join('\n').trim() }
}

/** Pins the tested diff and GitHub target shown in the merge confirmation. */
export function mergeTarget(delivery: Delivery) {
  const pull = delivery.publication?.pullRequest
  const { evidence } = delivery
  if (!pull || pull.merged || !['Published', 'PublishPartial'].includes(delivery.state)
    || evidence?.run.status !== 'Passed' || evidence.run.commit !== pull.head || !evidence.diff) return null
  return { number: pull.number, repository: delivery.repository, base: delivery.base, head: pull.head, diff: evidence.diff }
}
