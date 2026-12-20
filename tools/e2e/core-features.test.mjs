import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5082'
const project = process.env.PRISM_CORE_PROJECT
const fixture = process.env.PRISM_CORE_DISPOSABLE === '1'
const demoOnly = process.env.PRISM_CORE_DEMO_ONLY === '1'
const demoFeature = process.env.PRISM_CORE_DEMO_FEATURE
const root = `/projects/${project}`
const apiRoot = `/api/v1${root}`
const repo = 'marianterinte/DishRating'

async function api(page, path, method = 'GET', body) {
  return page.evaluate(async ({ path, method, body }) => {
    const response = await fetch(path, { method, cache: 'no-store',
      ...(body === undefined ? {} : { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) }) })
    return { status: response.status, data: await response.json().catch(() => null) }
  }, { path, method, body })
}

async function signIn(browser, role) {
  const page = await browser.newPage({ baseURL: origin })
  page.setDefaultTimeout(18000)
  await page.goto('/projects')
  await page.getByLabel('Email', { exact: true }).fill(`${role}@prism.demo`)
  try { await page.getByLabel('Password', { exact: true }).fill(process.env[`PRISM_CORE_${role.toUpperCase()}`]) }
  catch { throw new Error(`Isolated ${role} login could not be filled.`) }
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
  return page
}

async function configure(page) {
  const current = await api(page, apiRoot)
  assert.equal(current.status, 200)
  if (current.data.gitHubRepository === repo) return
  const saved = await api(page, `${apiRoot}/delivery-settings`, 'PUT', { expectedVersion: current.data.version,
    backendStack: '.NET', frontendStack: 'React', gitHubRepository: repo })
  assert.equal(saved.status, 200, saved.data?.title)
}

