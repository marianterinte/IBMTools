// Spec: 03_UI_UX_SPEC and feature-delivery-poc/02. Presentation of recorded stages, failures and tested revisions.
import type { Delivery } from './featureDeliveryApi'

export const deliveryStatusLabels: Record<string, string> = {
  Queued: 'Queued', Implementing: 'Preparing the workspace', PreparingTask: 'Preparing the GitHub task', StartingTask: 'Moving the task to In Progress',
  WritingCode: 'Implementing the change', RecoveringEdit: 'Retrying with a different edit format', FixingChecks: 'Fixing the failed checks', CheckingStructure: 'Checking source structure', TestingApi: 'Running BA (Backend) checks', TestingWeb: 'Running FE (Frontend) checks', SavingCommit: 'Saving the verified commit',
  CheckingProjectSpecs: 'Checking Project Specs',
  ReadyToPublish: 'Ready to publish', Publishing: 'Checking the approved changes', PushingBranch: 'Publishing the branch',
  ConfirmingIssue: 'Verifying the GitHub issue', OpeningPullRequest: 'Opening or verifying the PR', SyncingBoard: 'Updating the project board',
  BoardUpdating: 'Updating the project board',
  Published: 'PR published', PublishPartial: 'Publication incomplete', PublishUnknown: 'Publication unconfirmed',
  Blocked: 'Implementation blocked', Interrupted: 'Run interrupted', NeedsNewPlan: 'Needs a fresh plan',
  Legacy: 'Earlier chat delivery',
}
export const backendChecks = 'BA (Backend) checks'
export const frontendChecks = 'FE (Frontend) checks'
export const implementationSteps = ['Prepare', 'Implement', backendChecks, frontendChecks, 'Save commit']
export const publicationSteps = ['Verify', 'Push branch', 'Confirm issue', 'Open PR']
export const implementationStep: Record<string, number> = { WritingCode: 1, RecoveringEdit: 1, FixingChecks: 1, CheckingStructure: 1, TestingApi: 2, TestingWeb: 3, SavingCommit: 4 }

/** The runner enters FE only after BA passes, and saves the commit only after both pass. */
export function implementationChecks(run: NonNullable<Delivery['evidence']>['run']) {
  const ba = run.status === 'Passed' || ['TestingWeb', 'SavingCommit'].includes(run.failedStage ?? '')
  const fe = run.status === 'Passed' || run.failedStage === 'SavingCommit'
  const notPassed = run.status === 'ChecksFailed' ? 'Failed' : 'Not confirmed'
  const backend = ba ? 'Passed' : run.failedStage === 'TestingApi' ? notPassed : null
  const frontend = fe ? 'Passed' : run.failedStage === 'TestingWeb' ? notPassed : run.failedStage === 'TestingApi' ? 'Not run' : null
  return { backend, frontend }
}

/** Summarizes the first failing Node test, including for runs saved before stage tracking. */
export function summarizeFailure(run: NonNullable<Delivery['evidence']>['run']) {
  const lines = run.output?.split(/\r?\n/) ?? []
  const failureIndex = lines.findIndex(line => /^\s*test at\s+.+:\d+:\d+\s*$/.test(line))
  const frontendTests = failureIndex !== -1 || lines.some(line => /^\s*> node --test\s*$/.test(line))
  const stage = run.failedStage ?? (frontendTests || run.message.startsWith('The React') ? 'TestingWeb'
    : run.message.startsWith('The .NET') ? 'TestingApi' : undefined)
  const label = stage === 'TestingWeb' ? (frontendTests ? 'FE (Frontend) tests' : frontendChecks)
    : stage === 'TestingApi' ? backendChecks : stage ? deliveryStatusLabels[stage] : undefined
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
  if (delivery.revisionPendingPublication || !pull || pull.merged || !['Published', 'PublishPartial'].includes(delivery.state)
    || evidence?.run.status !== 'Passed' || evidence.run.commit !== pull.head || !evidence.diff) return null
  return { number: pull.number, repository: delivery.repository, base: delivery.base, head: pull.head, diff: evidence.diff }
}
