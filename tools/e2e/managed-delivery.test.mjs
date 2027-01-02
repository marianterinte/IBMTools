// Contract: docs/runner-gestionat.md and docs/livrare.md. Real Chrome, PostgreSQL, Git and Podman with synthetic providers.
import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = process.env.PRISM_MANAGED_ORIGIN ?? 'https://localhost:5082'
const scope = process.env.PRISM_MANAGED_STORAGE
const enabled = process.env.PRISM_MANAGED_DISPOSABLE === '1' && Boolean(scope)
const penpotJourney = process.env.PRISM_MANAGED_PENPOT === '1'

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

async function openBoardOnlySession(page, projectId) {
  assert.equal((await request(page, '/api/v1/mcp/github/disconnect', 'POST')).status, 200)
  const board = await request(page, '/api/v1/mcp/github/connect', 'POST', { projectId })
  assert.equal(board.status, 200)
  await page.goto(board.data.authorizationUrl)
  assert.equal((await request(page, '/api/v1/mcp/github/status')).data.connected, true)
}

async function verifySuggestions(page, projectId, baseline) {
  const features = `/projects/${projectId}/features`
  const path = `/api/v1/projects/${projectId}/feature-suggestions`
  const initial = await request(page, path)
  assert.equal(initial.status, 200, initial.data?.title)
  assert.equal(initial.data.batch, null)
  await page.goto(features)
  await page.getByRole('link', { name: 'New feature', exact: true }).click()
  await page.getByRole('link', { name: 'Suggested features', exact: true }).click()
  assert.equal(await page.getByLabel('Focus area (optional)').count(), 0)
  const prepared = postResponse(page, `${path}/context`)
  await page.getByRole('button', { name: 'Initialize context', exact: true }).click()
  const context = await (await prepared).json()
  assert.ok(context.contextId, JSON.stringify(context))
  assert.equal(context.envelope.coverage.commit, baseline)
  assert.equal(context.envelope.coverage.branch, 'main')
  assert.ok(context.envelope.facts.some(item => item.kind === 'repository-ui'))
  assert.equal((await request(page, path)).data.batch, null)
  const rejectedConsent = await request(page, `${path}/generate`, 'POST', { contextId: context.contextId, requestId: randomUUID(), allowIbm: false })
  assert.equal(rejectedConsent.status, 400)
  const generating = postResponse(page, `${path}/generate`)
  await page.getByRole('button', { name: 'Generate suggested features', exact: true }).click()
  const response = await generating
  assert.equal(response.status(), 200, (await response.json()).title)
  const generation = await response.json()
  assert.equal((await request(page, `${path}/generate`, 'POST', {
    ...response.request().postDataJSON(), requestId: generation.id,
  })).data.stage, 'Complete')
  const explore = page.getByRole('region', { name: 'To explore', exact: true })
  const product = explore.getByRole('button', { name: 'Product details', exact: true })
  await product.waitFor()
  await page.reload()
  await product.waitFor()
  await page.getByRole('button', { name: 'Generate suggested features', exact: true }).waitFor()
  assert.equal((await request(page, `${path}/context`)).data.context.contextId, context.contextId)
  const refresh = postResponse(page, `${path}/context`)
  await page.getByRole('button', { name: 'Refresh context', exact: true }).click()
  const refreshed = await (await refresh).json()
  assert.ok(refreshed.contextId && refreshed.contextId !== context.contextId)
  assert.equal((await request(page, path)).data.batch.id, generation.id)
  assert.equal(await page.getByRole('heading', { name: 'Duplicate product details', exact: true }).count(), 0)
  assert.equal(await page.getByRole('heading', { name: 'Invented evidence', exact: true }).count(), 0)
  const batch = (await request(page, path)).data.batch
  assert.equal(batch.cards.length, 4)
  assert.equal(batch.rejected, 1)
  assert.equal(batch.filtered, 1)
  await explore.getByRole('button', { name: 'Remove a product', exact: true }).waitFor()
  const card = batch.cards[0]
  const disposition = `${path}/${card.id}/disposition`
  await product.click()
  const review = page.getByRole('dialog', { name: 'Product details' })
  await review.getByRole('heading', { name: 'Acceptance criteria' }).waitFor()
  await review.getByRole('heading', { name: 'Why this suggestion?' }).waitFor()
  await page.keyboard.press('Escape')
  assert.equal(await product.evaluate(element => element === document.activeElement), true)
  await product.click()
  await review.getByRole('button', { name: 'Dismiss', exact: true }).click()
  await product.waitFor({ state: 'hidden' })
  await page.getByLabel('Show dismissed (1)').check()
  await page.getByRole('region', { name: 'Dismissed' }).getByRole('button', { name: 'Product details' }).click()
  assert.equal((await request(page, disposition, 'PUT', { expectedRevision: 0, dismissed: false })).status, 409)
  await review.getByRole('button', { name: 'Restore', exact: true }).click()
  await product.click()
  await review.getByRole('button', { name: 'Edit specification', exact: true }).click()
  await review.getByLabel('Feature name').fill('Catalog product details')
  const editedSpec = 'Show details without losing the current catalog list.'
  await review.getByLabel('Specification', { exact: true }).fill(editedSpec)
  await review.getByRole('button', { name: 'Add criterion', exact: true }).click()
  await review.getByLabel('Criterion 3', { exact: true }).fill('Existing products stay visible.')
  const adoption = `${path}/${card.id}/adopt`
  const saving = postResponse(page, adoption)
  await review.getByRole('button', { name: 'Save & implement feature', exact: true }).click()
  const saved = await saving
  const detail = await saved.json()
  assert.equal(saved.status(), 201, detail.title)
  assert.equal((await request(page, adoption, 'POST', saved.request().postDataJSON())).data.featureId, detail.featureId)
  await page.waitForURL(`**${features}/new?brief=${detail.featureId}&design=suggestion`)
  await page.reload()
  await page.getByRole('heading', { name: 'Design · Specification' }).waitFor()
  assert.equal(await page.getByLabel('Feature name', { exact: true }).inputValue(), 'Catalog product details')
  assert.equal(await page.getByLabel('Specification', { exact: true }).inputValue(), editedSpec)
  assert.match(await page.getByLabel('Acceptance criteria').inputValue(), /Existing products stay visible\./)
  const delivery = await request(page, `/api/v1${features}/${detail.featureId}/delivery`)
  assert.equal(delivery.data.state, 'BriefSaved')
  assert.equal(delivery.data.hasDesign, false)
  assert.equal(delivery.data.proposal.title, 'Catalog product details')
  assert.equal(delivery.data.proposal.acceptanceCriteria[2], 'Existing products stay visible.')
  assert.equal(delivery.data.publication, null)
  const designUrl = `http://127.0.0.1:9001/#/workspace?file-id=${randomUUID()}&page-id=${randomUUID()}`
  const attachBody = { requestId: randomUUID(), featureId: detail.featureId, expectedRevision: delivery.data.updatedAt, attachSuggestionDesign: true,
    title: delivery.data.proposal.title, description: delivery.data.proposal.description, criteria: delivery.data.proposal.acceptanceCriteria,
    designProvider: 'PenpotLocal', designUrl }
  const attachPath = `/api/v1/projects/${projectId}/feature-briefs`
  assert.equal((await request(page, attachPath, 'POST', { ...attachBody, description: 'Changed brief' })).status, 409)
  await page.getByRole('button', { name: 'Next', exact: true }).click()
  await page.getByRole('button', { name: 'Next', exact: true }).click()
  await page.getByLabel('Design option').selectOption('existing')
  await page.getByLabel('Design link', { exact: true }).fill(designUrl)
  const attaching = postResponse(page, attachPath)
  await page.getByRole('button', { name: 'Save design', exact: true }).click()
  const attached = await attaching
  assert.equal(attached.status(), 200, (await attached.json()).title)
  assert.equal((await attached.json()).featureId, detail.featureId)
  assert.equal((await request(page, attachPath, 'POST', attached.request().postDataJSON())).data.featureId, detail.featureId)
  const reviewPlan = page.getByRole('button', { name: 'Review plan', exact: true })
  await reviewPlan.click({ timeout: 60_000 })
  await page.getByRole('heading', { name: 'Review your plan', exact: true }).waitFor()
  assert.equal(await page.getByLabel('Feature name', { exact: true }).inputValue(), 'Catalog product details')
  assert.equal(await page.getByLabel('Criterion 3', { exact: true }).inputValue(), 'Existing products stay visible.')
  await page.getByRole('button', { name: 'Start implementation', exact: true }).waitFor()
  assert.equal((await request(page, `/api/v1${features}/${detail.featureId}/delivery`)).data.state, 'BriefSaved')
  assert.equal((await request(page, `/api/v1${features}/${detail.featureId}/delivery`)).data.hasDesign, true)

  const retained = await request(page, `${path}/context`, 'POST', { focus: 'provider failure', includeCode: false })
  assert.ok(retained.data.contextId, retained.data.title)
  assert.equal((await request(page, `${path}/generate`, 'POST', { contextId: retained.data.contextId, requestId: randomUUID(), allowIbm: true })).status, 429)
  assert.equal((await request(page, path)).data.batch.id, batch.id)

  const registryProject = process.env.PRISM_RULE_PROJECT
  const registryPath = `/api/v1/projects/${registryProject}/feature-suggestions`
  assert.equal((await request(page, `/api/v1/projects/${registryProject}/features`, 'POST', {
    key: 'reservations-list', name: 'List reservations', description: 'Show existing reservations and their current status.', kind: 'feature',
  })).status, 201)
  const registry = await request(page, `${registryPath}/context`, 'POST', { focus: 'reservations', includeCode: false })
  assert.ok(registry.data.contextId, registry.data.title)
  assert.equal(registry.data.envelope.coverage.codeSources, 0)
  assert.equal((await request(page, `${path}/generate`, 'POST', { contextId: registry.data.contextId, requestId: randomUUID(), allowIbm: true })).status, 409)
  assert.equal((await request(page, `${registryPath}/generate`, 'POST', { contextId: registry.data.contextId, requestId: randomUUID(), allowIbm: true })).status, 200)
  const secondDomain = (await request(page, registryPath)).data.batch
  assert.equal(secondDomain.cards[0].draft.title, 'Cancel a reservation')
  assert.ok(secondDomain.sources.every(source => source.link.startsWith(`/projects/${registryProject}/`)))
  return detail.featureId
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

async function setupPenpot(context, prism) {
  const editor = await context.newPage()
  try {
    await editor.goto('http://127.0.0.1:9001/')
    await editor.getByText('Create an account', { exact: true }).click()
    await editor.getByLabel('Full name').fill('Prism managed delivery E2E')
    await editor.getByLabel('Work email').fill(`prism-journey-${randomUUID()}@example.test`)
    await editor.getByLabel('Password', { exact: false }).fill(`Prism1!${randomUUID()}`)
    await editor.getByRole('button', { name: 'Create an account', exact: true }).click()
    await editor.waitForURL(/screen=dashboard/, { timeout: 25_000 })
    const fixture = await editor.evaluate(async () => {
      async function rpc(command, body) {
        const response = await fetch(`/api/rpc/command/${command}`, { method: 'POST',
          headers: { Accept: 'application/json', 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
        if (!response.ok) throw new Error(`${command}: ${response.status}`)
        return response.json()
      }
      const [team] = await rpc('get-teams', {})
      const { token } = await rpc('create-access-token', { name: 'Prism journey', expiration: '1h' })
      return { teamId: team.id, token }
    })
    assert.equal((await request(prism, '/api/v1/mcp/penpot/credentials', 'PUT', { token: fixture.token })).status, 200)
    return fixture.teamId
  } finally { await editor.close() }
}

async function connectPenpotEditor(editor) {
  await editor.bringToFront()
  await editor.keyboard.press('Control+Alt+p')
  await editor.getByPlaceholder(/write a plugin url/i).fill('http://localhost:4400/manifest.json')
  await editor.getByRole('button', { name: /^install$/i }).click()
  await editor.getByRole('button', { name: /^allow$/i }).click()
  await editor.getByRole('button', { name: /^open$/i }).first().click()
  const plugin = editor.frameLocator('iframe')
  for (let attempt = 0; attempt < 3; attempt++) {
    await plugin.getByRole('button', { name: 'Connect MCP Server', exact: true }).click()
    try { await plugin.locator('#connection-status:not([data-status="idle"])').waitFor({ timeout: 1500 }); break }
    catch (error) { if (attempt === 2 || await plugin.locator('#connection-status').getAttribute('data-status') !== 'idle') throw error }
  }
  await plugin.getByRole('button', { name: 'Disconnect MCP Server', exact: true }).waitFor()
}

async function createFromApi(page, slug) {
  const response = await request(page, '/api/v1/projects', 'POST', { name: slug, slug, backendStack: '.NET', frontendStack: 'React',
    initializeStarter: true, operation: crypto.randomUUID(), setup: { gitHubOwner: 'prism-fixture', gitHubAutoSync: false } })
  assert.equal(response.status, 201, response.data?.title)
  return response.data
}

async function verifiedRuntime(page, id, commit, featureId) {
  const path = `/api/v1/projects/${id}/${featureId ? `features/${featureId}/delivery/branch-preview` : 'app-preview'}`
  const end = Date.now() + 150_000
  let status
  while (Date.now() < end) {
    status = (await request(page, path)).data
    if (status?.state === 'Ready' || status?.state === 'Failed') break
    await new Promise(resolve => setTimeout(resolve, 1200))
  }
  assert.equal(status?.state, 'Ready', status?.message)
  assert.equal(status.revision, commit)
  if (featureId) assert.equal(status.featureId, featureId)
  assert.match(status.url, /^http:\/\/127\.0\.0\.1:\d+\/$/)
  return status.url
}

/** Wait for the fixture's background stop before its API process exits. */
async function stopPreview(page, path) {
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
  assert.fail(`Fixture preview ${path} did not reach Stopped (last state: ${state}).`)
}

test(penpotJourney ? 'New project → new feature → Penpot design → implementation → tested preview'
  : 'create and resume managed delivery and review the exact tested branch in isolation', { skip: !enabled, timeout: 600_000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  const context = await browser.newContext({ baseURL: origin })
  const page = await context.newPage()
  const previews = new Set()
  let scenarioPassed = false
  try {
    // Preserve the real consent cookie, callback and return routing; never navigate to real GitHub.
    await page.route('https://github.com/login/oauth/authorize?**', route => {
      const redirect = new URL(route.request().url())
      assert.equal(redirect.searchParams.get('client_id'), 'managed-fixture-client')
      assert.equal(redirect.searchParams.get('redirect_uri'), `${origin}/oauth/mcp/github`)
      const code = redirect.searchParams.get('scope') === 'read:project' ? 'fixture-board-consent' : 'fixture-consent'
      return route.fulfill({ status: 302, headers: { location: `${origin}/oauth/mcp/github?code=${code}&state=${redirect.searchParams.get('state')}` } })
    })
    await signIn(page, 'manager', process.env.PRISM_RULE_MANAGER)
    const penpotTeam = penpotJourney ? await setupPenpot(context, page) : undefined
    await page.getByRole('button', { name: 'New project', exact: true }).click()
    let dialog = page.getByRole('dialog')
    await dialog.getByLabel('Project name').fill('Managed Catalog')
    assert.equal(await dialog.getByLabel('Backend', { exact: true }).inputValue(), '.NET')
    assert.equal(await dialog.getByLabel('Frontend', { exact: true }).inputValue(), 'React')
    assert.equal(await dialog.getByRole('switch', { name: 'Initialize starter app' }).isChecked(), true)
    await dialog.getByRole('button', { name: 'Continue to integrations' }).click()
    await dialog.getByRole('switch', { name: 'Create private GitHub repo and board', exact: true }).click()
    await dialog.getByRole('switch', { name: 'Automatically sync Prism features to GitHub Projects', exact: true }).uncheck()
    await dialog.getByRole('button', { name: 'Authorize GitHub setup', exact: true }).click()
    await page.waitForURL('**/projects?new=1&repositoryAuth=connected')
    dialog = page.getByRole('dialog')
    assert.equal(await dialog.getByRole('switch', { name: 'Automatically sync Prism features to GitHub Projects', exact: true }).isChecked(), false)
    if (penpotTeam) {
      await dialog.getByRole('switch', { name: 'Create Penpot design space', exact: true }).check()
      await dialog.getByLabel('Penpot team', { exact: true }).selectOption(penpotTeam)
    }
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
    const designFile = project.integrations.find(item => item.provider === 'Penpot')
    previews.add(`${api}/app-preview`)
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

    let url = await verifiedRuntime(page, project.id, baseline)
    const live = await browser.newPage()
    try {
      await live.goto(url)
      await live.getByRole('heading', { name: 'Bun venit la: Managed Catalog' }).waitFor()
      await live.getByText('API-ul .NET răspunde', { exact: true }).waitFor()
    } finally { await live.close() }
    t.diagnostic(`Prism setup, README preservation and health verified on ${baseline.slice(0, 12)}.`)

    let suggestedFeature
    if (!penpotJourney) {
      suggestedFeature = await verifySuggestions(page, project.id, baseline)
      t.diagnostic('Four distinct suggestions survived validation. Save & implement preserved the edited brief across reload, attached design to the same feature and opened plan review before implementation.')
      const previewPath = `/projects/${project.id}/preview`
      const previewApi = `${api}/app-preview`
      await stopPreview(page, previewApi)
      await openBoardOnlySession(page, project.id)
      assert.equal((await request(page, `${previewApi}/start`, 'POST')).data.code, 'RepositoryAuthorization')

      await page.goto(previewPath)
      await page.getByText('A verified GitHub Projects board does not grant repository access.', { exact: false }).waitFor()
      const start = page.getByRole('button', { name: 'Start preview', exact: true })
      assert.equal(await start.isDisabled(), true)
      const refresh = page.waitForResponse(response => new URL(response.url()).pathname === previewApi)
      await page.getByRole('button', { name: 'Check status', exact: true }).click()
      assert.equal((await (await refresh).json()).repositoryAuthorizationRequired, true)
      await page.getByRole('button', { name: 'Authorize GitHub repository access', exact: true }).click()
      await page.waitForURL(`**${previewPath}?repositoryAuth=connected&previewAction=start`)
      await page.getByText('Repository access confirmed. Select Start preview to continue.', { exact: true }).waitFor()
      assert.equal((await request(page, previewApi)).data.state, 'Stopped')
      assert.equal((await request(page, '/api/v1/mcp/github/status')).data.connected, true)
      const starting = postResponse(page, `${previewApi}/start`)
      await start.click()
      assert.equal((await starting).status(), 202)
      url = await verifiedRuntime(page, project.id, baseline)
      const liveLink = page.getByRole('link', { name: 'View live', exact: true })
      await liveLink.waitFor()
      assert.equal(await liveLink.getAttribute('href'), url)
      t.diagnostic('With GitHub Projects connected but repository access missing, App preview offered reauthorization after refresh, returned from OAuth, and started the real pod on the verified commit.')
    }

    if (penpotJourney) await ready.click()
    else await page.goto(`/projects/${project.id}/features/new`)
    await page.getByLabel('Describe the feature').fill('Replace the starter paragraph with Catalog preview is ready. Leave the API health and heading unchanged.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    let savedFeature
    let frameUrl
    let editor
    if (penpotJourney) {
      const title = 'Catalog welcome from Penpot'
      assert.equal(designFile?.state, 'Created')
      const file = new URL(designFile.canvasUrl)
      await page.getByLabel('Feature name', { exact: true }).fill(title)
      await page.getByLabel('Acceptance criteria').fill('The page displays Catalog preview is ready.\nThe .NET health endpoint keeps working.')
      await page.getByRole('button', { name: 'Next', exact: true }).click()
      await page.getByRole('button', { name: 'Next', exact: true }).click()
      await page.getByLabel('Design option').selectOption('penpot-ai')
      await page.getByText('The editor can stay closed.', { exact: false }).waitFor()
      const generated = postResponse(page, `${api}/feature-briefs/generate`)
      await page.getByRole('button', { name: 'Generate visual draft with IBM', exact: true }).click()
      const generation = await generated
      assert.equal(generation.status(), 200, (await generation.json()).title)
      await page.getByRole('img', { name: 'Proposed Penpot frame' }).getByText('Catalog preview is ready.').waitFor()
      const savedFrame = postResponse(page, `${api}/feature-briefs/penpot`)
      assert.equal(page.context().pages().length, 1, 'Save with the Penpot editor closed.')
      await page.getByRole('button', { name: 'Save this preview in Penpot', exact: true }).click()
      const frame = await savedFrame
      const frameData = await frame.json()
      assert.equal(frame.status(), 200, frameData.title)
      assert.equal(frame.request().postDataJSON().direct, true)
      frameUrl = frameData.url
      assert.equal(new URL(frameUrl).searchParams.get('file-id'), file.searchParams.get('file-id'))
      assert.equal(new URL(frameUrl).searchParams.get('board-id'), frameData.frameId)
      await page.getByRole('button', { name: 'Save design', exact: true }).click()
      const saveBrief = postResponse(page, `${api}/feature-briefs`)
      await page.getByRole('button', { name: 'Save and prepare implementation', exact: true }).click()
      const brief = await saveBrief
      const briefData = await brief.json()
      assert.equal(brief.status(), 201, briefData.title)
      assert.equal(brief.request().postDataJSON().designOperationId, frameData.designOperationId)
      savedFeature = briefData.featureId
      await page.waitForURL(`**/features/new?brief=${savedFeature}`)
      await page.reload()
      const useDesign = page.getByRole('switch', { name: 'Use the reviewed Penpot design in code' })
      await useDesign.waitFor()
      assert.equal(await useDesign.isChecked(), true)
      const openFrame = page.getByRole('link', { name: 'Open frame in Penpot', exact: true })
      assert.equal(await openFrame.getAttribute('href'), frameUrl)
      const popup = page.waitForEvent('popup')
      await openFrame.click()
      editor = await popup
      await editor.waitForURL(url => url.searchParams.get('board-id') === frameData.frameId)
      await editor.getByText(title, { exact: true }).first().waitFor()
      await connectPenpotEditor(editor)
      await page.bringToFront()
      t.diagnostic('Saved the generated frame directly with the editor closed, then reopened its exact link for implementation review.')
    } else {
      await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    }
    const draft = postResponse(page, savedFeature ? `${api}/features/${savedFeature}/implementation-plan` : `${api}/feature-plans`)
    await page.getByRole('button', { name: 'Review plan', exact: true }).click()
    const plan = await draft
    assert.equal(plan.status(), 200, (await plan.json()).title)
    assert.equal((await plan.json()).base, baseline)
    assert.equal((await plan.json()).reactModules, true)
    assert.equal((await plan.json()).managedCodeStandard, true)
    if (savedFeature) {
      assert.deepEqual(plan.request().postDataJSON(), { usePenpot: true, penpotUrl: frameUrl })
      const design = (await plan.json()).designContext
      assert.equal(design.url, frameUrl)
      assert.ok(design.design.layers.some(layer => layer.name === 'Catalog preview is ready.'))
      await editor.close()
    }
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')
    await page.getByRole('button', { name: 'Start implementation', exact: true }).click()
    await page.waitForURL(/\/features\/[a-f0-9-]{36}\?tab=delivery$/)
    const feature = new URL(page.url()).pathname.split('/').at(-1)
    if (savedFeature) assert.equal(feature, savedFeature)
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
    assert.match(git(store, 'show', `${head}:web/src/main.jsx`), /import App from '\.\/App\.jsx'/)
    assert.match(git(store, 'show', `${head}:web/src/pages/HomePage.jsx`), /<CatalogWelcome \/>/)
    assert.match(git(store, 'show', `${head}:web/src/components/CatalogWelcome.jsx`), /Catalog preview is ready/)
    assert.match(git(store, 'show', `${head}:web/src/components/CatalogWelcome.jsx`), /import '\.\/CatalogWelcome\.css'/)
    assert.match(git(store, 'show', `${head}:web/src/components/CatalogWelcome.css`), /\.catalog-home/)
    assert.equal((await request(page, `${deliveryPath}/publish`, 'POST', { approved: false, base: baseline, head })).status, 400)
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')
    const branch = `refs/heads/${delivery.evidence.run.branch}`
    const review = `${deliveryPath}/branch-preview`
    previews.add(review)
    assert.equal((await request(page, `${review}/start`, 'POST', { head: baseline })).status, 409)
    git(store, 'update-ref', branch, baseline, head)
    try {
      assert.equal((await request(page, `${review}/start`, 'POST', { head })).status, 409)
    } finally { git(store, 'update-ref', branch, head, baseline) }
    assert.equal((await request(page, `${review}/start`, 'POST', { head })).status, 202)
    const reviewUrl = await verifiedRuntime(page, project.id, head, feature)
    assert.notEqual(reviewUrl, url)
    const reviewPage = await browser.newPage()
    try {
      await reviewPage.goto(reviewUrl)
      await reviewPage.getByText('Catalog preview is ready.', { exact: true }).waitFor()
    } finally { await reviewPage.close() }
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')
    assert.equal((await request(page, deliveryPath)).data.publication, null)
    assert.equal(await verifiedRuntime(page, project.id, baseline), url)
    await stopPreview(page, review)
    if (penpotJourney) {
      t.diagnostic(`The approved feature reached ReadyToPublish on ${head}; Chrome verified the implemented text in its Podman branch preview.`)
      scenarioPassed = true
      return
    }

    // Losing the repo grant while Projects still works must be recoverable inside the review dialog.
    const featurePath = `/projects/${project.id}/features/${feature}`
    const connections = `/projects/${project.id}/connections?settings=1&provider=github`
    await openBoardOnlySession(page, project.id)
    await page.goto(`${featurePath}?tab=delivery`)
    const openReview = page.getByRole('button', { name: 'Review changes and publish', exact: true })
    const codeReview = page.getByRole('dialog', { name: 'Review tested changes' })
    const push = codeReview.getByRole('button', { name: 'Push changes and open PR', exact: true })
    await openReview.click()
    const rejected = postResponse(page, `${deliveryPath}/publish`)
    await push.click()
    const denied = await rejected
    assert.equal(denied.status(), 409)
    assert.equal((await denied.json()).code, 'RepositoryAuthorization')
    await codeReview.getByRole('button', { name: 'Authorize GitHub repository access', exact: true }).click()
    await page.waitForURL(`**${featurePath}?tab=delivery&repositoryAuth=connected`)
    await page.getByText('Repository access confirmed. Reopen the review', { exact: false }).waitFor()
    assert.equal((await request(page, deliveryPath)).data.evidence.run.commit, head)
    assert.equal((await request(page, deliveryPath)).data.publication, null)
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')

    await openBoardOnlySession(page, project.id)
    await page.goto(connections)
    const repositoryAccess = page.getByRole('region', { name: 'Private repository access' })
    await repositoryAccess.getByRole('button', { name: 'Authorize GitHub repository access', exact: true }).click()
    await page.waitForURL(`**${connections}&repositoryAuth=connected`)
    await repositoryAccess.getByText('Repository access confirmed.', { exact: false }).waitFor()
    assert.equal((await request(page, '/api/v1/mcp/github/status')).data.connected, true)

    await page.getByRole('link', { name: 'Back to project', exact: true }).click()
    await page.waitForURL(`**${featurePath}?tab=delivery`)
    const specsPath = `${api}/specs`
    const specsReview = `${deliveryPath}/specs-review`
    const publishReview = { approved: true, base: baseline, head }
    const document = { goal: 'Keep the catalog and its API usable.', reason: 'Record the existing catalog behavior.', rules: [
      { title: 'Keep the existing catalog response', behavior: 'Existing products stay visible after a change.', kind: 'apiContains', path: '/api/health', contains: 'existing-product-fixture' },
      { title: 'Preserve the catalog layout', behavior: 'Existing content remains readable in its original layout.', kind: 'manual' },
    ] }
    const approve = (revision, doc) => request(page, specsPath, 'PUT', { expectedRevision: revision, document: doc })
    assert.equal((await approve(0, document)).status, 200)
    assert.equal((await approve(0, document)).status, 409)
    const check = revision => request(page, specsReview, 'POST', { head, expectedRevision: revision, confirmedManual: false })
    const blocked = await check(1)
    assert.equal(blocked.status, 200, blocked.data?.title)
    assert.equal(blocked.data.automaticPassed, false)
    assert.equal(blocked.data.results[0].status, 'Failed')
    const refusedPublish = await request(page, `${deliveryPath}/publish`, 'POST', publishReview)
    assert.equal(refusedPublish.status, 409)
    assert.match(refusedPublish.data.title, /Required Project Specs checks/)
    assert.equal(git(remote, 'for-each-ref', '--format=%(refname)', 'refs/heads'), 'refs/heads/main')
    const corrected = { ...document, reason: 'Verify the actual baseline health response.', rules: [
      { ...document.rules[0], title: 'Preserve health response', behavior: 'The API still answers healthy.', contains: '"status":"ok"' }, document.rules[1],
    ] }
    assert.equal((await approve(1, corrected)).status, 200)
    assert.equal((await check(1)).status, 409)
    const verifiedSpecs = await check(2)
    assert.equal(verifiedSpecs.data.automaticPassed, true, JSON.stringify(verifiedSpecs.data))
    assert.equal((await request(page, `${deliveryPath}/publish`, 'POST', publishReview)).status, 409)
    await page.reload()
    await page.getByLabel('I verified the listed behaviors on this commit.').check()
    const confirmingSpecs = postResponse(page, specsReview)
    await page.getByRole('button', { name: 'Record manual review', exact: true }).click()
    assert.equal((await confirmingSpecs).status(), 200)
    assert.deepEqual((await request(page, specsPath)).data.revisions.map(item => item.revision), [2, 1])
    await openReview.click()
    const submitting = postResponse(page, `${deliveryPath}/publish`)
    await push.click()
    const response = await submitting
    const published = { status: response.status(), data: await response.json() }
    assert.equal(published.status, 200, JSON.stringify(published.data))
    assert.equal(published.data.state, 'Published', published.data.publication?.message)
    t.diagnostic('Recovered repository access from the blocked review and Connectivity without replaying publication. The explicit retry published the original tested head.')
    const { number } = published.data.publication.pullRequest
    assert.equal((await approve(2, { ...corrected, reason: 'Require a fresh review of the same head.' })).status, 200)
    const refusedMerge = await request(page, `${deliveryPath}/merge`, 'POST', { ...publishReview, number })
    assert.equal(refusedMerge.status, 409)
    assert.match(refusedMerge.data.title, /Project Specs changed/)
    assert.equal(git(remote, 'rev-parse', 'main'), baseline)
    assert.equal((await check(3)).data.automaticPassed, true)
    t.diagnostic('Project Specs blocked publication on a failed API rule or missing manual review, and blocked merge when the spec revision changed.')
    assert.equal((await request(page, `${review}/start`, 'POST', { head })).status, 409)
    assert.equal((await request(page, `${review}/start`, 'POST', { number: number + 1, head })).status, 409)
    assert.equal((await request(page, `${review}/start`, 'POST', { number, head })).status, 202)
    await verifiedRuntime(page, project.id, head, feature)
    git(remote, 'update-ref', branch, baseline, head)
    try {
      assert.equal((await request(page, `${review}/start`, 'POST', { number, head })).status, 409)
      assert.equal((await request(page, review)).data.revision, head)
    } finally { git(remote, 'update-ref', branch, head, baseline) }
    assert.equal(await verifiedRuntime(page, project.id, baseline), url)
    assert.equal(git(remote, 'rev-parse', 'main'), baseline)
    t.diagnostic(`Local and linked PR previews served ${head.slice(0, 12)} on a separate port; wrong, moved and unlinked heads were refused.`)

    const sharePath = `${api}/features/${feature}/brief-publication`
    const shareReview = await request(page, sharePath)
    assert.equal(shareReview.status, 200)
    assert.equal(shareReview.data.approval?.operation, 'VerifyAndLink', shareReview.data.reason)
    assert.equal(shareReview.data.approval.issueUrl, published.data.publication.issueUrl)
    const shared = await request(page, sharePath, 'POST', { approved: true, review: shareReview.data.approval })
    assert.equal(shared.status, 200, shared.data?.title)
    assert.ok(shared.data.publication.boardUrl, shared.data.publication.message)
    assert.equal(shared.data.publication.issueUrl, published.data.publication.issueUrl)
    assert.equal(shared.data.publication.pullRequest.number, number)
    assert.equal(shared.data.evidence.run.commit, head)
    assert.equal(shared.data.state, 'Published')

    // Model a fast-forward on the synthetic provider. The next plan must read existing modules on main.
    git(remote, 'update-ref', 'refs/heads/main', head, baseline)
    const followUp = await request(page, `${api}/feature-plans`, 'POST', { allowIbm: true, request: 'Adjust the catalog welcome copy.' })
    assert.equal(followUp.status, 200, followUp.data?.title)
    assert.equal(followUp.data.base, head)
    assert.ok(followUp.data.files.includes('web/src/components/CatalogWelcome.jsx'))
    assert.equal(followUp.data.specsRevision, 3)
    const suggestedPlan = await request(page, `${api}/features/${suggestedFeature}/implementation-plan`, 'POST', { usePenpot: false })
    assert.equal(suggestedPlan.status, 200, suggestedPlan.data?.title)
    assert.equal(suggestedPlan.data.specsRevision, followUp.data.specsRevision)
    assert.equal(suggestedPlan.data.base, head)
    t.diagnostic('Manual and suggestion-derived plans pinned the same Project Specs revision on the same source commit.')

    const earlier = await createFromApi(page, 'managed-resume')
    const old = `/projects/${earlier.id}`
    const oldApi = `/api/v1${old}`
    const wrongProjectReview = `${oldApi}/features/${feature}/delivery/branch-preview`
    assert.equal((await request(page, wrongProjectReview)).status, 404)
    assert.equal((await request(page, `${wrongProjectReview}/start`, 'POST', { number, head })).status, 404)
    previews.add(`${oldApi}/app-preview`)
    await page.goto(`${old}/features/design`)
    await page.getByLabel('Feature name').fill('Existing catalog brief')
    await page.getByLabel('Specification', { exact: true }).fill('Preserve this earlier specification while completing the delivery setup.')
    await page.getByLabel('Acceptance criteria', { exact: false }).fill('The saved brief remains visible.\nThe original feature identity does not change.')
    await page.getByRole('button', { name: 'Save feature', exact: true }).click()
    await page.waitForURL(/\/features\/[a-f0-9-]{36}$/)
    const existing = new URL(page.url()).pathname
    const boardReview = page.getByRole('dialog', { name: 'Review GitHub publication', exact: true })
    await boardReview.getByRole('button', { name: 'Close', exact: true }).click()
    await boardReview.waitFor({ state: 'hidden' })
    const earlierBrief = (await request(page, `/api/v1${existing}/delivery`)).data
    assert.equal(earlierBrief.state, 'BriefSaved')
    assert.equal(earlierBrief.publication, null)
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
    await page.getByRole('link', { name: 'Implement feature', exact: true }).click()
    await page.getByText('Setup is ready. Select Review plan to prepare the plan for this saved feature.').waitFor()
    assert.equal((await request(page, `/api/v1${existing}/delivery`)).data.state, 'BriefSaved')
    const fresh = (await request(page, oldApi)).data
    const repeated = await request(page, `${oldApi}/setup/delivery`, 'POST', { approved: true, version: fresh.version, repository: earlier.gitHubRepository })
    assert.equal(repeated.data.commit, result.commit)
    assert.equal(git(join(scope, 'remotes', 'managed-resume.git'), 'rev-list', '--count', 'main'), '2')

    const local = await request(page, `${oldApi}/features`, 'POST', { name: 'Review catalog copy', key: 'review-catalog-copy', description: 'Check the catalog card text.' })
    assert.equal(local.status, 201)
    const localShare = `${oldApi}/features/${local.data.id}/brief-publication`
    const localReview = (await request(page, localShare)).data
    assert.equal(localReview.approval?.operation, 'CreateAndLink', localReview.reason)
    const localPublished = await request(page, localShare, 'POST', { approved: true, review: localReview.approval })
    assert.equal(localPublished.status, 200, localPublished.data?.title)
    assert.equal(localPublished.data.state, 'BriefPublished', localPublished.data.publication.message)
    assert.ok(localPublished.data.publication.boardUrl)
    assert.equal(localPublished.data.publication.pullRequest, null)
    assert.equal((await request(page, localShare)).data.approval.operation, 'VerifyAndLink')
    const tracker = (await request(page, `${oldApi}/tracker`)).data.active
    const importPath = `${oldApi}/tracker/${tracker.version}/board/import`
    const imported = await request(page, importPath, 'POST')
    assert.equal(imported.status, 200, imported.data?.title)
    assert.deepEqual(imported.data, { imported: 1, linked: 1, skipped: 0, truncated: false })
    assert.deepEqual((await request(page, importPath, 'POST')).data, { imported: 0, linked: 0, skipped: 0, truncated: false })
    const importedBoard = (await request(page, `${oldApi}/tracker/${tracker.version}/board/read`, 'POST')).data.board
    assert.equal(importedBoard.items.find(card => card.id === '1001').linkedFeatureId, local.data.id)
    const external = importedBoard.items.find(card => card.id === '1002')
    assert.ok(external.linkedFeatureId)
    assert.equal((await request(page, `${oldApi}/features/${external.linkedFeatureId}`)).data.name, 'Created in GitHub')
    t.diagnostic('Published a plain Prism feature to its board and attached an existing delivery issue without changing its PR or tested commit.')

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
      const cleanup = await Promise.allSettled([...previews].map(path => stopPreview(page, path)))
      const failures = cleanup.filter(result => result.status === 'rejected').map(result => result.reason)
      for (const error of failures) t.diagnostic(`Fixture preview cleanup: ${error.message}`)
      if (scenarioPassed && failures.length) throw new AggregateError(failures, 'Could not stop all fixture previews.')
    } finally {
      await browser.close()
    }
  }
})