test('Design feature and New feature: saved briefs, approval boundaries and canvas recovery', { skip: !project || !fixture || demoOnly, timeout: 190000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await signIn(browser, 'manager')
    const dev = await signIn(browser, 'developer')
    const prefix = randomUUID().slice(0, 8)
    const brief = { requestId: randomUUID(), title: `Core brief ${prefix}`, description: 'Show the featured menu on the first screen.', criteria: ['Menu is visible'] }
    let savedId

    await t.test('invalid design URL and unsupported criteria create no record; save replay returns the same feature', async () => {
      const before = await api(page, `${apiRoot}/features`)
      assert.equal((await api(page, `${apiRoot}/feature-briefs`, 'POST', { ...brief, criteria: Array(5).fill('Visible') })).status, 400)
      assert.equal((await api(page, `${apiRoot}/feature-briefs`, 'POST', { ...brief, designProvider: 'Figma', designUrl: 'https://example.com/not-a-design' })).status, 400)
      assert.deepEqual((await api(page, `${apiRoot}/features`)).data, before.data)
      const saved = await api(page, `${apiRoot}/feature-briefs`, 'POST', brief)
      assert.equal(saved.status, 201)
      savedId = saved.data.featureId
      assert.deepEqual(await api(page, `${apiRoot}/feature-briefs`, 'POST', brief), { status: 200, data: saved.data })
      assert.equal((await api(page, `${apiRoot}/feature-briefs`, 'POST', { ...brief, title: 'Changed scope' })).status, 409)
    })

    await t.test('create a brief in Chrome without a canvas; retain acceptance criteria after reload', async () => {
      await page.goto(`${root}/features/design`)
      await page.getByLabel('Feature name', { exact: true }).fill(`Manual brief ${prefix}`)
      await page.getByLabel('Specification', { exact: true }).fill(brief.description)
      await page.getByLabel('Acceptance criteria').fill(brief.criteria[0])
      await page.getByRole('button', { name: 'Save designed feature' }).click()
      await page.waitForURL(url => /\/features\/[0-9a-f-]{36}$/i.test(url.pathname))
      await page.reload()
      const delivery = await api(page, `/api/v1${new URL(page.url()).pathname}/delivery`)
      assert.equal(delivery.data.state, 'BriefSaved')
      assert.deepEqual(delivery.data.proposal.acceptanceCriteria, brief.criteria)
      assert.equal(delivery.data.hasDesign, false)
    })

    await t.test('New feature local fallback persists the Chrome draft and opens a local record', async () => {
      await page.goto(`${root}/features/new`)
      const request = page.getByLabel('Describe the feature')
      await request.fill('Store an offline draft of the menu layout.')
      await page.reload()
      assert.equal(await request.inputValue(), 'Store an offline draft of the menu layout.')
      await page.getByRole('button', { name: 'Save local record', exact: true }).click()
      const dialog = page.getByRole('dialog')
      await dialog.getByLabel(/name/i).fill(`Offline feature ${prefix}`)
      await dialog.getByLabel('Key', { exact: true }).fill(`offline-${prefix}`)
      await dialog.getByRole('button', { name: /save|create/i }).click()
      await page.waitForURL(url => /\/features\/[0-9a-f-]{36}$/i.test(url.pathname))
      const item = await api(page, `/api/v1${new URL(page.url()).pathname}`)
      assert.equal(item.data.name, `Offline feature ${prefix}`)
    })

    await t.test('consent, stale revision, missing plan and Developer writes rejected by the real API', async () => {
      const feature = `${apiRoot}/features/${savedId}`
      const row = (await api(page, feature)).data
      const delivery = await api(page, `${feature}/delivery`)
      assert.equal((await api(page, `${apiRoot}/feature-plans`, 'POST', { request: 'No consent', allowIbm: false })).status, 400)
      assert.equal((await api(page, `${apiRoot}/feature-plans/${randomUUID()}/execute`, 'POST', { approved: false })).status, 400)
      assert.equal((await api(page, `${feature}/visual-design/generate`, 'POST', { provider: 'PenpotLocal', allowIbm: true,
        version: row.version + 1, lifecycleRevision: row.lifecycleRevision ?? 0 })).status, 409)
      assert.equal((await api(dev, `${feature}/visual-design/destination`, 'POST', { provider: 'PenpotLocal' })).status, 403)
      assert.equal((await api(dev, `${apiRoot}/feature-briefs`, 'POST', { ...brief, requestId: randomUUID() })).status, 403)
      assert.deepEqual(await api(page, `${feature}/delivery`), delivery)
    })

    await t.test('saved design: simulated Figma confirmation, lost response, reload, Penpot regeneration and full screen', async () => {
      const feature = `${apiRoot}/features/${savedId}`
      const row = (await api(page, feature)).data
      const delivery = await api(page, `${feature}/delivery`)
      const figma = 'https://www.figma.com/design/ABCDEFGHIJKLMNOPQRSTUVWXYZ?node-id=1-2'
      const penpot = `http://127.0.0.1:9001/?file-id=${randomUUID()}&page-id=${randomUUID()}`
      const layout = { width: 480, height: 360, background: '#ffffff', layers: [{ kind: 'text', x: 12, y: 12,
        width: 180, height: 40, color: '#000000', text: 'Menu fixture', fontSize: 24 }] }
      let visual = { version: row.version, lifecycleRevision: row.lifecycleRevision ?? 0 }
      const writes = []
      await page.route(`**${feature}/visual-design`, route => route.fulfill({ json: visual }))
      await page.route(`**${feature}/visual-design/destination`, route => {
        const { provider } = route.request().postDataJSON()
        return route.fulfill({ json: { status: 'Ready', url: provider === 'Figma' ? figma : penpot,
          pageId: provider === 'Figma' ? '1:2' : new URL(penpot).searchParams.get('page-id'), name: 'Temporary test page' } })
      })
      await page.route(`**${feature}/visual-design/generate`, route => route.fulfill({ json: layout }))
      await page.route(`**${feature}/visual-design/create`, route => {
        const command = route.request().postDataJSON()
        writes.push(command)
        if (writes.length === 1) return route.fulfill({ status: 409, json: { title: 'Fixture lost receipt' } })
        const frame = command.provider === 'Figma' ? { provider: 'Figma', url: figma.replace('1-2', '3-4') }
          : { provider: 'PenpotLocal', url: `${penpot}&board-id=${randomUUID()}` }
        visual = { ...visual, operation: command.operation, frame, layout }
        return route.fulfill({ json: frame })
      })
      await page.goto(`${root}/features/${savedId}?tab=design`)
      await page.getByLabel('Design provider').selectOption('Figma')
      await page.getByLabel('Figma Design file URL').fill(figma)
      await page.getByRole('button', { name: 'Check destination', exact: true }).click()
      await page.getByRole('button', { name: 'Generate design', exact: true }).click()
      await page.getByRole('button', { name: 'Review frame creation', exact: true }).click()
      const dialog = page.getByRole('dialog')
      assert.equal(await dialog.getByRole('link', { name: 'Open reviewed destination' }).getAttribute('href'), figma)
      assert.equal(writes.length, 0)
      await dialog.getByRole('button', { name: 'Create or confirm frame' }).click()
      await dialog.getByText('Fixture lost receipt').waitFor()
      await page.reload()
      await page.getByRole('button', { name: 'Review or recheck frame' }).click()
      await dialog.getByRole('button', { name: 'Create or confirm frame' }).click()
      const direct = page.getByRole('link', { name: 'Open latest frame in Figma' })
      await direct.waitFor()
      assert.equal(await direct.getAttribute('href'), figma.replace('1-2', '3-4'))
      assert.deepEqual(writes[0], writes[1])
      await page.getByRole('button', { name: 'View full screen', exact: true }).click()
      await dialog.getByRole('link', { name: 'Open frame in Figma' }).waitFor()
      await page.keyboard.press('Escape')
      await page.getByLabel('Design provider').selectOption('PenpotLocal')
      await page.getByRole('button', { name: 'Check destination', exact: true }).click()
      await page.getByRole('button', { name: 'Regenerate design', exact: true }).click()
      await page.getByRole('button', { name: 'Review frame creation', exact: true }).click()
      await dialog.getByRole('button', { name: 'Create or confirm frame' }).click()
      await page.getByRole('link', { name: 'Open latest frame in Penpot' }).waitFor()
      assert.equal(writes.length, 3)
      assert.equal(writes[2].previousOperation, writes[1].operation)
      assert.notEqual(writes[2].operation, writes[1].operation)
      assert.deepEqual(await api(page, `${feature}/delivery`), delivery)
    })
  } finally { await browser.close() }
})

