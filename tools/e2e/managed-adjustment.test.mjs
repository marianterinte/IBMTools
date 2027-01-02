// ADR-08. Exercise explicit local revision, failed-feedback recovery, and publication on the same synthetic PR.
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { join } from 'node:path'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = process.env.PRISM_MANAGED_ORIGIN ?? 'https://localhost:5082'
const scope = process.env.PRISM_MANAGED_STORAGE
const enabled = process.env.PRISM_MANAGED_DISPOSABLE === '1' && Boolean(scope)

function request(page, path, method = 'GET', body) {
  return page.evaluate(async ({ path, method, body }) => {
    const response = await fetch(path, { method, cache: 'no-store', ...(body ? {
      headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
    } : {}) })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, { path, method, body })
}

function git(directory, ...args) {
  return execFileSync(process.env.PRISM_MANAGED_GIT, ['-C', directory, ...args], { encoding: 'utf8' }).trim()
}

async function waitForDelivery(page, path, expected) {
  const deadline = Date.now() + 110_000
  let delivery
  while (Date.now() < deadline) {
    const response = await request(page, path)
    assert.equal(response.status, 200, response.data?.title)
    delivery = response.data
    if (['ReadyToPublish', 'Blocked', 'Interrupted', 'NeedsNewPlan'].includes(delivery.state)) break
    await new Promise(resolve => setTimeout(resolve, 600))
  }
  assert.equal(delivery?.state, expected, JSON.stringify(delivery?.evidence?.run))
  return delivery
}

test('adjust a managed delivery locally, recover from failed feedback, then update the same open PR', { skip: !enabled, timeout: 600_000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  const page = await browser.newPage({ baseURL: origin })
  let previewPath
  let passed = false
  try {
    await page.route('https://github.com/login/oauth/authorize?**', route => {
      const oauth = new URL(route.request().url())
      return route.fulfill({ status: 302, headers: { location: `${origin}/oauth/mcp/github?code=fixture-consent&state=${oauth.searchParams.get('state')}` } })
    })
    await page.goto('/projects')
    await page.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
    await page.getByLabel('Password', { exact: true }).fill(process.env.PRISM_RULE_MANAGER)
    await page.getByRole('button', { name: 'Sign in' }).click()
    await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
    // The disposable server shares a workstation grant with the earlier managed-preview scenario.
    await request(page, '/api/v1/mcp/github/disconnect', 'POST')
    await page.getByRole('button', { name: 'New project', exact: true }).click()
    let dialog = page.getByRole('dialog')
    await dialog.getByLabel('Project name').fill('Managed Adjustment')
    await dialog.getByLabel('Backend', { exact: true }).selectOption('.NET')
    await dialog.getByLabel('Frontend', { exact: true }).selectOption('React')
    await dialog.getByRole('switch', { name: 'Initialize starter app' }).check()
    await dialog.getByRole('button', { name: 'Continue to integrations' }).click()
    await dialog.getByRole('switch', { name: 'Create private GitHub repo and board', exact: true }).click()
    await dialog.getByRole('switch', { name: 'Automatically sync Prism features to GitHub Projects', exact: true }).uncheck()
    await dialog.getByRole('button', { name: 'Authorize GitHub setup', exact: true }).click()
    await page.waitForURL('**/projects?new=1&repositoryAuth=connected')
    dialog = page.getByRole('dialog')
    const created = page.waitForResponse(response => new URL(response.url()).pathname === '/api/v1/projects'
      && response.request().method() === 'POST', { timeout: 210_000 })
    await dialog.getByRole('button', { name: 'Create project', exact: true }).click()
    const creation = await created
    assert.equal(creation.status(), 201)
    const project = await creation.json()
    const api = `/api/v1/projects/${project.id}`
    previewPath = `${api}/app-preview`
    const remote = join(scope, 'remotes', 'managed-adjustment.git')
    const store = join(scope, 'workspaces', project.id.replaceAll('-', ''))
    const ready = dialog.getByRole('link', { name: 'New feature', exact: true })
    await ready.waitFor({ timeout: 200_000 })
    const base = git(remote, 'rev-parse', 'main')
    const remoteRefs = () => git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads')
    await ready.click()
    await page.getByLabel('Describe the feature').fill('Replace the starter paragraph with Catalog preview is ready. Keep the API health and heading unchanged.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    await page.getByRole('button', { name: 'Review plan', exact: true }).click()
    await page.getByRole('heading', { name: 'Review your plan', exact: true }).waitFor()
    await page.getByRole('button', { name: 'Start implementation', exact: true }).click()
    await page.waitForURL(/\/features\/[a-f0-9-]{36}\?tab=delivery$/)
    const featureId = new URL(page.url()).pathname.split('/').at(-1)
    const path = `${api}/features/${featureId}/delivery`
    const original = await waitForDelivery(page, path, 'ReadyToPublish')
    const originalHead = original.evidence.run.commit
    const revise = (head, feedback, approved = true) => request(page, `${path}/adjust`, 'POST', { approved, base, head, feedback })
    const publish = (head, approved = true) => request(page, `${path}/publish`, 'POST', { approved, base, head })
    const checkQueue = async (head, feedback) => {
      const response = await revise(head, feedback)
      assert.equal(response.status, 202, response.data?.title)
      assert.equal(response.data.featureId, featureId)
    }

    assert.equal(original.canRequestRevision, true)
    assert.equal((await revise(originalHead, 'Make the confirmation visually prominent.', false)).status, 400)
    assert.equal((await revise(base, 'Make the confirmation visually prominent.')).status, 409)
    await checkQueue(originalHead, 'Fixture: reject a non-source file.')
    const rejected = await waitForDelivery(page, path, 'Blocked')
    assert.equal(rejected.evidence.run.diagnostic.code, 'UnsupportedFile')
    assert.equal(remoteRefs(), 'refs/heads/main')
    for (const [feedback, diagnostic] of [
      ['Fixture: embed the feature stylesheet.', /imported CSS file/],
      ['Fixture: put two components in one file.', /into their own files/],
      ['Fixture: put new UI in the entry point.', /web\/src\/main\.jsx/],
      ['Fixture: put a new route in Program.cs.', /api\/Program\.cs/],
    ]) {
      await checkQueue(originalHead, feedback)
      const blocked = await waitForDelivery(page, path, 'Blocked')
      assert.equal(blocked.evidence.run.failedStage, 'CheckingStructure')
      assert.equal(blocked.evidence.run.diagnostic.code, 'CodeStructure')
      assert.match(blocked.evidence.run.diagnostic.detail, diagnostic)
      assert.equal(blocked.evidence.run.commit ?? null, null)
    }
    assert.equal(remoteRefs(), 'refs/heads/main')
    await checkQueue(originalHead, 'Expose the catalog status through a separate endpoint module.')
    const backend = await waitForDelivery(page, path, 'ReadyToPublish')
    const backendHead = backend.evidence.run.commit
    assert.match(git(store, 'show', `${backendHead}:api/Program.cs`), /app\.MapCatalogEndpoints\(\)/)
    assert.match(git(store, 'show', `${backendHead}:api/Endpoints/CatalogEndpoints.cs`), /MapGet\("\/api\/catalog"/)
    await checkQueue(backendHead, 'Fixture: fail the adjusted React build.')
    const failed = await waitForDelivery(page, path, 'Blocked')
    assert.equal(failed.evidence.run.status, 'ChecksFailed')
    assert.equal(failed.canReplaceRevision, true)
    assert.equal(failed.revisionFromHead, backendHead)
    assert.equal((await publish(backendHead)).status, 409)
    assert.equal(remoteRefs(), 'refs/heads/main')

    await checkQueue(backendHead, 'Make the confirmation visually prominent.')
    const local = await waitForDelivery(page, path, 'ReadyToPublish')
    const localHead = local.evidence.run.commit
    assert.equal(local.revisionPendingPublication, true)
    assert.match(local.evidence.diff, /<strong>Catalog preview is ready\.<\/strong>/)
    assert.equal(git(store, 'show', '-s', '--format=%P', localHead), backendHead)
    assert.equal((await publish(backendHead)).status, 409)
    assert.equal(remoteRefs(), 'refs/heads/main')
    const tracker = (await request(page, `${api}/tracker`)).data.active
    const board = await request(page, `${api}/tracker/${tracker.version}/board/read`, 'POST')
    assert.equal(board.status, 200)
    const existing = board.data.board.items.find(card => card.id === '1002')
    assert.ok(existing?.linkProof)
    assert.equal((await request(page, `${api}/board-links`, 'POST', { cardProof: existing.linkProof, featureId })).status, 200)
    const firstPublication = await publish(localHead)
    assert.equal(firstPublication.status, 200, firstPublication.data?.title)
    assert.equal(firstPublication.data.state, 'Published', JSON.stringify(firstPublication.data.publication))
    const pull = firstPublication.data.publication.pullRequest
    assert.equal(pull.head, localHead)
    assert.equal(firstPublication.data.publication.issueUrl, existing.url)

    await checkQueue(localHead, 'Move the prominent confirmation into a footer.')
    const revised = await waitForDelivery(page, path, 'ReadyToPublish')
    const revisedHead = revised.evidence.run.commit
    assert.equal(git(store, 'show', '-s', '--format=%P', revisedHead), localHead)
    assert.match(revised.evidence.diff, /<footer><strong>Catalog preview is ready\.<\/strong><\/footer>/)
    assert.match(git(store, 'show', `${revisedHead}:web/src/components/CatalogWelcome.jsx`), /<CatalogFooter \/>/)
    assert.match(git(store, 'show', `${revisedHead}:web/src/components/CatalogFooter.jsx`), /<footer>/)
    assert.equal(revised.revisionPendingPublication, true)
    assert.equal(revised.publication.pullRequest.number, pull.number)
    assert.equal(revised.publication.pullRequest.head, localHead)
    assert.equal((await request(page, `${path}/pull/read`, 'POST')).data.pull.head, localHead)
    assert.equal((await request(page, `${path}/merge`, 'POST', { approved: true, base, head: localHead, number: pull.number })).status, 409)
    assert.equal((await request(page, `${path}/merge`, 'POST', { approved: true, base, head: revisedHead, number: pull.number })).status, 409)
    assert.equal((await publish(revisedHead, false)).status, 400)
    assert.equal(git(remote, 'rev-parse', local.branch), localHead)

    const final = await publish(revisedHead)
    assert.equal(final.status, 200, final.data?.title)
    assert.equal(final.data.state, 'Published', JSON.stringify(final.data.publication))
    assert.equal(final.data.revisionPendingPublication, false)
    assert.deepEqual(final.data.publication.pullRequest, { ...pull, head: revisedHead })
    assert.equal(final.data.publication.issueUrl, firstPublication.data.publication.issueUrl)
    assert.equal(git(remote, 'rev-parse', local.branch), revisedHead)
    assert.equal(git(remote, 'rev-parse', 'main'), base)
    t.diagnostic(`Verified failed-feedback recovery and same-PR fast-forward from ${localHead.slice(0, 12)} to ${revisedHead.slice(0, 12)}.`)

    const contract = await request(page, `${api}/specs`, 'PUT', { expectedRevision: 0, document: {
      goal: 'Keep the current catalog response when implementing an adjustment.', reason: 'Protect an observed API response.', rules: [
        { title: 'Keep the existing catalog response', behavior: 'The existing catalog API response remains available.',
          kind: 'apiContains', path: '/api/catalog', contains: '"status":"ready"' },
      ],
    } })
    assert.equal(contract.status, 200, contract.data?.title)
    const protectedHead = await request(page, `${path}/specs-review`, 'POST', { head: revisedHead, expectedRevision: 1, confirmedManual: false })
    assert.equal(protectedHead.status, 200, protectedHead.data?.title)
    assert.equal(protectedHead.data.results[0].status, 'Passed')
    await checkQueue(revisedHead, 'Fixture: remove an existing catalog entry.')
    const regression = await waitForDelivery(page, path, 'ReadyToPublish')
    const regressionHead = regression.evidence.run.commit
    assert.equal(regression.evidence.run.status, 'Passed', 'The ordinary build and smoke checks should not catch this regression.')
    assert.equal(regression.evidence.specs.head, regressionHead)
    assert.equal(regression.evidence.specs.results[0].status, 'Failed')
    const blockedRegression = await publish(regressionHead)
    assert.equal(blockedRegression.status, 409)
    assert.match(blockedRegression.data.title, /Required Project Specs checks/)
    assert.equal(git(remote, 'rev-parse', local.branch), revisedHead)
    t.diagnostic('A real API behavior passed on the previous tested head. Its removal passed the build but failed Project Specs and could not update the PR.')
    passed = true
  } finally {
    try {
      if (previewPath) await stopPreview(page, previewPath)
    } catch (error) {
      if (passed) throw error
      t.diagnostic(`Disposable preview cleanup: ${error.message}`)
    } finally { await browser.close() }
  }
})

/** Cleans up only the app preview started by this disposable project's setup. */
async function stopPreview(page, path) {
  const deadline = Date.now() + 35_000
  let status
  while (Date.now() < deadline) {
    status = (await request(page, path)).data
    if (status?.state === 'Stopped') return
    if (status && !['Starting', 'StartingPodman', 'Stopping'].includes(status.state)) await request(page, `${path}/stop`, 'POST')
    await new Promise(resolve => setTimeout(resolve, 600))
  }
  assert.fail(`Disposable app preview did not stop: ${status?.state ?? 'unavailable'}`)
}
