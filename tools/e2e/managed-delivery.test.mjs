// ADR-42. Real Chrome, PostgreSQL, Git and Podman; GitHub and IBM are synthetic.
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5082'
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

function postResponse(page, path) {
  return page.waitForResponse(item => new URL(item.url()).pathname === path && item.request().method() === 'POST', { timeout: 210_000 })
}

function git(directory, ...args) {
  return execFileSync(process.env.PRISM_MANAGED_GIT, ['-C', directory, ...args], { encoding: 'utf8' }).trim()
}

async function signIn(page, user, password) {
  await page.goto('/projects')
  await page.getByLabel('Email', { exact: true }).fill(`${user}@prism.demo`)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
}

async function createFromApi(page, slug) {
  const response = await request(page, '/api/v1/projects', 'POST', { name: slug, slug, backendStack: '.NET', frontendStack: 'React',
    initializeStarter: true, operation: crypto.randomUUID(), setup: { gitHubOwner: 'prism-fixture' } })
  assert.equal(response.status, 201, response.data?.title)
  return response.data
}

async function verifiedRuntime(page, id, commit) {
  const path = `/api/v1/projects/${id}/app-preview`
  const end = Date.now() + 150_000
  let status
  while (Date.now() < end) {
    status = (await request(page, path)).data
    if (status?.state === 'Ready' || status?.state === 'Failed') break
    await new Promise(resolve => setTimeout(resolve, 1200))
  }
  assert.equal(status?.state, 'Ready', status?.message)
  assert.equal(status.revision, commit)
  assert.match(status.url, /^http:\/\/127\.0\.0\.1:\d+\/$/)
  return status.url
}

/** Wait for the fixture's background stop before its API process exits. */
async function stopPreview(page, projectId) {
  const path = `/api/v1/projects/${projectId}/app-preview`
  const deadline = Date.now() + 35_000
  let stopAccepted = false
  let state
  while (Date.now() < deadline) {
    const status = await request(page, path)
    assert.equal(status.status, 200, 'Could not read fixture preview state during cleanup.')
    state = status.data?.state
    if (state === 'Stopped') return
    if (!stopAccepted && !['Starting', 'StartingPodman', 'Stopping'].includes(state)) {
      const stop = await request(page, `${path}/stop`, 'POST')
      assert.ok(stop.status === 202 || stop.status === 409, 'Could not stop the fixture preview.')
      stopAccepted = stop.status === 202
    }
    await new Promise(resolve => setTimeout(resolve, 500))
  }
  assert.fail(`Fixture preview ${projectId} did not reach Stopped (last state: ${state}).`)
}