test('IBM specification and visual draft, plus attached design persisted by the real API', { skip: !project || !fixture || demoOnly || process.env.PRISM_CORE_LIVE !== '1', timeout: 235000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await signIn(browser, 'manager')
    const path = `${apiRoot}/feature-briefs`
    const url = 'https://www.figma.com/design/ABCDEFGHIJKLMNOPQRSTUVWXYZ?node-id=1-2'
    await t.test('attaching an existing design preserves canonical frame link without reading the provider', async () => {
      const saved = await api(page, path, 'POST', { requestId: randomUUID(), title: 'Menu layout reference',
        description: 'Reference a saved design for the menu.', criteria: ['The brief links to a single frame.'], designProvider: 'Figma', designUrl: url })
      assert.equal(saved.status, 201, saved.data?.title)
      const delivery = `${apiRoot}/features/${saved.data.featureId}/delivery`
      const read = await api(page, `${delivery}/design`)
      assert.equal(read.status, 200)
      assert.equal(new URL(read.data.url).searchParams.get('node-id'), '1-2')
      assert.equal((await api(page, delivery)).data.hasDesign, true)
    })
    await t.test('IBM drafts a reviewable specification and bounded layout without saving the feature', async () => {
      const before = (await api(page, `${apiRoot}/features`)).data
      const idea = 'Show a restaurant menu with a heading, a search field and two dish cards. Display a clear empty state when no dishes match.'
      assert.equal((await api(page, `${path}/generate`, 'POST', { idea, allowIbm: false })).status, 400)
      const spec = await api(page, `${path}/generate`, 'POST', { idea, allowIbm: true })
      assert.equal(spec.status, 200, spec.data?.title)
      assert.ok(spec.data.specification?.criteria?.length >= 2, 'IBM did not return reviewable acceptance criteria')
      const visual = await api(page, `${path}/generate`, 'POST', { ...spec.data.specification, allowIbm: true, visual: true })
      assert.equal(visual.status, 200, visual.data?.title)
      const layout = visual.data.layout
      assert.ok(layout.layers.some(layer => layer.kind === 'text'))
      assert.ok(layout.layers.every(layer => layer.x >= 0 && layer.y >= 0 && layer.x + layer.width <= layout.width && layer.y + layer.height <= layout.height))
      assert.deepEqual((await api(page, `${apiRoot}/features`)).data, before)
    })
  } finally { await browser.close() }
})

test('Published delivery: board and merge reviews invalidate a stale GitHub head', { skip: !project || !fixture || demoOnly, timeout: 75000 }, async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await signIn(browser, 'manager')
    const id = randomUUID()
    const path = `${root}/features/${id}`
    const endpoint = `/api/v1${path}`
    const base = '1'.repeat(40), head = '2'.repeat(40)
    const board = 'https://github.com/users/example/projects/1'
    const issueUrl = 'https://github.com/example/demo/issues/12'
    const title = 'Fixture review'
    const feature = { id, key: 'fixture-review', name: title, description: 'Verify the commit before sharing.', version: 1, kind: 'feature' }
    const snapshot = { state: 'Published', repository: 'example/demo', base, board, request: feature.description, featureId: id,
      updatedAt: new Date().toISOString(), proposal: { title, description: feature.description, acceptanceCriteria: ['Confirm the reviewed commit.'], assumptions: [], tasks: [] },
      evidence: { run: { status: 'Passed', commit: head, branch: 'feature/fixture', message: 'Checks passed' }, diff: 'diff --git a/README.md b/README.md\n@@ -1 +1 @@\n-old\n+new\n' },
      publication: { status: 'Delivered', issueUrl, pullRequest: { number: 12, url: 'https://github.com/example/demo/pull/12', head, base, merged: false } } }
    let currentHead = head
    const writes = []
    await page.route(`**${endpoint}`, route => route.fulfill({ json: feature }))
    await page.route(`**${endpoint}/delivery`, route => route.fulfill({ json: snapshot }))
    await page.route(`**${endpoint}/delivery/branch-preview`, route => route.fulfill({ json: { state: 'Stopped', message: 'Stopped' } }))
    await page.route(`**${endpoint}/delivery/pull/read`, route => route.fulfill({ json: { status: 'ReadSucceeded', pull: {
      number: 12, title, state: 'open', base, head: currentHead, currentMain: base, draft: false, mergeable: true,
      observedAt: new Date().toISOString(),
    } } }))
    for (const action of ['publish', 'merge']) {
      await page.route(`**${endpoint}/delivery/${action}`, route => {
        writes.push({ action, input: route.request().postDataJSON() })
        return route.fulfill({ json: { ...snapshot, boardStatus: 'In Review' } })
      })
    }
    await page.goto(`${path}?tab=delivery`)
    const dialog = page.getByRole('dialog')
    const update = page.getByRole('button', { name: 'Update board to In Review' })
    await update.click()
    const sync = dialog.getByRole('button', { name: 'Sync issue on board' })
    await sync.waitFor()
    assert.equal(writes.length, 0)
    currentHead = '3'.repeat(40)
    const boardRecheck = page.waitForResponse(r => r.url().endsWith(`${endpoint}/delivery/pull/read`))
    await page.evaluate(() => window.dispatchEvent(new Event('visibilitychange')))
    await boardRecheck
    await dialog.getByText('The board or tested delivery changed.', { exact: false }).waitFor()
    assert.equal(await sync.isDisabled(), true)
    assert.equal(writes.length, 0)
    await dialog.getByRole('button', { name: 'Cancel' }).click()
    currentHead = head
    await page.getByRole('button', { name: 'Refresh PR', exact: true }).click()
    await update.click()
    await sync.click()
    await sync.waitFor({ state: 'hidden' })
    assert.deepEqual(writes, [{ action: 'publish', input: { approved: true, base, head, boardUrl: board, boardColumn: 'In Review', syncBoard: true } }])
    await page.getByRole('button', { name: 'Review and merge' }).click()
    const merge = dialog.getByRole('button', { name: 'Merge into main', exact: true })
    await merge.waitFor()
    currentHead = '4'.repeat(40)
    const mergeRecheck = page.waitForResponse(r => r.url().endsWith(`${endpoint}/delivery/pull/read`))
    await page.evaluate(() => window.dispatchEvent(new Event('visibilitychange')))
    await mergeRecheck
    await dialog.getByText('The PR changed in GitHub. The current head needs new checks.', { exact: true }).waitFor()
    assert.equal(await merge.isDisabled(), true)
    await dialog.getByRole('button', { name: 'Close code review' }).click()
    assert.equal(writes.length, 1)
  } finally { await browser.close() }
})