test('create and resume managed delivery without publishing a feature before review', { skip: !enabled, timeout: 480_000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  const page = await browser.newPage({ baseURL: origin })
  const previewProjects = new Set()
  let scenarioPassed = false
  try {
    // Preserve the real consent cookie, callback and return routing; never navigate to real GitHub.
    await page.route('https://github.com/login/oauth/authorize?**', route => {
      const redirect = new URL(route.request().url())
      assert.equal(redirect.searchParams.get('client_id'), 'managed-fixture-client')
      assert.equal(redirect.searchParams.get('redirect_uri'), `${origin}/oauth/mcp/github`)
      return route.fulfill({ status: 302, headers: { location: `${origin}/oauth/mcp/github?code=fixture-consent&state=${redirect.searchParams.get('state')}` } })
    })
    await signIn(page, 'manager', process.env.PRISM_RULE_MANAGER)
    await page.getByRole('button', { name: 'New project', exact: true }).click()
    let dialog = page.getByRole('dialog')
    await dialog.getByLabel('Project name').fill('Managed Catalog')
    await dialog.getByLabel('Backend', { exact: true }).selectOption('.NET')
    await dialog.getByLabel('Frontend', { exact: true }).selectOption('React')
    await dialog.getByRole('switch', { name: 'Initialize starter app' }).check()
    await dialog.getByRole('button', { name: 'Continue to integrations' }).click()
    await dialog.getByRole('switch', { name: 'Create private GitHub repo and board', exact: true }).click()
    await dialog.getByRole('button', { name: 'Authorize GitHub setup', exact: true }).click()
    await page.waitForURL('**/projects?new=1&repositoryAuth=connected')
    dialog = page.getByRole('dialog')
    const created = postResponse(page, '/api/v1/projects')
    await dialog.getByRole('button', { name: 'Create project', exact: true }).click()
    const creation = await created
    assert.equal(creation.status(), 201)
    const project = await creation.json()
    const api = `/api/v1/projects/${project.id}`
    const remote = join(scope, 'remotes', 'managed-catalog.git')
    const store = join(scope, 'workspaces', project.id.replaceAll('-', ''))
    assert.equal(project.gitHubRepository, 'prism-fixture/managed-catalog')
    assert.equal(project.integrations.find(item => item.provider === 'GitHubBoard')?.state, 'Created')
    previewProjects.add(project.id)
    const ready = dialog.getByRole('link', { name: 'New feature', exact: true })
    try { await ready.waitFor({ timeout: 200_000 }) }
    catch (error) { throw new Error(`Project result: ${await dialog.innerText()}`, { cause: error }) }
    const baseline = git(remote, 'rev-parse', 'main')
    assert.equal((await request(page, api)).data.deliverySetup.commit, baseline)
    assert.equal(git(remote, 'show', 'main:README.md'), '# Fixture README\n\nPreserve me.')
    assert.match(git(remote, 'ls-tree', '-r', '--name-only', 'main'), /api\/Program.cs[\s\S]+web\/src\/main.jsx/)
    assert.equal(git(remote, 'rev-list', '--count', 'main'), '2')
    const config = await readFile(join(store, '.git', 'config'), 'utf8')
    assert.doesNotMatch(config, /extraheader|fixture-only|credential|remote/i)

    const branches = await request(page, `${api}/code/repository/branches`)
    assert.equal(branches.data.status, 'Ready')
    assert.equal(branches.data.defaultBranch, 'main')
    const tree = await request(page, `${api}/code/repository?branch=main`)
    assert.equal(tree.data.snapshot.commit, baseline)
    assert.ok(tree.data.snapshot.files.some(file => file.path === 'api/Program.cs'))
    const file = await request(page, `${api}/code/repository?branch=main&commit=${baseline}&path=README.md`)
    assert.match(file.data.snapshot.excerpts[0].text, /Preserve me/)
    const rules = (await request(page, `${api}/code/rules`)).data
    assert.deepEqual(rules.presets, ['clean-code', 'layered', 'compatibility', 'review'])
    assert.match(rules.instructions, /focused tests/)

    const url = await verifiedRuntime(page, project.id, baseline)
    const live = await browser.newPage()
    try {
      await live.goto(url)
      await live.getByRole('heading', { name: 'Bun venit la: Managed Catalog' }).waitFor()
      await live.getByText('API-ul .NET răspunde', { exact: true }).waitFor()
    } finally { await live.close() }
    t.diagnostic(`Prism setup, README preservation and health verified on ${baseline.slice(0, 12)}.`)

    await ready.click()
    await page.getByLabel('Describe the feature').fill('Replace the starter paragraph with Catalog preview is ready. Leave the API health and heading unchanged.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    const draft = postResponse(page, `${api}/feature-plans`)
    await page.getByRole('button', { name: 'Review plan', exact: true }).click()
    const plan = await draft
    assert.equal(plan.status(), 200, (await plan.json()).title)
    assert.equal((await plan.json()).base, baseline)
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')
    await page.getByRole('button', { name: 'Start implementation', exact: true }).click()
    await page.waitForURL(/\/features\/[a-f0-9-]{36}\?tab=delivery$/)
    const feature = new URL(page.url()).pathname.split('/').at(-1)
    const deliveryPath = `${api}/features/${feature}/delivery`
    let delivery
    const end = Date.now() + 100_000
    while (Date.now() < end) {
      delivery = (await request(page, deliveryPath)).data
      if (['ReadyToPublish', 'Blocked', 'Interrupted', 'NeedsNewPlan'].includes(delivery?.state)) break
      await new Promise(resolve => setTimeout(resolve, 1000))
    }
    assert.equal(delivery?.state, 'ReadyToPublish', JSON.stringify(delivery?.evidence?.run))
    assert.equal(delivery.evidence.run.status, 'Passed')
    assert.equal(delivery.publication, null)
    const head = delivery.evidence.run.commit
    assert.equal(git(store, 'show', '-s', '--format=%P', head), baseline)
    assert.match(delivery.evidence.diff, /Catalog preview is ready/)
    assert.equal((await request(page, `${deliveryPath}/publish`, 'POST', { approved: false, base: baseline, head })).status, 400)
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')
    t.diagnostic(`First approved implementation tested on ${head.slice(0, 12)}; no feature ref or publication.`)

    const earlier = await createFromApi(page, 'managed-resume')
    const old = `/projects/${earlier.id}`
    const oldApi = `/api/v1${old}`
    previewProjects.add(earlier.id)
    await page.goto(`${old}/features/design`)
    await page.getByLabel('Feature name').fill('Existing catalog brief')
    await page.getByLabel('Specification', { exact: true }).fill('Preserve this earlier specification while completing the delivery setup.')
    await page.getByLabel('Acceptance criteria', { exact: false }).fill('The saved brief remains visible.\nThe original feature identity does not change.')
    await page.getByRole('button', { name: 'Save feature', exact: true }).click()
    await page.waitForURL(/\/features\/[a-f0-9-]{36}$/)
    const existing = new URL(page.url()).pathname
    await page.getByRole('link', { name: 'Implement feature', exact: true }).click()
    await page.getByRole('link', { name: 'Open delivery setup' }).click()
    await request(page, '/api/v1/mcp/github/disconnect', 'POST')
    await page.getByRole('button', { name: 'Resume setup', exact: true }).click()
    await page.getByRole('button', { name: 'Authorize GitHub repository access' }).click()
    await page.waitForURL(`**${old}/details?repositoryAuth=connected`)
    const resumed = postResponse(page, `${oldApi}/setup/delivery`)
    await page.getByRole('button', { name: 'Resume setup', exact: true }).click()
    const result = await (await resumed).json()
    assert.equal(result.status, 'CodePublished', result.message)
    await verifiedRuntime(page, earlier.id, result.commit)
    await page.goto(existing)
    await page.getByRole('heading', { name: 'Existing catalog brief', exact: true }).waitFor()
    const fresh = (await request(page, oldApi)).data
    const repeated = await request(page, `${oldApi}/setup/delivery`, 'POST', { approved: true, version: fresh.version, repository: earlier.gitHubRepository })
    assert.equal(repeated.data.commit, result.commit)
    assert.equal(git(join(scope, 'remotes', 'managed-resume.git'), 'rev-list', '--count', 'main'), '2')

    const changed = await createFromApi(page, 'managed-changed')
    const changedRemote = join(scope, 'remotes', 'managed-changed.git')
    const original = git(changedRemote, 'rev-parse', 'main')
    const setup = { approved: true, version: changed.version, repository: changed.gitHubRepository }
    assert.equal((await request(page, `/api/v1/projects/${changed.id}/setup/delivery`, 'POST', { ...setup, repository: earlier.gitHubRepository })).status, 409)
    const refused = await request(page, `/api/v1/projects/${changed.id}/setup/delivery`, 'POST', setup)
    assert.equal(refused.data.status, 'RepositoryChanged', refused.data.message)
    assert.equal(git(changedRemote, 'rev-parse', 'main'), original)
    t.diagnostic('Renewed missing authorization through OAuth callback, preserved the existing brief, recovered without another commit, and refused mismatched and non-README targets.')
    scenarioPassed = true
  } finally {
    try {
      const cleanup = await Promise.allSettled([...previewProjects].map(id => stopPreview(page, id)))
      const failures = cleanup.filter(result => result.status === 'rejected').map(result => result.reason)
      for (const error of failures) t.diagnostic(`Fixture preview cleanup: ${error.message}`)
      if (scenarioPassed && failures.length) throw new AggregateError(failures, 'Could not stop all fixture previews.')
    } finally {
      await browser.close()
    }
  }
})