test('Design handoff keeps the saved brief; six similar features reproduce the planning limit', { skip: !project || !fixture || demoOnly || process.env.PRISM_CORE_LIVE !== '1', timeout: 75000 }, async () => {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await signIn(browser, 'manager')
    const suffix = randomUUID().slice(0, 8)
    const slug = `context-limit-${suffix}`
    const created = await api(page, '/api/v1/projects', 'POST', {
      name: `Context limit ${suffix}`, slug, backendStack: '.NET', frontendStack: 'React',
    })
    assert.equal(created.status, 201)
    const path = `/api/v1/projects/${created.data.id}`
    let version = created.data.version
    try {
      const configured = await api(page, `${path}/delivery-settings`, 'PUT', { expectedVersion: version,
        backendStack: '.NET', frontendStack: 'React', gitHubRepository: repo })
      assert.equal(configured.status, 200)
      version = configured.data.version
      const brief = await api(page, `${path}/feature-briefs`, 'POST', { requestId: randomUUID(), title: 'Checkout hint',
        description: 'Show a short hint when ordering is paused.', criteria: ['The hint appears when ordering is paused.'] })
      assert.equal(brief.status, 201)
      const savedId = brief.data.featureId
      await page.goto(`/projects/${created.data.id}/features/new?brief=${savedId}`)
      const handoff = page.waitForResponse(response => response.url().endsWith(`${path}/features/${savedId}/implementation-plan`)
        && response.request().method() === 'POST')
      await page.getByRole('button', { name: 'Review plan', exact: true }).click()
      const proposal = await handoff
      assert.equal(proposal.status(), 200)
      assert.deepEqual((await proposal.json()).proposal.acceptanceCriteria, ['The hint appears when ordering is paused.'])
      await page.getByRole('heading', { name: 'Review your plan' }).waitFor()
      assert.equal(await page.getByRole('button', { name: 'Start implementation', exact: true }).isDisabled(), true)
      for (let number = 1; number <= 6; number++) {
        const feature = await api(page, `${path}/features`, 'POST', { key: `menu-${number}`, name: `Menu item ${number}` })
        assert.equal(feature.status, 201)
      }
      await page.goto(`/projects/${created.data.id}/features/new`)
      await page.getByLabel('Describe the feature').fill('In the menu header only, change the visible heading to "Tonight’s specials".')
      const blocked = page.waitForResponse(response => response.url().endsWith(`${path}/feature-plans`) && response.request().method() === 'POST')
      await page.getByRole('button', { name: 'Review plan', exact: true }).click()
      assert.equal((await blocked).status(), 422)
      await page.getByRole('alert').filter({ hasText: /more local work items or decisions/ }).waitFor()
      assert.equal((await api(page, `${path}/features`)).data.items.length, 7)
    } finally {
      const removeProject = () => api(page, path, 'DELETE', { slug, expectedVersion: version })
      let deleted = await removeProject()
      for (let attempt = 0; attempt < 20 && deleted.status === 409; attempt++) {
        await new Promise(resolve => setTimeout(resolve, 1000))
        deleted = await removeProject()
      }
      assert.equal(deleted.status, 204, deleted.data?.title)
      assert.equal((await api(page, path)).status, 404)
    }
  } finally { await browser.close() }
})

test('four consecutive IBM implementations with exact tested commit and independent browser behavior', { skip: !project || !fixture || process.env.PRISM_CORE_LIVE !== '1', timeout: 1350000 }, async t => {
  const browser = await chromium.launch({ channel: 'chrome' })
  const cases = [
    { title: 'Menu heading', request: 'On the DishRating homepage, edit web/src/main.jsx only (not README or any documentation). Immediately after the rendered main heading add a secondary heading with exactly "Explore the menu". Keep existing behavior.', visible: 'Explore the menu' },
    { title: 'Menu information API', request: 'In api/Program.cs only, directly below the existing /api/health route, add GET /api/menu-info returning JSON {"name":"DishRating"}. Do not change existing routes.', endpoint: '/api/menu-info', verify: info => info.name === 'DishRating' },
    process.env.PRISM_CORE_SMOKE_DEMO === '1'
      ? { title: 'Add-dish label', request: 'In web/src/main.jsx only, rename the existing homepage button used to add a dish to exactly "Add a dish". Leave its click handler unchanged.', visible: 'Add a dish', button: true }
      : { title: 'Menu refresh', request: 'In web/src/main.jsx only, add a button labelled exactly "Refresh menu" that reloads the dish list from GET /api/dishes when clicked. Preserve all other behavior.', visible: 'Refresh menu', interaction: true },
    { title: 'Dietary note', request: 'In web/src/main.jsx only, display the exact text "Ask about allergens" once per dish card on the homepage, leaving details and the other controls unchanged.', visible: 'Ask about allergens', cards: true },
  ]
  try {
    const page = await signIn(browser, 'manager')
    await configure(page)
    // The combined run also creates design briefs. Archive those fixtures so the demo sequence starts with an empty active register.
    if (process.env.PRISM_CORE_ARCHIVE_FIXTURES === '1') {
      const existing = await api(page, `${apiRoot}/features`)
      assert.equal(existing.status, 200)
      assert.equal(existing.data.truncated, false)
      for (const row of existing.data.items) {
        const archived = await api(page, `${apiRoot}/features/${row.id}/lifecycle`, 'POST', {
          action: 'archive', confirmed: true, version: row.version, lifecycleRevision: row.lifecycleRevision ?? 0,
        })
        assert.equal(archived.status, 200, archived.data?.title)
      }
    }
    const capability = await api(page, `${apiRoot}/feature-plans/availability`)
    assert.equal(capability.data?.prerequisites?.model, 'Ready', 'IBM profile is not configured')
    assert.equal(capability.data?.runner, 'Ready', 'Isolated runner is not ready')
    const selected = demoFeature ? cases.filter(item => item.title === demoFeature) : cases
    assert.ok(selected.length, 'The requested rehearsal feature is not in the suite')
    for (const item of selected) await t.test(item.title, async () => {
      await page.goto(`${root}/features/new`)
      await page.getByLabel('Describe the feature').fill(item.request)
      const submitted = page.waitForResponse(response => response.url().endsWith(`${apiRoot}/feature-plans`) && response.request().method() === 'POST', { timeout: 115000 })
      await page.getByRole('button', { name: 'Review plan', exact: true }).click()
      const response = await submitted
      const plan = { status: response.status(), data: await response.json() }
      assert.equal(plan.status, 200, `${plan.data?.code ?? ''} ${plan.data?.title ?? ''}`)
      assert.equal(plan.data.kind, 'proposal', plan.data.message)
      const execution = `${apiRoot}/feature-plans/${plan.data.planId}/execute`
      const queued = page.waitForResponse(response => response.url().endsWith(execution) && response.request().method() === 'POST', { timeout: 70000 })
      await page.getByRole('button', { name: 'Start implementation', exact: true }).click()
      const queuedResponse = await queued
      const approved = { status: queuedResponse.status(), data: await queuedResponse.json() }
      assert.equal(approved.status, 202, approved.data?.title)
      const actualApproval = queuedResponse.request().postDataJSON()
      assert.equal(actualApproval.approved, true)
      assert.deepEqual(await api(page, execution, 'POST', actualApproval), approved)
      const id = approved.data.featureId
      const target = `${apiRoot}/features/${id}/delivery`
      await page.goto(`${root}/features/${id}?tab=delivery`)
      async function waitForDelivery(after) {
        const active = ['Queued', 'Implementing', 'PreparingTask', 'StartingTask', 'WritingCode', 'RecoveringEdit', 'FixingChecks', 'TestingApi', 'TestingWeb', 'SavingCommit']
        const deadline = Date.now() + 205000
        while (Date.now() < deadline) {
          const result = await api(page, target)
          assert.equal(result.status, 200)
          if (result.data.updatedAt !== after && !active.includes(result.data.state)) return result.data
          await new Promise(resolve => setTimeout(resolve, 1500))
        }
        assert.fail('Implementation did not finish within 205 seconds')
      }
      let evidence = await waitForDelivery()
      if (evidence.state === 'Blocked' && ['ChecksFailed', 'NoImplementation'].includes(evidence.evidence?.run.status)) {
        const run = evidence.evidence.run
        t.diagnostic(`${item.title}: first attempt blocked (${run.status}${run.diagnostic?.code ? `/${run.diagnostic.code}` : ''}); retrying once`)
        const retry = page.getByRole('button', { name: run.status === 'ChecksFailed' ? 'Fix and rerun checks' : 'Retry implementation', exact: true })
        const resumed = page.waitForResponse(response => response.url().endsWith(`${target}/resume`) && response.request().method() === 'POST')
        await retry.click()
        assert.equal((await resumed).status(), 202)
        evidence = await waitForDelivery(evidence.updatedAt)
      }
      assert.equal(evidence?.state, 'ReadyToPublish', JSON.stringify({ state: evidence?.state, run: evidence?.evidence?.run?.status,
        diagnostic: evidence?.evidence?.run?.diagnostic?.code, message: evidence?.evidence?.run?.message }))
      assert.equal(evidence.publication, null)
      const commit = evidence.evidence.run.commit
      assert.match(commit, /^[0-9a-f]{40}$/)
      assert.match(evidence.evidence.diff, /diff --git/)
      const files = [...evidence.evidence.diff.matchAll(/^diff --git a\/(\S+) b\/\1$/gm)].map(match => match[1])
      assert.deepEqual(files, [item.endpoint ? 'api/Program.cs' : 'web/src/main.jsx'])
      assert.equal((await api(page, `${target}/publish`, 'POST', { approved: false, base: evidence.base, head: commit })).status, 400)
      assert.equal((await api(page, `${target}/merge`, 'POST', { approved: false, number: 1, base: evidence.base, head: commit })).status, 400)
      await page.getByRole('button', { name: 'Review changes and publish' }).click()
      const review = page.getByRole('dialog')
      await review.getByRole('button', { name: 'Push changes and open PR' }).waitFor()
      await review.getByRole('button', { name: 'Close code review' }).click()
      assert.equal((await api(page, target)).data.publication, null)
      assert.equal((await api(page, `${target}/branch-preview/start`, 'POST', { head: '0'.repeat(40) })).status, 409)
      await page.getByRole('button', { name: 'Run branch preview' }).click()
      t.diagnostic(`${item.title}: ${commit.slice(0, 12)} · ${evidence.evidence.run.status} · main ${plan.data.base.slice(0, 12)}`)
      try {
        const link = page.getByRole('link', { name: 'Open branch preview' })
        await link.waitFor({ timeout: 155000 })
        assert.equal((await api(page, `${target}/branch-preview`)).data.revision, commit)
        const runtime = await browser.newPage()
        try {
          await runtime.goto(await link.getAttribute('href'))
          assert.equal((await runtime.request.get('http://127.0.0.1:5182/api/health')).status(), 200)
          await runtime.getByRole('button', { name: 'View details for Tomato soup', exact: true }).waitFor()
          if (item.endpoint) {
            const response = await runtime.request.get(`http://127.0.0.1:5182${item.endpoint}`)
            assert.equal(response.status(), 200)
            assert.ok(item.verify(await response.json()), 'Generated endpoint does not satisfy its acceptance criterion')
          } else if (item.interaction) {
            const refresh = runtime.getByRole('button', { name: item.visible, exact: true })
            await refresh.waitFor()
            const request = runtime.waitForResponse(r => r.url().endsWith('/api/dishes') && r.status() === 200)
            await refresh.click()
            await request
          } else if (item.button) {
            const dish = 'E2E preview dish'
            await runtime.getByLabel('Dish name').fill(dish)
            const created = runtime.waitForResponse(r => r.url().endsWith('/api/dishes') && r.request().method() === 'POST')
            await runtime.getByRole('button', { name: item.visible, exact: true }).click()
            const response = await created
            assert.ok(response.ok(), `Create dish HTTP ${response.status()}`)
            assert.equal((await response.json()).name, dish)
            await runtime.getByRole('button', { name: `View details for ${dish}`, exact: true }).waitFor()
          } else if (item.cards) {
            const note = runtime.getByText(item.visible, { exact: true })
            await note.first().waitFor()
            assert.equal(await note.count(), await runtime.locator('article').count())
          } else await runtime.getByRole('heading', { name: item.visible, exact: true }).waitFor()
        } finally { await runtime.close() }
        assert.deepEqual((await api(page, target)).data, evidence)
      } finally {
        await api(page, `${target}/branch-preview/stop`, 'POST').catch(() => null)
        await page.getByText('The branch preview is stopped.', { exact: true }).waitFor().catch(() => {})
      }
    })
  } finally { await browser.close() }
})
