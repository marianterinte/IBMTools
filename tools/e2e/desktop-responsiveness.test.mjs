// Contract: docs/livrare.md and docs/workspace.md. Chrome serves the built UI with synthetic APIs.
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = 'https://localhost:5081'
const projectId = '11111111-1111-4111-8111-111111111111'
const featureId = '22222222-2222-4222-8222-222222222222'
const sessionId = '33333333-3333-4333-8333-333333333333'
const projectPath = `/projects/${projectId}`
const featurePath = `${projectPath}/features/${featureId}`
const api = `/api/v1${projectPath}`
const featureApi = `/api/v1${featurePath}`
const feature = { id: featureId, name: 'Avoid double booking', key: 'avoid-double-booking', kind: 'feature', description: 'Reject overlapping reservations.', version: 1 }
const project = { id: projectId, name: 'Room booking', slug: 'room-booking', canManage: true }
const account = { id: 'manager', name: 'Fixture manager', canManageWorkstation: true }
const boardUrl = 'https://github.com/orgs/example/projects/1'
const tracker = { selectionId: projectId, version: 'v1', provider: 'GitHubProjects', sourceUrl: boardUrl, boardReadSupported: true }
const board = { title: 'Fixture board', url: boardUrl, statuses: ['Todo', 'In Progress'], truncated: false,
  items: [{ id: 'card-test', title: 'Fixture card', status: 'Todo', kind: 'Issue', detailsUnavailable: false, linkProof: 'fixture-proof' }] }
const featureList = { items: [feature], nextCursor: null, truncated: false }
const stamp = '2026-12-01T10:00:00Z'
const delivery = { state: 'Published', repository: 'example/rooms', base: 'a'.repeat(40), board: '', updatedAt: stamp, hasDesign: false,
  publication: { status: 'Delivered', message: 'PR published', pullRequest: { url: 'https://github.com/example/rooms/pull/1', number: 1, head: 'b'.repeat(40), merged: false } },
  proposal: { kind: 'feature', title: feature.name, description: feature.description, acceptanceCriteria: [], assumptions: [], tasks: [] } }

const defaults = {
  '/api/v1/health': { database: 'ready' }, '/api/v1/auth/session': account,
  '/api/v1/projects': { items: [project] }, [api]: project, [featureApi]: feature,
  [`${api}/features`]: featureList, [`${api}/tracker`]: { active: tracker },
  [`${api}/specs`]: { revisions: [] },
  [`${api}/tracker/github-access`]: { connected: true, canWrite: true },
  [`${api}/tracker/v1/board/revision`]: { revision: '1' },
  [`${api}/tracker/v1/board/read`]: { status: 'Connected', board },
  [`${featureApi}/delivery`]: delivery, [`${api}/feature-plans/availability`]: { enabled: false },
  [`${api}/source-selections`]: { items: [], truncated: false }, '/api/v1/ai/profiles': [],
}

function gate() {
  let release
  const result = new Promise(resolve => { release = resolve })
  return { result, release }
}

async function withPage(run, handle = async () => {}, viewport = { width: 1366, height: 768 }) {
  const browser = await chromium.launch({ channel: 'chrome' })
  try {
    const page = await browser.newPage({ viewport })
    page.setDefaultTimeout(6_000)
    await page.route('**/*', async route => {
      const url = new URL(route.request().url())
      if (url.origin !== origin) return route.abort()
      const { pathname } = url
      if (pathname.startsWith('/api/')) {
        const override = await handle(pathname, route.request())
        if (override) return route.fulfill(override)
        const json = Object.hasOwn(defaults, pathname) ? defaults[pathname] : undefined
        return json ? route.fulfill({ json }) : route.fulfill({ status: 404, json: {} })
      }
      const isAsset = /^\/assets\/[\w.-]+$/.test(pathname)
      const file = isAsset ? pathname.slice(1) : 'index.html'
      const contentType = file.endsWith('.js') ? 'text/javascript' : file.endsWith('.css') ? 'text/css' : 'text/html'
      const asset = process.env.PRISM_TEST_WEB_DIST ? join(process.env.PRISM_TEST_WEB_DIST, file) : new URL(`../../web/dist/${file}`, import.meta.url)
      return route.fulfill({ contentType, body: await readFile(asset) })
    })
    await run(page)
  } finally {
    await browser.close()
  }
}

test('Features stays local and a delayed delivery does not change the active tab', async () => {
  const pending = gate()
  let boardReads = 0
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features`)
    await page.getByRole('link', { name: new RegExp(feature.name) }).waitFor()
    assert.equal(boardReads, 0)
    await page.goto(`${origin}${featurePath}`)
    const nav = page.getByRole('navigation', { name: 'Feature views' })
    const overview = nav.getByRole('link', { name: 'Overview', exact: true })
    await overview.focus()
    assert.equal(await overview.getAttribute('aria-current'), 'page')
    await page.getByText('Feature context', { exact: true }).click()
    await page.getByRole('heading', { name: 'Feature record' }).waitFor()
    for (const width of [1920, 1366, 1280, 1024]) {
      await page.setViewportSize({ width, height: 720 })
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `overflow at ${width}px`)
    }
    await overview.focus()
    const response = page.waitForResponse(res => res.url() === `${origin}${featureApi}/delivery`)
    pending.release({ json: delivery })
    await response
    await page.getByRole('link', { name: 'View delivery', exact: true }).waitFor()
    assert.equal(await overview.getAttribute('aria-current'), 'page')
    assert.equal(await overview.evaluate(element => element === document.activeElement), true)
    assert.equal(new URL(page.url()).search, '')
  }, async path => {
    if (path.endsWith('/board/read')) boardReads++
    if (path === `${featureApi}/delivery`) return pending.result
  })
})

test('Monitoring opens on Grafana logs with expandable rows, local filters and refresh', async () => {
  const ranges = []
  const grafana = 'http://127.0.0.1:3000'
  const entry = (id, timestamp, level) => ({ id, timestamp, level, message: `Intentional DishRating monitoring demo ${level}.`,
    exceptionType: level === 'error' ? 'InvalidOperationException' : null, httpStatus: level === 'error' ? 500 : 200,
    path: `/api/demo/monitoring-${level === 'error' ? 'failure' : level}`, line: `Demo ${level} event=${id}`,
    labels: { app: 'dishrating', level, project: projectId.replaceAll('-', '') } })
  const rows = [entry('new-event', '2027-01-02T10:20:00Z', 'error'), entry('warning-event', '2027-01-02T10:15:00Z', 'warning'),
    entry('old-event', '2027-01-02T10:05:00Z', 'info')]
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/monitoring`)
    await page.getByRole('heading', { name: 'Runtime logs', exact: true }).waitFor()
    const list = page.getByRole('list', { name: 'Log entries' })
    const summaries = list.locator('summary')
    await summaries.nth(2).waitFor()
    assert.deepEqual(ranges, ['30'])
    assert.equal(await page.getByRole('link', { name: 'Open Grafana dashboard' }).getAttribute('href'), `${grafana}/d/fixture`)
    const newest = list.getByRole('listitem').first()
    assert.match(await newest.locator('time').first().getAttribute('datetime'), /10:20/)
    assert.equal(await newest.getByText('Event ID', { exact: true }).isVisible(), false)
    await newest.locator('summary').focus()
    await page.keyboard.press('Enter')
    await newest.getByText('new-event', { exact: true }).waitFor()
    await newest.getByText('level=error', { exact: true }).waitFor()
    assert.equal(await newest.locator('pre').innerText(), rows[0].line)
    for (const [level, label, color] of [['error', 'Error', 'rgb(255, 146, 159)'], ['warning', 'Warning', 'rgb(247, 213, 110)'], ['info', 'Info', 'rgb(143, 195, 255)']]) {
      const chip = list.locator(`[data-level="${level}"] .monitoring-log-level`)
      assert.equal(await chip.textContent(), label)
      assert.equal(await chip.evaluate(element => getComputedStyle(element).color), color)
    }
    await page.getByLabel('Severity').selectOption('warning')
    await page.getByText(/1 of 3 loaded events/).waitFor()
    assert.equal(await list.getByRole('listitem').first().getAttribute('data-level'), 'warning')
    await page.getByLabel('Severity').selectOption('all')
    await page.getByText(/older entries may exist/).waitFor()
    await page.setViewportSize({ width: 390, height: 844 })
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    await page.setViewportSize({ width: 1366, height: 768 })
    await page.getByLabel('Order').selectOption('oldest')
    assert.match(await list.getByRole('listitem').first().locator('time').first().getAttribute('datetime'), /10:05/)
    const search = page.getByLabel('Search loaded logs')
    await search.fill('new-event HTTP')
    await page.getByText(/1 of 3 loaded events/).waitFor()
    await search.fill('no matching event')
    await page.getByText('No loaded logs match these filters.').waitFor()
    assert.deepEqual(ranges, ['30'])
    await search.clear()
    await page.getByLabel('Time range').selectOption('15')
    await page.getByText(/No logs in this time range/).waitFor()
    await page.getByRole('button', { name: 'Refresh logs' }).click()
    await page.getByText(/Check the Grafana connection/).waitFor()
    await page.getByRole('link', { name: 'Grafana MCP settings' }).waitFor()
    assert.deepEqual(ranges, ['30', '15', '15'])
  }, async (path, request) => {
    if (path === `${api}/monitoring`) return { json: { configured: true, dashboardUrl: `${grafana}/d/fixture` } }
    if (path !== `${api}/monitoring/logs`) return
    assert.equal(request.method(), 'POST')
    const range = new URL(request.url()).searchParams.get('minutes')
    ranges.push(range)
    const status = ranges.length === 1 ? 'Read' : ranges.length === 2 ? 'Empty' : 'TokenRequired'
    return { json: { status, entries: status === 'Read' ? rows : [], limit: 10, limitReached: status === 'Read',
      to: '2027-01-02T10:30:00Z', exploreUrl: `${grafana}/explore` } }
  })
})

test('Ask Prism offers filtered Prism Monitoring before the original Grafana Explore query', async () => {
  const sessions = `${api}/chat/sessions`
  const session = { id: sessionId, createdAt: stamp, updatedAt: stamp, turnCount: 1 }
  const explore = 'http://127.0.0.1:3000/explore?schemaVersion=1&panes=fixture'
  const monitoringRequests = []
  const entry = (level, httpStatus) => ({ id: `demo-${level}`, timestamp: stamp, level, message: `Fixture ${level}`,
    httpStatus, path: '/api/demo/monitoring-failure', line: `demo-${level}`, labels: { level } })
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/chat`)
    const options = page.getByRole('group', { name: 'Opțiuni de monitorizare' }).getByRole('link')
    assert.match(await options.first().textContent(), /Deschide în Prism Monitoring.*Ultimele 60 min · Doar erori/)
    assert.match(await options.nth(1).textContent(), /Deschide în Grafana Explore.*Filă nouă/)
    assert.equal(await options.nth(1).getAttribute('href'), explore)
    assert.equal(await options.nth(1).getAttribute('target'), '_blank')
    for (const theme of ['Graphite', 'Midnight Blue', 'Light', 'Dark Violet']) {
      await page.getByRole('button', { name: 'Change theme' }).click()
      await page.getByRole('button', { name: new RegExp(`^${theme}`) }).click()
      const colors = await options.evaluateAll(links => links.map(link => getComputedStyle(link).color))
      assert.notEqual(colors[0], colors[1])
    }
    await page.setViewportSize({ width: 390, height: 844 })
    const cards = await options.evaluateAll(links => links.map(link => link.getBoundingClientRect().top))
    assert.ok(cards[1] > cards[0], 'Destination cards stack at mobile width')
    await page.setViewportSize({ width: 1366, height: 768 })
    await options.first().click()
    const filtered = `${origin}${projectPath}/monitoring?tab=logs&minutes=60&severity=error`
    await page.waitForURL(filtered)
    const severity = page.getByLabel('Severity')
    const list = page.getByRole('list', { name: 'Log entries' })
    await list.getByText('Fixture error', { exact: true }).waitFor()
    assert.equal(await page.getByLabel('Time range').inputValue(), '60')
    assert.equal(await severity.inputValue(), 'error')
    assert.deepEqual(monitoringRequests[0], { minutes: '60', errorsOnly: 'true' })
    assert.equal(await list.getByRole('listitem').count(), 1)
    await page.reload()
    await list.getByText('Fixture error', { exact: true }).waitFor()
    assert.equal(await severity.inputValue(), 'error')
    await severity.selectOption('all')
    await list.getByText('Fixture info', { exact: true }).waitFor()
    assert.deepEqual(monitoringRequests.at(-1), { minutes: '60', errorsOnly: null })
    await page.goBack()
    await page.getByText('Fixture Grafana result', { exact: true }).waitFor()
  }, async (path, request) => {
    if (path === sessions) return { json: { items: [session] } }
    if (path === `${sessions}/${sessionId}`) return { json: { session, receipts: [], turns: [{
      id: 'monitoring-turn', createdAt: stamp, text: 'Ce erori sunt în ultima oră?', reply: {
        origin: 'MonitoringErrors', guidance: 'Fixture Grafana result', monitoring: { minutes: 60, errorsOnly: true },
        evidence: [{ label: 'Interogare Grafana Explore', url: explore, status: 'read', detail: 'Fixture evidence' }],
      },
    }] } }
    if (path === `${api}/monitoring`) return { json: { configured: true } }
    if (path !== `${api}/monitoring/logs`) return
    const params = new URL(request.url()).searchParams
    const errorsOnly = params.get('errorsOnly')
    monitoringRequests.push({ minutes: params.get('minutes'), errorsOnly })
    const entries = errorsOnly ? [entry('error', 500)] : [entry('error', 500), entry('info', 200)]
    return { json: { status: 'Read', entries, to: stamp, limit: 10, limitReached: false } }
  })
})

test('Feature suggestions board and modal stay readable on desktop and mobile', async () => {
  const path = `${api}/feature-suggestions`
  const coverage = { repositoryStatus: 'Excluded', registryCount: 2, registrySources: 2, codeSources: 0,
    limits: [], freshness: 'Observed', checkedAt: stamp }
  const source = { id: 1, label: 'Catalog listing', kind: 'feature', link: featurePath, text: 'Existing products are visible.' }
  const context = { contextId: 'snapshot', model: 'Fixture model', envelope: { projectName: project.name, coverage, facts: [source] } }
  const draft = { kind: 'new', area: 'Catalog', title: 'Product details and availability', description: 'Open a product without losing your place in the catalog.',
    criteria: ['A product opens from the list.', 'The catalog remains available.'], why: 'The catalog already lists products.', sourceIds: [1], questions: ['Which details should appear?'] }
  const batch = { id: 'batch', generatedAt: stamp, model: context.model, coverage, sources: [source], rejected: 0, cards: [
    { id: 'idea', draft, revision: 0, dismissed: false },
    { id: 'saved', draft: { ...draft, title: 'Product categories', kind: 'extension' }, revision: 1, dismissed: false, featureId },
  ] }
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features?view=suggestions`)
    const card = page.getByRole('button', { name: draft.title, exact: true })
    const saved = page.getByRole('region', { name: 'Saved as features' })
    await saved.getByRole('button', { name: 'Product categories' }).waitFor()
    await page.getByText('Context ready', { exact: true }).waitFor()
    assert.equal(await page.getByText(draft.criteria[0], { exact: true }).count(), 0)
    if (process.env.PRISM_SUGGESTION_SCREENSHOTS) await page.screenshot({ path: join(process.env.PRISM_SUGGESTION_SCREENSHOTS, 'suggestion-board.png') })
    await card.click()
    const dialog = page.getByRole('dialog', { name: draft.title })
    await dialog.getByText(draft.criteria[0], { exact: true }).waitFor()
    await dialog.getByRole('link', { name: source.label }).waitFor()
    if (process.env.PRISM_SUGGESTION_SCREENSHOTS) await page.screenshot({ path: join(process.env.PRISM_SUGGESTION_SCREENSHOTS, 'suggestion-modal.png') })
    for (const width of [1024, 650, 375]) {
      await page.setViewportSize({ width, height: 720 })
      assert.equal(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth), true, `dialog overflow at ${width}px`)
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `page overflow at ${width}px`)
    }
    await page.keyboard.press('Escape')
    assert.equal(await card.evaluate(element => element === document.activeElement), true)
  }, async (route, request) => {
    if (route === path) return { json: { allowed: true, batch } }
    if (route === `${path}/context`) {
      assert.equal(request.method(), 'GET')
      return { json: { context } }
    }
  })
})

test('Save and implement opens the existing wizard with the edited suggestion and supports skipping design', async () => {
  const path = `${api}/feature-suggestions`
  const coverage = { repositoryStatus: 'Excluded', registryCount: 1, registrySources: 1, codeSources: 0,
    limits: [], freshness: 'Observed', checkedAt: stamp }
  const draft = { kind: 'new', area: 'Reservations', title: 'Cancel a reservation', description: 'Cancel a scheduled booking.',
    criteria: ['A reservation can be cancelled.', 'Other reservations remain visible.'], why: 'Users can already list reservations.', sourceIds: [], questions: [] }
  let adopted
  let planRequests = 0
  let hasDesign = false
  const edited = 'Cancel only your own reservation without changing other bookings.'
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features?view=suggestions`)
    await page.getByRole('button', { name: draft.title, exact: true }).click()
    const modal = page.getByRole('dialog', { name: draft.title })
    await modal.getByRole('button', { name: 'Edit specification', exact: true }).click()
    await modal.getByLabel('Specification', { exact: true }).fill(edited)
    await modal.getByRole('button', { name: 'Save & implement feature', exact: true }).click()
    await page.waitForURL(`**/features/new?brief=${featureId}&design=suggestion`)
    await page.reload()
    await page.getByRole('heading', { name: 'Design · Specification' }).waitFor()
    assert.equal(await page.getByLabel('Feature name', { exact: true }).inputValue(), draft.title)
    assert.equal(await page.getByLabel('Specification', { exact: true }).inputValue(), edited)
    assert.equal(await page.getByLabel('Acceptance criteria').inputValue(), draft.criteria.join('\n'))
    assert.equal(planRequests, 0)
    await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    await page.getByRole('region', { name: 'Saved specification' }).getByText(edited).waitFor()
    await page.getByRole('button', { name: 'Review plan', exact: true }).click()
    await page.getByRole('button', { name: 'Start implementation', exact: true }).waitFor()
    assert.equal(planRequests, 1)
    hasDesign = true
    await page.goto(`${origin}${projectPath}/features/new?brief=${featureId}&design=suggestion`)
    await page.getByRole('button', { name: 'Continue to plan review', exact: true }).click()
    await page.getByRole('region', { name: 'Saved specification' }).getByText(edited).waitFor()
    assert.equal(planRequests, 1)
  }, async (route, request) => {
    if (route === path) return { json: { allowed: true, batch: { id: 'batch', generatedAt: stamp, model: 'Fixture', coverage, sources: [], rejected: 0,
      cards: [{ id: 'idea', draft, revision: adopted ? 1 : 0, dismissed: false, featureId: adopted ? featureId : undefined }] } } }
    if (route === `${path}/context`) return { json: { context: null } }
    if (route === `${path}/idea/adopt`) {
      adopted = request.postDataJSON()
      assert.deepEqual(adopted, { title: draft.title, description: edited, criteria: draft.criteria, expectedRevision: 0 })
      return { status: 201, json: { featureId } }
    }
    const proposal = { ...delivery.proposal, title: adopted?.title, description: adopted?.description, acceptanceCriteria: adopted?.criteria }
    if (route === `${featureApi}/delivery`) return { json: { ...delivery, state: 'BriefSaved', publication: null, proposal, hasDesign } }
    if (route === `${api}/feature-plans/availability`) return { json: { enabled: true, runner: 'Ready' } }
    if (route === `${featureApi}/implementation-plan`) {
      planRequests++
      return { json: { kind: 'proposal', planId: 'fixture-plan', base: delivery.base, repository: delivery.repository, proposal } }
    }
  })
})

test('Projects aligns New project to the right and preserves its creation dialog', async () => {
  await withPage(async page => {
    await page.goto(`${origin}/projects`)
    const toolbar = page.locator('.page-tools')
    const create = toolbar.getByRole('button', { name: 'New project', exact: true })
    await create.waitFor()
    for (const width of [1366, 1024, 390]) {
      await page.setViewportSize({ width, height: 768 })
      const toolbarBox = await toolbar.boundingBox()
      const buttonBox = await create.boundingBox()
      assert.ok(toolbarBox && buttonBox)
      assert.ok(Math.abs(toolbarBox.x + toolbarBox.width - buttonBox.x - buttonBox.width) <= 1,
        `New project should be aligned to the right at ${width}px`)
      assert.ok(buttonBox.x + buttonBox.width <= width, `New project should be visible at ${width}px`)
    }
    await create.click()
    const dialog = page.getByRole('dialog', { name: 'Create a project' })
    await dialog.waitFor()
    await page.keyboard.press('Escape')
    await dialog.waitFor({ state: 'hidden' })
    assert.equal(await create.evaluate(element => element === document.activeElement), true)
  })
})

test('New project keeps identity and stack controls aligned and stacks them on narrow screens', async () => {
  await withPage(async page => {
    await page.goto(`${origin}/projects`)
    await page.getByRole('button', { name: 'New project', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'Create a project' })
    const projectName = dialog.getByLabel('Project name')
    const slug = dialog.getByLabel('Project slug')
    const backend = dialog.getByLabel('Backend', { exact: true })
    const frontend = dialog.getByLabel('Frontend', { exact: true })
    const starter = dialog.getByRole('switch', { name: 'Initialize starter app' })
    const next = dialog.getByRole('button', { name: 'Continue to integrations' })
    assert.ok((await dialog.boundingBox()).width >= 960, 'desktop should use the wider modal')
    assert.equal(await next.isDisabled(), true)
    assert.equal(await backend.inputValue(), '.NET')
    assert.equal(await frontend.inputValue(), 'React')
    assert.equal(await starter.isChecked(), true)

    await page.setViewportSize({ width: 878, height: 637 })
    const frame = await dialog.boundingBox()
    const action = await next.boundingBox()
    assert.ok(action.y + action.height <= frame.y + frame.height, 'the primary action fits at the reference size')

    for (const width of [1366, 878, 680, 390, 320]) {
      await page.setViewportSize({ width, height: 640 })
      for (const [first, second] of [[projectName, slug], [backend, frontend]]) {
        const left = await first.boundingBox()
        const right = await second.boundingBox()
        assert.ok(Math.abs(left.height - right.height) <= 1, `control heights should match at ${width}px`)
        if (width > 672) {
          assert.ok(Math.abs(left.y - right.y) <= 1, `controls should share one row at ${width}px`)
          assert.ok(left.x + left.width < right.x, `controls should have separate columns at ${width}px`)
        } else {
          assert.ok(Math.abs(left.x - right.x) <= 1, `controls should share one column at ${width}px`)
          assert.ok(left.y + left.height < right.y, `controls should have separate rows at ${width}px`)
        }
      }
      assert.equal(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth), true, `no modal overflow at ${width}px`)
    }

    await projectName.fill('Room booking')
    assert.equal(await slug.inputValue(), 'room-booking')
    await slug.fill('rooms-demo')
    await projectName.fill('Room booking demo')
    await starter.uncheck()
    await next.click()
    await dialog.getByRole('heading', { name: 'Project integrations' }).waitFor()
    await dialog.getByText('Continue with a local Prism workspace.', { exact: true }).waitFor()
    assert.equal(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth), true)
    await dialog.getByRole('button', { name: 'Back' }).click()
    assert.equal(await slug.inputValue(), 'rooms-demo')
    assert.equal(await starter.isChecked(), false)
    await backend.selectOption('Node.js')
    assert.equal(await starter.isDisabled(), true)
    assert.equal(await starter.isChecked(), false)
  })
})

test('MCP setup demo shows only example credentials and links to the right settings', async () => {
  const unexpectedRequests = []
  let onDemo = false
  let authCase = true
  await withPage(async page => {
    await page.goto(`${origin}/settings/mcp`)
    const tabs = page.getByRole('navigation', { name: 'Connectivity tabs' })
    onDemo = true
    await tabs.getByRole('link', { name: 'MCP setup demo' }).click()
    await tabs.getByRole('link', { name: 'MCP setup demo', current: 'page' }).waitFor()
    const demo = page.getByRole('region', { name: 'How an MCP connection is set up' })
    const figma = demo.getByRole('article', { name: 'Figma Remote MCP' })
    const grafana = demo.getByRole('article', { name: 'Grafana MCP' })
    const github = demo.getByRole('article', { name: 'GitHub Projects MCP' })
    await figma.getByText('Connected to MCP', { exact: true }).waitFor()
    await grafana.getByText('Token required', { exact: true }).waitFor()
    await github.getByText('Not connected', { exact: true }).waitFor()
    await figma.getByText('https://mcp.figma.com/mcp', { exact: true }).waitFor()
    await grafana.getByText('X-Grafana-Service-Account-Token', { exact: true }).waitFor()
    await github.getByText('projects_get', { exact: true }).waitFor()
    const masked = await demo.locator('.mcp-demo-mask').allTextContents()
    assert.equal(masked.length, 5)
    assert.ok(masked.every(value => /^(Bearer )?•{12}$/.test(value)))
    assert.doesNotMatch(await demo.innerHTML(), /hidden-fixture-value|type="password"/)
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true)
    assert.deepEqual(unexpectedRequests, [])
    onDemo = false
    await figma.getByRole('link', { name: 'Open Figma Remote MCP settings' }).click()
    await page.waitForURL('**/settings/mcp?provider=figma-mcp')
    await page.getByLabel('Connection method').waitFor()
    assert.equal(await page.getByLabel('Connection method').inputValue(), 'mcp')
    authCase = false
    await page.reload()
    await page.getByText('Ask a manager to configure connections.', { exact: true }).waitFor()
    await page.goto(`${origin}/settings/mcp?tab=mcp-demo`)
    await page.getByText('Ask a manager to configure connections.', { exact: true }).waitFor()
    assert.equal(await demo.count(), 0)
  }, async (path, request) => {
    if (onDemo && request.method() !== 'GET') unexpectedRequests.push(path)
    if (path === '/api/v1/auth/session' && !authCase) return { json: { ...account, canManageWorkstation: false } }
    if (path === '/api/v1/mcp/profiles') return { json: [{ provider: 'Figma', enabled: true, status: 'Connected', endpoint: 'https://mcp.figma.com/mcp',
      authorizationConfigured: true, scope: 'global', clientSecret: 'hidden-fixture-value' }] }
    if (path === '/api/v1/mcp/github/status') return { json: { configured: true, connected: false } }
    if (path === '/api/v1/mcp/grafana/status') return { json: { configured: false, state: 'NotConnected' } }
  }, { width: 390, height: 768 })
})

test('provider shortcuts stay visible through a timeout and only fresh checks turn green', async () => {
  let scenario = 'healthy'
  const providers = ['/api/v1/mcp/github/status', '/api/v1/mcp/grafana/status', '/api/v1/mcp/penpot/status']
  const hydrated = '2026-12-30T12:00:00Z'
  await withPage(async page => {
    await page.clock.install({ time: new Date(hydrated) })
    await page.goto(`${origin}/settings/mcp?provider=github`)
    const shortcuts = page.getByRole('list', { name: 'Provider shortcuts' })
    await shortcuts.getByRole('link', { name: 'GitHub (MCP verified)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Grafana (Dashboard search verified)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Penpot (Account API verified)' }).waitFor()

    scenario = 'degraded'
    await page.clock.fastForward(16_000)
    await shortcuts.getByRole('link', { name: 'GitHub (Verification timed out · will retry)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Grafana (Local MCP unavailable · will retry)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Penpot (Verification pending)' }).waitFor()
    assert.equal(await shortcuts.locator('.connection-led[data-unverified]').count(), 3)
    assert.equal(await page.getByRole('button', { name: 'Connect GitHub', exact: true }).count(), 0)

    scenario = 'recovered'
    await page.clock.fastForward(16_000)
    await shortcuts.getByRole('link', { name: 'GitHub (MCP verified)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Grafana (Dashboard search verified)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Penpot (Account API verified)' }).waitFor()

    scenario = 'rejected'
    await page.clock.fastForward(16_000)
    await shortcuts.getByRole('link', { name: 'GitHub (Sign-in required)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Grafana (Token rejected or expired)' }).waitFor()
    await shortcuts.getByRole('link', { name: 'Penpot (Token invalid or expired)' }).waitFor()
    await page.getByRole('button', { name: 'Connect GitHub', exact: true }).waitFor()
    assert.equal(await shortcuts.locator('.connection-led[data-unverified]').count(), 3)
  }, async (path, request) => {
    if (!providers.includes(path)) return
    assert.equal(request.method(), 'GET')
    const checkedAt = scenario === 'degraded' && path === providers[2] ? '2026-12-30T11:55:00Z'
      : scenario === 'recovered' || scenario === 'rejected' ? '2026-12-30T12:00:30Z' : hydrated
    const state = scenario === 'degraded' ? (['ReadTimedOut', 'Unavailable', 'Connected'][providers.indexOf(path)])
      : scenario === 'rejected' ? (['SignInRequired', 'TokenRejected', 'SignInRequired'][providers.indexOf(path)]) : 'Connected'
    return { json: { configured: true, canEdit: true, source: 'Local', sessionSaved: true, connected: state === 'Connected', state, checkedAt } }
  })
})

test('an open board rechecks automatically after a temporary provider failure', async () => {
  let reads = 0
  const boardPath = `${api}/tracker/v1/board/read`
  await withPage(async page => {
    await page.clock.install()
    await page.goto(`${origin}${projectPath}/features?view=board`)
    await page.getByText('Fixture card', { exact: true }).waitFor()
    const move = page.getByRole('button', { name: 'Move Fixture card to another status' })
    await page.getByRole('button', { name: 'Refresh board', exact: true }).click()
    await page.getByText(/Prism will recheck automatically/).waitFor()
    assert.equal(await move.isDisabled(), true)
    await page.clock.fastForward(31_000)
    await page.getByText('Last confirmed at', { exact: false }).waitFor()
    assert.equal(await move.isEnabled(), true)
    assert.equal(reads, 3)
  }, async (path, request) => {
    if (path !== boardPath) return
    assert.equal(request.method(), 'POST')
    if (++reads === 2) return { status: 504, json: { status: 'ReadTimedOut' } }
  })
})

test('GitHub board keeps the last snapshot read-only during rate limiting and backs off for three minutes', async () => {
  const boardPath = `${api}/tracker/v1/board/read`
  let reads = 0
  await withPage(async page => {
    await page.clock.install()
    await page.goto(`${origin}${projectPath}/features?view=board`)
    const card = page.getByText('Fixture card', { exact: true })
    const importIssues = page.getByRole('button', { name: 'Import issues into Prism', exact: true })
    await card.waitFor()
    await page.getByRole('button', { name: 'Refresh board', exact: true }).click()
    await page.getByText('GitHub is rate limiting reads. Wait before refreshing.', { exact: true }).waitFor()
    assert.equal(await card.isVisible(), true)
    assert.equal(await importIssues.isDisabled(), true)
    await page.clock.fastForward(179_000)
    assert.equal(reads, 2)
    await page.clock.fastForward(2_000)
    await page.getByText('Last confirmed at', { exact: false }).waitFor()
    await page.waitForFunction(() => Array.from(document.querySelectorAll('button')).some(button =>
      button.textContent.trim() === 'Import issues into Prism' && !button.disabled))
    assert.equal(reads, 3)
    assert.equal(await importIssues.isEnabled(), true)
  }, async (path, request) => {
    if (path !== boardPath) return
    assert.equal(request.method(), 'POST')
    if (++reads === 2) return { status: 429, json: { status: 'RateLimited' } }
  })
})

test('Tracker settings is reachable from Features and project GitHub Connections', async () => {
  await withPage(async page => {
    const trackerUrl = `${origin}${projectPath}/features?view=tracker`
    await page.goto(`${origin}${projectPath}/features`)
    await page.getByRole('link', { name: 'Tracker settings', exact: true }).click()
    await page.waitForURL(trackerUrl)
    await page.getByRole('heading', { name: 'Tracker settings', exact: true }).waitFor()

    await page.goto(`${origin}${projectPath}/connections?provider=github`)
    await page.getByRole('region', { name: 'GitHub Projects', exact: true }).getByRole('link', { name: 'Tracker settings', exact: true }).click()
    await page.waitForURL(trackerUrl)
  })
})

test('New project shows connection, creation and starter progress without claiming preview readiness', async () => {
  const connection = gate()
  const create = gate()
  const setup = gate()
  const preview = gate()
  const projectWithStarter = { ...project, version: 1, starterTemplate: 'dotnet-react', gitHubRepository: 'example/room-booking',
    deliverySetup: { status: 'SetupRequired', repository: 'example/room-booking' } }
  await withPage(async page => {
    await page.goto(`${origin}/projects`)
    await page.getByRole('button', { name: 'New project', exact: true }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('Project name').fill('Room booking')
    await dialog.getByRole('button', { name: 'Continue to integrations' }).click()
    await dialog.getByRole('switch', { name: 'Create private GitHub repo and board' }).click()
    assert.equal(await dialog.getByRole('switch', { name: 'Automatically sync Prism features to GitHub Projects' }).isChecked(), true)
    await dialog.getByRole('status').filter({ hasText: 'Checking GitHub…' }).locator('.prism-spinner').waitFor()
    assert.equal(await dialog.getByRole('button', { name: 'Create project', exact: true }).isDisabled(), true)
    connection.release({ json: { gitHubOwner: 'example' } })
    await dialog.getByRole('button', { name: 'Create project', exact: true }).click()
    await dialog.getByRole('progressbar', { name: 'Creating your project' }).waitFor()
    await dialog.getByRole('button', { name: 'Creating project…' }).locator('.prism-spinner').waitFor()
    create.release({ status: 201, json: projectWithStarter })
    await dialog.getByRole('progressbar', { name: 'Preparing the local runner and starter' }).waitFor()
    const summary = dialog.getByRole('region', { name: projectWithStarter.name })
    assert.ok((await summary.locator('dt').allTextContents()).includes('Project slug'))
    assert.equal(await summary.getByText(projectWithStarter.slug, { exact: true }).isVisible(), true)
    assert.equal(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth), true)
    assert.equal(await dialog.getByRole('link', { name: 'New feature', exact: true }).count(), 0)
    setup.release({ json: { status: 'CodePublished', repository: 'example/room-booking', commit: delivery.base } })
    await dialog.getByRole('status').filter({ hasText: 'Checking whether App preview is starting…' }).locator('.prism-spinner').waitFor()
    preview.release({ json: { state: 'Ready', source: 'Starter', url: 'http://127.0.0.1:5211/', revision: delivery.base } })
    await dialog.getByText('App preview is ready.', { exact: true }).waitFor()
    assert.equal(await dialog.locator('.prism-spinner').count(), 0)
  }, async (path, request) => {
    if (path === '/api/v1/projects/setup') return connection.result
    if (path === '/api/v1/projects' && request.method() === 'POST') {
      const { backendStack, frontendStack, initializeStarter, setup } = request.postDataJSON()
      assert.deepEqual({ backendStack, frontendStack, initializeStarter }, { backendStack: '.NET', frontendStack: 'React', initializeStarter: true })
      assert.equal(setup.gitHubAutoSync, true)
      return create.result
    }
    if (path === `${api}/setup/delivery`) return setup.result
    if (path === `${api}/app-preview`) return preview.result
    if (path === '/api/v1/mcp/github/status') return { json: { connected: true } }
  }, { width: 390, height: 768 })
})

test('New feature shows progress for runner checks, GitHub checks, plan and approval', async () => {
  const availability = gate()
  const check = gate()
  const draft = gate()
  const execute = gate()
  const plan = `${api}/feature-plans`
  const requestText = 'Reject overlapping reservations.'
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill(requestText)
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    await page.getByRole('progressbar', { name: 'Checking delivery setup' }).waitFor()
    assert.equal(await page.getByRole('button', { name: 'Review plan', exact: true }).count(), 0)
    availability.release({ json: { enabled: true, runner: 'Ready' } })
    await page.getByText('GitHub access', { exact: true }).click()
    await page.getByRole('button', { name: 'Check GitHub access', exact: true }).click()
    await page.getByRole('status').filter({ hasText: 'Verifying the saved repository and board' }).locator('.prism-spinner').waitFor()
    check.release({ json: { repositoryStatus: 'Ready', repositoryBranch: 'main', columns: [], observedAt: stamp } })
    await page.getByRole('button', { name: 'Review plan', exact: true }).click()
    await page.getByRole('progressbar', { name: 'Preparing your plan' }).waitFor()
    const proposal = { ...delivery.proposal, acceptanceCriteria: ['The second reservation is rejected.', 'The first reservation remains saved.'] }
    draft.release({ json: { kind: 'proposal', planId: featureId, base: delivery.base, repository: delivery.repository, proposal } })
    await page.getByText('Not configured · optional for code delivery').waitFor()
    await page.getByLabel('Criterion 2', { exact: true }).fill('The original reservation remains visible.')
    await page.getByRole('button', { name: 'Start implementation', exact: true }).click()
    await page.getByRole('progressbar', { name: 'Submitting approved plan' }).waitFor()
    assert.equal(new URL(page.url()).pathname, `${projectPath}/features/new`)
    execute.release({ status: 202, json: { featureId } })
    await page.waitForURL(`**${featurePath}?tab=delivery`)
  }, async (path, request) => {
    if (path === `${api}/tracker`) return { json: { active: null } }
    if (path === `${plan}/availability`) return availability.result
    if (path === `${plan}/check`) return check.result
    if (path === plan) {
      const body = request.postDataJSON()
      assert.equal(body.request, requestText)
      assert.equal(body.allowIbm, true)
      assert.ok(body.requestId)
      return draft.result
    }
    if (path === `${plan}/${featureId}/execute`) {
      const body = request.postDataJSON()
      assert.equal(body.approved, true)
      assert.deepEqual(body.proposal.acceptanceCriteria, ['The second reservation is rejected.', 'The original reservation remains visible.'])
      return execute.result
    }
  })
})

test('Feature wizard starts a stopped Podman machine in place and rechecks the runner', async () => {
  const start = gate()
  const recheck = gate()
  const runnerStart = `${api}/feature-plans/runner/podman/start`
  const wizard = `${projectPath}/features/new?brief=${featureId}`
  const stopped = { message: 'The local Podman machine is stopped.', canStartPodman: true }
  let starts = 0
  await withPage(async page => {
    await page.goto(`${origin}${wizard}`)
    const panel = page.getByRole('region', { name: 'Delivery setup required' })
    await panel.getByText(stopped.message).waitFor()
    await panel.getByRole('button', { name: 'Start Podman', exact: true }).click()
    await panel.getByRole('progressbar', { name: 'Starting Podman', exact: true }).waitFor()
    await panel.getByRole('button', { name: 'Starting Podman…' }).locator('.prism-spinner').waitFor()
    assert.equal(await panel.getByRole('button', { name: 'Check again' }).isDisabled(), true)
    start.release({ status: 204 })
    await panel.getByRole('progressbar', { name: 'Checking the runner after Podman startup' }).waitFor()
    recheck.release({ json: { enabled: true, runner: 'Ready' } })
    await page.getByRole('button', { name: 'Review plan', exact: true }).waitFor()
    assert.equal(starts, 1)
    assert.equal(page.url(), `${origin}${wizard}`)
    await panel.waitFor({ state: 'hidden' })
  }, async (path, request) => {
    if (path === `${api}/feature-plans/availability`) {
      return starts > 0 ? recheck.result : { json: { enabled: false, runner: 'Unavailable', blocker: 'RunnerUnavailable', runnerDiagnostic: stopped } }
    }
    if (path === runnerStart) {
      assert.equal(request.method(), 'POST')
      starts++
      return start.result
    }
    assert.equal(path.startsWith(`${api}/app-preview`), false, 'The wizard must not depend on app preview')
  })
})

test('Feature wizard shows a connection failure and animates a manual recheck in place', async () => {
  const recheck = gate()
  const running = { message: 'The Podman machine is running, but its rootless connection is not responding.', canStartPodman: false }
  const stopped = { message: 'The local Podman machine is stopped.', canStartPodman: true }
  let checked = false
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new?brief=${featureId}`)
    const panel = page.getByRole('region', { name: 'Delivery setup required' })
    await panel.getByText(running.message).waitFor()
    assert.equal(await panel.getByRole('button', { name: 'Start Podman', exact: true }).count(), 0)
    await panel.getByRole('button', { name: 'Check again' }).click()
    await panel.getByRole('progressbar', { name: 'Checking delivery setup' }).waitFor()
    recheck.release({ json: { enabled: false, runner: 'Unavailable', blocker: 'RunnerUnavailable', runnerDiagnostic: stopped } })
    await panel.getByRole('button', { name: 'Start Podman', exact: true }).waitFor()
  }, async path => {
    if (path !== `${api}/feature-plans/availability`) return
    if (checked) return recheck.result
    checked = true
    return { json: { enabled: false, runner: 'Unavailable', blocker: 'RunnerUnavailable', runnerDiagnostic: running } }
  })
})

test('App preview keeps a visible spinner after Podman accepts a start request', async () => {
  const start = gate()
  const mount = `${api}/app-preview`
  let state = { state: 'PodmanStopped', message: 'Podman is stopped.' }
  await withPage(async page => {
    await page.clock.install()
    await page.emulateMedia({ reducedMotion: 'reduce' })
    await page.goto(`${origin}${projectPath}/preview`)
    await page.getByRole('button', { name: 'Start Podman', exact: true }).click()
    const starting = page.getByRole('progressbar', { name: 'Starting Podman' })
    await starting.waitFor()
    const spinner = page.getByRole('button', { name: 'Starting Podman…' }).locator('.prism-spinner')
    assert.equal(await spinner.evaluate(element => getComputedStyle(element).animationName), 'none')
    state = { state: 'StartingPodman', message: 'Starting the rootless Podman machine in the background…' }
    start.release({ status: 202, json: state })
    await page.getByText(state.message, { exact: true }).waitFor()
    await starting.waitFor()
    state = { state: 'Stopped', message: 'Podman is ready. Start the preview.', canStart: true }
    await page.clock.fastForward(2000)
    await page.getByRole('button', { name: 'Start from checkout', exact: true }).waitFor()
    await starting.waitFor({ state: 'hidden' })
    assert.equal(await page.getByRole('link', { name: 'View live', exact: false }).count(), 0)
  }, async path => {
    if (path === `${mount}/podman/start`) return start.result
    if (path === mount) return { json: state }
  })
})

test('Delivery colors checks green independently and keeps FE failures visible', async () => {
  const endpoint = `${featureApi}/delivery`
  let current = { ...delivery, managed: true, state: 'TestingApi', publication: null }
  await withPage(async page => {
    await page.clock.install()
    await page.goto(`${origin}${featurePath}?tab=delivery`)
    const steps = page.getByRole('list', { name: 'Delivery stages' })
    const ba = steps.getByRole('listitem').filter({ hasText: 'BA (Backend) checks' })
    const fe = steps.getByRole('listitem').filter({ hasText: 'FE (Frontend) checks' })
    await ba.locator('.prism-spinner').waitFor()
    assert.equal(await ba.getAttribute('data-stage'), null)
    assert.equal(await fe.getAttribute('data-stage'), null)
    current = { ...current, state: 'TestingWeb' }
    await page.clock.fastForward(1600)
    await fe.locator('.prism-spinner').waitFor()
    assert.equal(await ba.getAttribute('data-stage'), 'done')
    assert.equal(await ba.evaluate(element => getComputedStyle(element).color === getComputedStyle(element).getPropertyValue('--good').trim()
      || getComputedStyle(element).color === 'rgb(124, 229, 182)'), true)
    assert.equal(await fe.getAttribute('data-stage'), null)
    current = { ...current, state: 'SavingCommit' }
    await page.clock.fastForward(1600)
    await steps.locator('[data-stage="done"]').filter({ hasText: 'FE (Frontend) checks' }).waitFor()
    current = { ...current, state: 'ReadyToPublish', evidence: { run: { status: 'Passed', message: 'Both checks passed', commit: 'b'.repeat(40) } } }
    await page.clock.fastForward(1600)
    const results = page.getByRole('group', { name: 'Check results' })
    await results.locator('.badge-good', { hasText: 'FE (Frontend) checks: Passed' }).waitFor()
    await results.locator('.badge-good', { hasText: 'BA (Backend) checks: Passed' }).waitFor()
    await steps.waitFor({ state: 'hidden' })
    current = { ...current, state: 'Blocked', evidence: { run: { status: 'ChecksFailed', failedStage: 'TestingWeb', message: 'The frontend check failed.' } } }
    await page.reload()
    await results.locator('.badge-warning', { hasText: 'FE (Frontend) checks: Failed' }).waitFor()
    await results.locator('.badge-good', { hasText: 'BA (Backend) checks: Passed' }).waitFor()
    assert.equal(await results.locator('.badge-good', { hasText: 'FE (Frontend)' }).count(), 0)
  }, async path => path === endpoint ? { json: current } : undefined)
})

test('New feature passes the request to optional design and restores it on return', async () => {
  await withPage(async page => {
    const features = `${projectPath}/features`
    await page.goto(`${origin}${features}`)
    await page.getByRole('link', { name: 'New feature', exact: true }).click()
    const request = 'Room overlap rule. '.padEnd(2050, 'x')
    await page.getByLabel('Describe the feature').fill(request)
    assert.equal(await page.getByText('What happens next', { exact: true }).count(), 0)
    assert.equal(await page.getByLabel('Figma frame').count(), 0)
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    assert.equal(await page.getByLabel('Specification', { exact: true }).inputValue(), request.slice(0, 2000))
    await page.getByLabel('Feature name', { exact: true }).fill('Room overlap rule')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByLabel('Design option').selectOption('manual')
    const steps = page.getByRole('list', { name: 'Delivery steps' })
    assert.match(await steps.locator('[aria-current="step"]').innerText(), /Design/)
    assert.equal(await page.getByRole('button', { name: 'Use specification only', exact: true }).count(), 0)
    assert.equal(await page.getByLabel('Provider', { exact: true }).inputValue(), 'PenpotLocal')
    assert.deepEqual(await page.getByLabel('Provider', { exact: true }).locator('option').allTextContents(), ['Penpot'])
    assert.equal(new URL(page.url()).pathname, `${features}/new`)
    for (let i = 0; i < 3; i++) await page.getByRole('button', { name: 'Back', exact: true }).click()
    assert.equal(await page.getByLabel('Describe the feature').inputValue(), request)
  }, async path => path === api ? { json: { ...project, integrations: [{ provider: 'Penpot', state: 'Created', url: 'http://127.0.0.1:9001/' }] } } : undefined)
})

test('A repository access failure still offers reauthorization after checking preview status', async () => {
  const mount = `${api}/app-preview`
  const requests = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/preview`)
    const authorize = page.getByRole('button', { name: 'Authorize GitHub repository access', exact: true })
    await page.getByRole('button', { name: 'Start preview', exact: true }).click()
    await authorize.waitFor()
    const status = page.waitForResponse(response => new URL(response.url()).pathname === mount)
    await page.getByRole('button', { name: 'Check status', exact: true }).click()
    await status
    await authorize.click()
    assert.deepEqual(requests, [{ projectId, createRepository: true, previewAction: 'start' }])
    await page.getByText('Fixture OAuth unavailable.', { exact: true }).waitFor()
  }, async (path, request) => {
    if (path === mount) return { json: { state: 'Stopped', source: 'Starter', canStart: true, repositoryAuthorizationRequired: false } }
    if (path === `${mount}/start`) return { status: 409, json: { code: 'RepositoryAuthorization', title: 'Repository access was refused.' } }
    if (path === '/api/v1/mcp/github/connect') {
      requests.push(request.postDataJSON())
      return { status: 409, json: { title: 'Fixture OAuth unavailable.' } }
    }
  })
})

test('New feature previews Penpot design in the wizard and saves it without a canvas write', async () => {
  const layout = { width: 800, height: 500, background: '#F8FAFC', layers: [
    { kind: 'rect', x: 24, y: 24, width: 752, height: 452, color: '#FFFFFF' },
    { kind: 'text', x: 48, y: 48, width: 360, height: 48, color: '#111827', text: 'Reserve a room', fontSize: 28 },
  ] }
  let saved
  let canvasWrites = 0
  let destinationChecks = 0
  const publicationRequests = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill('Make an accessible room reservation form.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    const brief = page.getByRole('region', { name: 'Feature brief' })
    const specAction = brief.getByRole('button', { name: 'Generate specification with AI' })
    assert.equal(await specAction.evaluate(button => Boolean(button.closest('.panel-heading'))), true)
    await page.getByLabel('Feature name', { exact: true }).fill('Room reservation form')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByLabel('Design option').selectOption('penpot-ai')
    assert.equal(await page.getByRole('link', { name: 'Open Penpot project', exact: true }).getAttribute('href'), 'http://127.0.0.1:9001/')
    await page.getByText('Connect the Penpot editor to save.', { exact: false }).waitFor()
    await page.getByRole('button', { name: 'Check Penpot destination' }).click()
    await page.getByText('Check finished.', { exact: false }).waitFor()
    assert.equal(destinationChecks, 2)
    await page.getByRole('button', { name: 'Generate visual draft with IBM' }).click()
    await page.getByRole('img', { name: 'Proposed Penpot frame' }).waitFor()
    await page.getByText('Prism preview only · not saved in Penpot', { exact: true }).waitFor()
    assert.equal(await page.getByRole('button', { name: 'Save this preview in Penpot' }).count(), 0)
    await page.getByRole('button', { name: 'View full screen' }).click()
    await page.getByRole('dialog', { name: 'Penpot design preview' }).waitFor()
    await page.getByRole('button', { name: 'Close preview' }).click()
    await page.getByRole('button', { name: 'Save design', exact: true }).click()
    assert.equal(saved, undefined)
    await page.reload()
    await page.getByRole('img', { name: 'Selected design preview' }).waitFor()
    await page.getByRole('button', { name: 'Save feature', exact: true }).click()
    await page.waitForURL(`**${featurePath}`)
    const review = page.getByRole('dialog', { name: 'Review GitHub publication' })
    await review.getByText('Reviewed room reservation form.', { exact: true }).waitFor()
    await review.getByRole('button', { name: 'Close', exact: true }).click()
    await review.waitFor({ state: 'hidden' })
    await page.getByRole('link', { name: 'Open design', exact: true }).click()
    await page.waitForURL(`${origin}${featurePath}?tab=design`)
    await page.getByRole('button', { name: 'Regenerate design', exact: true }).waitFor()
    assert.deepEqual(publicationRequests, ['GET'])
    assert.deepEqual(saved.designPreview, layout)
    assert.equal(saved.title, 'Room reservation form')
    assert.equal(canvasWrites, 0)
  }, async (path, request) => {
    if (path === api) return { json: { ...project, integrations: [{ provider: 'Penpot', state: 'Created', url: 'http://127.0.0.1:9001/' }] } }
    if (path === `${api}/feature-briefs/penpot/destination`) {
      destinationChecks++
      return { json: { status: 'PluginNotConnected' } }
    }
    if (path === `${api}/feature-briefs/generate`) return { json: { layout } }
    if (path === `${api}/feature-briefs/penpot` && request.method() === 'POST') canvasWrites++
    if (path === `${api}/feature-briefs`) {
      saved = request.postDataJSON()
      return { status: 201, json: { featureId } }
    }
    if (path === `${featureApi}/delivery` && saved) return { json: { ...delivery, state: 'BriefSaved', manualBrief: true,
      hasDesign: false, publication: null, proposal: { ...delivery.proposal, title: saved.title, description: saved.description } } }
    if (path === `${featureApi}/visual-design` && saved) return { json: { version: 1, lifecycleRevision: 0, layout: saved.designPreview } }
    if (path === `${featureApi}/brief-publication`) {
      publicationRequests.push(request.method())
      return { json: { approval: { repository: 'example/rooms', board: boardUrl, operation: 'CreateAndLink',
        expiresAt: new Date(Date.now() + 60_000).toISOString(), title: 'Room reservation form', body: 'Reviewed room reservation form.', column: 'Todo' } } }
    }
  })
})

test('New feature saves the existing preview to the verified Penpot file without regenerating', async () => {
  const penpotProject = 'http://127.0.0.1:9001/?screen=dashboard-files&team-id=team&project-id=project'
  const penpotPage = 'http://127.0.0.1:9001/?screen=workspace&file-id=file&page-id=page'
  const frameUrl = `${penpotPage}&board-id=frame`
  const layout = { width: 800, height: 500, background: '#FFFFFF', layers: [
    { kind: 'rect', x: 24, y: 24, width: 752, height: 452, color: '#F8FAFC' },
    { kind: 'text', x: 48, y: 48, width: 360, height: 48, color: '#111827', text: 'Reserve a room', fontSize: 28 },
  ] }
  let connected = false
  let generations = 0
  const writes = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill('Add a room reservation form.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByLabel('Feature name', { exact: true }).fill('Room reservation form')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByLabel('Design option').selectOption('penpot-ai')
    assert.equal(await page.getByRole('link', { name: 'Open Penpot project' }).getAttribute('href'), penpotProject)
    await page.getByRole('button', { name: 'Generate visual draft with IBM' }).click()
    await page.getByText('Prism preview only · not saved in Penpot', { exact: true }).waitFor()
    assert.equal(writes.length, 0)
    connected = true
    await page.getByRole('button', { name: 'Check Penpot destination' }).click()
    await page.getByRole('button', { name: 'Save this preview in Penpot' }).click()
    await page.getByText('Saved in Penpot', { exact: true }).waitFor()
    assert.ok((await page.getByRole('link', { name: 'Open frame in Penpot', exact: true }).evaluateAll(links => links.map(link => link.href))).includes(frameUrl))
    assert.equal(generations, 1)
    assert.equal(writes.length, 1)
    assert.equal(writes[0].approved, true)
    assert.equal(writes[0].targetUrl, penpotPage)
    assert.deepEqual(writes[0].layout, layout)
  }, async (path, request) => {
    if (path === api) return { json: { ...project, integrations: [{ provider: 'Penpot', state: 'Created', url: penpotProject }] } }
    if (path === `${api}/feature-briefs/penpot/destination`) return { json: connected
      ? { status: 'Ready', url: penpotPage, fileName: 'Rooms', pageName: 'Home' } : { status: 'PluginNotConnected' } }
    if (path === `${api}/feature-briefs/generate`) {
      generations++
      return { json: { layout } }
    }
    if (path === `${api}/feature-briefs/penpot`) {
      writes.push(request.postDataJSON())
      return { json: { designOperationId: 'test-operation', url: frameUrl, frameId: 'frame' } }
    }
  })
})

test('New feature exposes a grounded specification without a visual design', async () => {
  const idea = 'Fa-mi o lista cu produse pe homepage.'
  const specification = { title: 'Lista de piese auto', description: 'Adaugă catalogul de piese după hero.', criteria: ['Afișează produsele existente.'] }
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill(idea)
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Generate specification with AI' }).click()
    await page.getByRole('button', { name: 'Use suggested specification' }).click()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('heading', { name: 'Overlaps existing work' }).waitFor()
    await page.getByText('Project context used for this draft').click()
    await page.getByRole('link', { name: 'schema · db/schema.sql' }).first().waitFor()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Save specification', exact: true }).click()
    await page.getByRole('heading', { name: specification.title }).waitFor()
    assert.equal(await page.getByText('Design reference selected.').count(), 0)
  }, async (path, request) => {
    if (path !== `${api}/feature-briefs/generate`) return
    assert.equal(request.postDataJSON().idea, idea)
    return { json: { specification, assessment: { fit: 'overlap', summary: 'Extend the current catalog.', evidenceIds: [1], assumptions: [] },
      context: { registry: 'Sampled', repository: 'Ready', schema: 'SampledFromCode', commit: 'a'.repeat(40),
      limited: true, sources: [{ label: 'schema · db/schema.sql', url: 'https://github.com/example/rooms/blob/a/db/schema.sql', evidenceId: 1 }] } } }
  })
})

test('A saved feature reopens Design, regenerates, and exposes the confirmed Penpot link after reload', async () => {
  const penpotProject = 'http://127.0.0.1:9001/?screen=dashboard-files&team-id=team&project-id=project'
  const penpotPage = 'http://127.0.0.1:9001/?screen=workspace&file-id=file&page-id=page'
  const frameUrl = `${penpotPage}&board-id=frame`
  const preview = { width: 800, height: 500, background: '#F8FAFC', layers: [
    { kind: 'text', x: 48, y: 48, width: 400, height: 48, color: '#111827', text: 'Saved reservation draft', fontSize: 28 },
  ] }
  const regenerated = { ...preview, layers: [{ ...preview.layers[0], text: 'Updated reservation design' }] }
  let visual = { version: 1, lifecycleRevision: 0, layout: preview }
  const writes = []
  const visualPath = `${featureApi}/visual-design`
  await withPage(async page => {
    await page.goto(`${origin}${featurePath}`)
    const openProject = page.getByRole('link', { name: 'Open project in Penpot', exact: true })
    assert.equal(await openProject.getAttribute('href'), penpotProject)
    await page.getByRole('link', { name: 'Open design', exact: true }).click()
    await page.waitForURL(`${origin}${featurePath}?tab=design`)
    const design = page.getByRole('region', { name: 'Visual design iterations' })
    await design.getByRole('heading', { name: 'Preview saved in Prism', exact: true }).waitFor()
    assert.equal(await design.getByRole('link', { name: 'Open project in Penpot' }).getAttribute('href'), penpotProject)
    assert.equal(await design.getByRole('link', { name: 'Open frame in Penpot', exact: true }).count(), 0)
    await design.getByLabel('Design notes (optional)').fill('Keep the heading visible.')
    await design.getByRole('button', { name: 'Regenerate design', exact: true }).click()
    const generating = design.getByRole('button', { name: 'Generating…', exact: true })
    await generating.waitFor()
    assert.equal(await generating.getAttribute('aria-busy'), 'true')
    assert.equal(await generating.isDisabled(), true)
    assert.equal(await generating.evaluate(button => getComputedStyle(button, '::before').animationName), 'prism-spin')
    await page.emulateMedia({ reducedMotion: 'reduce' })
    assert.equal(await generating.evaluate(button => getComputedStyle(button, '::before').animationName), 'none')
    await page.emulateMedia({ reducedMotion: 'no-preference' })
    await design.getByRole('img', { name: 'Proposed feature design' }).getByText('Updated reservation design').waitFor()
    await design.getByRole('button', { name: 'Check destination', exact: true }).click()
    assert.equal(await design.getByRole('link', { name: 'Open destination in Penpot' }).getAttribute('href'), penpotPage)
    await design.getByRole('button', { name: 'Save design to Penpot', exact: true }).click()
    const checking = design.getByRole('button', { name: 'Checking Penpot destination…', exact: true })
    await checking.waitFor()
    assert.equal(await checking.getAttribute('aria-busy'), 'true')
    assert.equal(await design.getByRole('button', { name: 'Check destination' }).getAttribute('aria-busy'), 'false')
    assert.equal(writes.length, 0)
    await page.getByRole('dialog', { name: 'Create frame in Penpot?' }).getByRole('button', { name: 'Create or confirm frame', exact: true }).click()
    assert.equal(await design.getByRole('link', { name: 'Open frame in Penpot', exact: true }).getAttribute('href'), frameUrl)
    assert.equal(writes.length, 1)
    await page.goto(`${origin}${featurePath}`)
    assert.equal(await page.getByRole('link', { name: 'Open frame in Penpot', exact: true }).getAttribute('href'), frameUrl)
    await page.getByRole('link', { name: 'Implement feature' }).click()
    await page.getByRole('link', { name: 'Back to design', exact: true }).click()
    await page.waitForURL(`${origin}${featurePath}?tab=design`)
    assert.equal(await design.getByRole('link', { name: 'Open frame in Penpot', exact: true }).getAttribute('href'), frameUrl)
  }, async (path, request) => {
    if (path === api) return { json: { ...project, integrations: [{ provider: 'Penpot', state: 'Created', url: penpotProject }] } }
    if (path === `${featureApi}/delivery`) return { json: { ...delivery, state: 'BriefSaved', publication: null } }
    if (path === visualPath) return { json: visual }
    if (path === `${visualPath}/generate`) {
      assert.equal(request.postDataJSON().notes, 'Keep the heading visible.')
      await new Promise(resolve => setTimeout(resolve, 850))
      return { json: regenerated }
    }
    if (path === `${visualPath}/destination`) {
      await new Promise(resolve => setTimeout(resolve, 650))
      return { json: { status: 'Ready', url: penpotPage, name: 'Homepage' } }
    }
    if (path === `${visualPath}/create`) {
      const body = request.postDataJSON()
      assert.equal(body.approved, true)
      assert.equal(body.url, penpotPage)
      assert.deepEqual(body.layout, regenerated)
      writes.push(body)
      const frame = { provider: 'PenpotLocal', url: frameUrl }
      visual = { ...visual, operation: body.operation, frame, layout: regenerated, implementationPenpotUrl: frameUrl }
      return { json: frame }
    }
  })
})

test('A saved preview uses the configured Penpot file and saves in one click without an editor session', async () => {
  const penpot = 'http://127.0.0.1:9001/'
  const space = `${penpot}?screen=dashboard-files&team-id=team&project-id=project`
  const file = `${penpot}?screen=workspace&file-id=file&team-id=team`
  const destination = `${file}&page-id=page`
  const frame = { provider: 'PenpotLocal', url: `${destination}&board-id=frame` }
  const layout = { width: 800, height: 500, background: '#FFFFFF', layers: [
    { kind: 'text', x: 48, y: 48, width: 320, height: 48, color: '#111827', text: 'Existing design', fontSize: 28 },
  ] }
  let visual = { layout, version: 1, lifecycleRevision: 0 }
  const visualPath = `${featureApi}/visual-design`
  await withPage(async page => {
    await page.goto(`${origin}${featurePath}?tab=design`)
    const design = page.getByRole('region', { name: 'Visual design iterations' })
    assert.equal(await design.getByRole('link', { name: 'Open destination in Penpot' }).getAttribute('href'), destination)
    await design.getByRole('button', { name: 'Save design to Penpot', exact: true }).click()
    await design.getByRole('link', { name: 'Open frame in Penpot', exact: true }).waitFor()
    assert.equal(await page.getByRole('dialog').count(), 0)
    await page.reload()
    assert.equal(await design.getByRole('link', { name: 'Open frame in Penpot', exact: true }).getAttribute('href'), frame.url)
    await page.goto(`${origin}${projectPath}/connections?settings=1&provider=penpot`)
    const settings = page.getByRole('region', { name: 'Spațiul Penpot al proiectului' })
    assert.equal(await settings.getByRole('link', { name: space }).getAttribute('href'), space)
    assert.equal(await settings.getByRole('link', { name: 'Deschide fișierul de design' }).getAttribute('href'), file)
  }, async (path, request) => {
    if (path === api) return { json: { ...project, integrations: [{ provider: 'Penpot', state: 'Created', url: space, canvasUrl: file }] } }
    if (path === visualPath) return { json: visual }
    if (path === `${visualPath}/destination`) {
      if (!visual.frame) assert.deepEqual(request.postDataJSON(), { provider: 'PenpotLocal', url: file, direct: true })
      return { json: { status: 'Ready', url: destination, name: 'Home', direct: true } }
    }
    if (path === `${visualPath}/create`) {
      assert.deepEqual(request.postDataJSON().layout, layout)
      assert.equal(request.postDataJSON().approved, true)
      assert.equal(request.postDataJSON().direct, true)
      visual = { ...visual, frame, implementationPenpotUrl: frame.url }
      return { json: frame }
    }
  })
})

test('Implementation reviews the exact Penpot board and its applied tokens by default', async () => {
  const url = 'http://127.0.0.1:9001/?screen=workspace&file-id=11111111-1111-4111-8111-111111111111&page-id=22222222-2222-4222-8222-222222222222&board-id=33333333-3333-4333-8333-333333333333'
  const requests = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new?brief=${featureId}`)
    const toggle = page.getByRole('switch', { name: 'Use the reviewed Penpot design in code' })
    assert.equal(await toggle.isChecked(), true)
    assert.equal(await page.getByRole('link', { name: 'Open frame in Penpot' }).getAttribute('href'), url)
    await page.getByRole('button', { name: 'Review plan' }).click()
    await page.getByText('Applied Penpot tokens').click()
    await page.getByText('color.brand.accent', { exact: true }).waitFor()
    await page.getByText('Penpot reference CSS').click()
    await page.getByText('.card { border-radius: 8px; }', { exact: true }).waitFor()
    assert.deepEqual(requests, [{ usePenpot: true, penpotUrl: url }])
  }, async (path, request) => {
    if (path === `${api}/feature-plans/availability`) return { json: { enabled: true, runner: 'Ready' } }
    if (path === `${featureApi}/visual-design`) return { json: { implementationPenpotUrl: url } }
    if (path === `${featureApi}/implementation-plan`) {
      requests.push(request.postDataJSON())
      return { json: { kind: 'proposal', planId: featureId, base: delivery.base, repository: delivery.repository, proposal: delivery.proposal,
        designContext: { url, revision: 12, observedAt: new Date().toISOString(), design: { width: 800, height: 500,
          layers: [{ type: 'board', name: 'Homepage' }], appliedTokens: [{ layer: 0, property: 'fill', name: 'color.brand.accent', value: '#ee4400' }],
          css: '.card { border-radius: 8px; }', limited: false } } } }
    }
  })
})

test('New feature saves the selected design before preparing a plan for that same brief', async () => {
  const savedBrief = gate()
  const title = 'Accessible reservation form'
  const description = 'Keep the labels visible on the reservation form.'
  const proposal = { ...delivery.proposal, title, description, acceptanceCriteria: ['Labels are visible.'] }
  const actions = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill(description)
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByLabel('Feature name', { exact: true }).fill(title)
    await page.getByLabel('Specification', { exact: true }).fill(description)
    await page.getByLabel('Acceptance criteria').fill(proposal.acceptanceCriteria[0])
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByLabel('Design option').selectOption('manual')
    const link = 'http://127.0.0.1:9001/?file-id=11111111-1111-4111-8111-111111111111&page-id=22222222-2222-4222-8222-222222222222'
    await page.getByLabel('Design link', { exact: true }).fill(link)
    await page.getByRole('button', { name: 'Back', exact: true }).click()
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    assert.equal(await page.getByLabel('Design link', { exact: true }).inputValue(), link)
    await page.getByRole('button', { name: 'Save design', exact: true }).click()
    await page.getByRole('heading', { name: 'Review feature', exact: true }).waitFor()
    assert.deepEqual(actions, [])
    await page.getByRole('button', { name: 'Save and prepare implementation', exact: true }).click()
    await page.getByRole('button', { name: 'Saving…', exact: true }).waitFor()
    savedBrief.release({ status: 201, json: { featureId } })
    await page.waitForURL(`**/features/new?brief=${featureId}`)
    await page.getByText('Setup is ready. Select Review plan to prepare the plan for this saved feature.').waitFor()
    assert.deepEqual(actions, ['save'])
    await page.getByRole('button', { name: 'Review plan', exact: true }).click()
    await page.getByRole('heading', { name: 'Review your plan', exact: true }).waitFor()
    const criterion = page.getByLabel('Criterion 1', { exact: true })
    assert.equal(await criterion.inputValue(), 'Labels are visible.')
    assert.equal(await criterion.getAttribute('readonly'), '')
    await page.getByRole('button', { name: 'Start implementation', exact: true }).waitFor()
    assert.deepEqual(actions, ['save', 'plan'])
  }, async (path, request) => {
    if (path === api) return { json: { ...project, integrations: [{ provider: 'Penpot', state: 'Created', url: 'http://127.0.0.1:9001/' }] } }
    if (path === `${api}/feature-plans/availability`) return { json: { enabled: true, runner: 'Ready' } }
    if (path === `${api}/feature-briefs`) {
      actions.push('save')
      const body = request.postDataJSON()
      assert.equal(body.title, title)
      assert.equal(body.description, description)
      assert.deepEqual(body.criteria, proposal.acceptanceCriteria)
      assert.equal(body.designProvider, 'PenpotLocal')
      assert.ok(body.requestId)
      return savedBrief.result
    }
    if (path === `${featureApi}/implementation-plan`) {
      actions.push('plan')
      assert.deepEqual(request.postDataJSON(), { usePenpot: false })
      return { json: { kind: 'proposal', planId: featureId, base: delivery.base, repository: delivery.repository, proposal } }
    }
    if (path === `${api}/feature-plans` || path.endsWith('/execute') || path.endsWith('/brief-publication')) actions.push(path)
  })
})

test('Delivery tests the managed feature and queues adjustments against the exact tested head', async () => {
  const head = 'b'.repeat(40)
  const path = `${featureApi}/delivery`
  const tested = { ...delivery, state: 'ReadyToPublish', managed: true, canRequestRevision: true, publication: null,
    evidence: { diff: 'diff --git a/example b/example', run: { status: 'Passed', commit: head, branch: 'feature/rooms', message: 'Verified' } } }
  let current = tested
  let preview = { state: 'Stopped', message: 'Preview is stopped.', canStart: true }
  let adjustment
  await withPage(async page => {
    await page.goto(`${origin}${featurePath}?tab=delivery`)
    await page.getByRole('button', { name: 'Test local feature' }).click()
    await page.getByRole('link', { name: 'Open local preview' }).waitFor()
    await page.getByRole('button', { name: 'Request adjustment' }).click()
    const dialog = page.getByRole('dialog', { name: 'Request an adjustment' })
    assert.equal(await dialog.getByRole('button', { name: 'Reimplement feature' }).isDisabled(), true)
    await dialog.getByLabel('What should change?').fill('Make the footer more compact.')
    await dialog.getByRole('button', { name: 'Reimplement feature' }).click()
    await dialog.waitFor({ state: 'hidden' })
    assert.deepEqual(adjustment, { approved: true, base: tested.base, head, feedback: 'Make the footer more compact.' })
    await page.getByRole('progressbar', { name: 'Queued' }).waitFor()
    assert.equal(await page.getByRole('button', { name: 'Review changes and publish' }).count(), 0)
  }, async (route, request) => {
    if (route === path) return { json: current }
    if (route === `${path}/branch-preview`) return { json: preview }
    if (route === `${path}/branch-preview/start`) {
      assert.deepEqual(request.postDataJSON(), { head })
      preview = { state: 'Ready', message: 'Preview ready.', canStop: true, url: 'http://127.0.0.1:5182/', featureId, revision: head }
      return { status: 202, json: preview }
    }
    if (route === `${path}/adjust`) {
      adjustment = request.postDataJSON()
      current = { ...tested, state: 'Queued', evidence: null, canRequestRevision: false, revisionPendingPublication: true, revisionFromHead: head }
      return { status: 202, json: { featureId } }
    }
  })
})

test('Delivery offers a new local preview and an explicit PR update for a tested adjustment', async () => {
  const previous = 'b'.repeat(40)
  const revised = 'c'.repeat(40)
  const path = `${featureApi}/delivery`
  let pushed = 0
  let previewRequest
  await withPage(async page => {
    await page.goto(`${origin}${featurePath}?tab=delivery`)
    await page.getByRole('button', { name: 'Test local feature' }).click()
    await page.getByRole('link', { name: 'Open local preview' }).waitFor()
    assert.deepEqual(previewRequest, { head: revised })
    assert.equal(await page.getByRole('button', { name: 'Review and merge' }).count(), 0)
    await page.getByRole('button', { name: 'Review changes and update PR' }).click()
    await page.getByRole('button', { name: 'Push update to this PR' }).waitFor()
    assert.equal(pushed, 0)
  }, async (route, request) => {
    if (route === path) return { json: { ...delivery, state: 'ReadyToPublish', managed: true, revisionPendingPublication: true,
      evidence: { diff: 'diff --git a/example b/example', run: { status: 'Passed', commit: revised, branch: 'prism/revision-demo', message: 'Verified' } } } }
    if (route === `${path}/pull/read`) return { json: { status: 'ReadSucceeded', pull: { number: 1, state: 'open', head: previous,
      base: delivery.base, currentMain: delivery.base, mergeable: true, draft: false, observedAt: stamp } } }
    if (route === `${path}/branch-preview`) return { json: { state: 'Stopped', message: 'Preview is stopped.', canStart: true } }
    if (route === `${path}/branch-preview/start`) {
      previewRequest = request.postDataJSON()
      return { status: 202, json: { state: 'Ready', message: 'Preview ready.', url: 'http://127.0.0.1:5214/', featureId, revision: revised } }
    }
    if (route === `${path}/publish`) pushed++
  })
})

test('The merge review offers repository reauthorization when GitHub access is lost', async () => {
  const path = `${featureApi}/delivery`
  const head = delivery.publication.pullRequest.head
  const attempts = []
  let authorized = true
  let oauthRequest
  await withPage(async page => {
    await page.goto(`${origin}${featurePath}?tab=delivery`)
    await page.getByRole('button', { name: 'Review and merge', exact: true }).click()
    const dialog = page.getByRole('dialog', { name: 'Review PR #1 before merging' })
    await dialog.getByRole('button', { name: 'Merge into main', exact: true }).click()
    await dialog.getByText('Repository access is required.', { exact: true }).waitFor()
    await dialog.getByRole('button', { name: 'Authorize GitHub repository access', exact: true }).click()
    await dialog.getByText('Fixture OAuth unavailable.', { exact: true }).waitFor()
    assert.deepEqual(attempts, [{ approved: true, number: 1, base: delivery.base, head }])
    assert.deepEqual(oauthRequest, { projectId, createRepository: true, returnToSetup: true, publicationFeature: featureId })
  }, async (route, request) => {
    if (route === path) return { json: { ...delivery, managed: true,
      evidence: { diff: 'diff --git a/example b/example', run: { status: 'Passed', commit: head, branch: 'feature/rooms', message: 'Verified' } } } }
    if (route === `${path}/pull/read`) return { json: authorized ? { status: 'ReadSucceeded', pull: { number: 1, state: 'open', head,
      base: delivery.base, currentMain: delivery.base, mergeable: true, draft: false, observedAt: stamp } } : { status: 'SignInRequired' } }
    if (route === `${path}/merge`) {
      attempts.push(request.postDataJSON())
      authorized = false
      return { status: 409, json: { code: 'RepositoryAuthorization', title: 'Repository access is required.' } }
    }
    if (route === '/api/v1/mcp/github/connect') {
      oauthRequest = request.postDataJSON()
      return { status: 409, json: { title: 'Fixture OAuth unavailable.' } }
    }
  })
})

test('Project Specs lets a manager approve a protected behavior and review its history', async () => {
  const path = `${api}/specs`
  let revisions = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/details`)
    const section = page.getByRole('region', { name: 'Project Specs' })
    await section.getByRole('button', { name: 'Create Project Specs' }).click()
    const dialog = page.getByRole('dialog', { name: 'Approve Project Specs' })
    await dialog.getByLabel('Product goal').fill('Keep the catalog usable.')
    await dialog.getByLabel('Reason for this revision').fill('Protect visible products.')
    await dialog.getByRole('button', { name: 'Add protected behavior' }).click()
    await dialog.getByLabel('Rule name').fill('Keep the existing catalog')
    await dialog.getByLabel('Behavior to preserve').fill('Adding a product preserves existing products.')
    await dialog.getByRole('button', { name: 'Approve revision' }).click()
    await section.getByText('Approved · revision 1', { exact: true }).waitFor()
    await section.getByText('Revision history', { exact: true }).click()
    await section.getByText(/^Revision 1 ·/).click()
    await section.getByText('Protect visible products.', { exact: true }).waitFor()
  }, async (route, request) => {
    if (route !== path) return
    if (request.method() === 'GET') return { json: { revisions } }
    assert.equal(request.method(), 'PUT')
    const input = request.postDataJSON()
    assert.deepEqual(input, { expectedRevision: 0, document: { goal: 'Keep the catalog usable.', reason: 'Protect visible products.',
      rules: [{ title: 'Keep the existing catalog', behavior: 'Adding a product preserves existing products.', kind: 'manual' }] } })
    revisions = [{ revision: 1, approvedAt: stamp, document: input.document }]
    return { json: revisions[0] }
  })
})

test('Project intelligence lets a manager turn semantic analysis off without disabling local discovery', async () => {
  let enabled = true
  let semanticCalls = 0
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/details`)
    const setting = page.getByRole('switch', { name: 'Semantic conflict analysis' })
    assert.equal(await setting.isChecked(), true)
    await Promise.all([
      page.waitForResponse(response => response.url().endsWith('/feature-memory/settings') && response.request().method() === 'PUT'),
      setting.click(),
    ])
    await page.locator('[role="switch"]:not(:checked)').waitFor()
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill('Reject overlapping reservations.')
    await page.getByText('Semantic analysis is off. Local discovery remains available.').waitFor()
    await page.getByText('1 feature records checked locally. No match in the checked records.').waitFor()
    assert.equal(await page.getByRole('button', { name: 'Analyze conflicts with AI' }).count(), 0)
    assert.equal(semanticCalls, 0)
  }, async (path, request) => {
    if (path === `${api}/feature-memory/settings`) {
      if (request.method() === 'PUT') {
        assert.deepEqual(request.postDataJSON(), { enabled: false, expected: true })
        enabled = false
      }
      return { json: { enabled, allowed: true } }
    }
    if (path === `${api}/feature-memory/check`) return { json: { coverage: 'Checked', sources: 1, matches: [] } }
    if (path === `${api}/feature-memory/semantic`) semanticCalls++
  })
})

test('Code shows the verified repository and its default branch, and offers reconnect when access expires', async () => {
  let authorized = true
  const repository = 'example/rooms'
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/code`)
    const branch = page.getByLabel('Branch', { exact: true })
    assert.equal(await branch.inputValue(), 'main')
    await page.getByRole('button', { name: 'README.md' }).waitFor()
    authorized = false
    await page.getByRole('button', { name: 'Refresh repository' }).click()
    await page.getByRole('button', { name: 'Reconnect GitHub' }).waitFor()
    assert.equal(await branch.count(), 0)
    assert.equal(await page.getByRole('button', { name: 'README.md' }).count(), 0)
    assert.equal(await page.getByRole('link', { name: repository, exact: true }).getAttribute('href'), `https://github.com/${repository}`)
  }, async path => {
    if (path === api) return { json: { ...project, gitHubRepository: repository } }
    if (path === `${api}/code/repository/branches`) return { json: authorized ? { status: 'Ready', defaultBranch: 'main', items: ['main'] }
      : { status: 'RepositoryAuthorization', items: [] } }
    if (path === `${api}/code/repository`) return { json: { repository, snapshot: { status: 'Ready', commit: delivery.base,
      files: [{ path: 'README.md', previewable: true, size: 32 }] } } }
  })
})

test('Code preview renders each file line as a row and wraps long JSON lines by default', async () => {
  const repository = 'example/rooms'
  const text = '{\r\n  "data": "' + 'x'.repeat(260) + '"\r\n\r\n}\r\n'
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/code`)
    await page.getByRole('button', { name: 'package-lock.json', exact: true }).click()
    const preview = page.locator('.code-lines')
    await preview.waitFor()
    const lines = preview.locator('[data-line]')
    assert.equal(await lines.count(), 4)
    assert.ok((await lines.nth(3).boundingBox()).y > (await lines.first().boundingBox()).y)
    assert.equal(await preview.evaluate(node => node.scrollWidth <= node.clientWidth), true)
    await page.getByRole('switch', { name: 'Wrap lines' }).click()
    assert.equal(await preview.evaluate(node => node.scrollWidth > node.clientWidth), true)
  }, async (path, request) => {
    if (path === api) return { json: { ...project, gitHubRepository: repository } }
    if (path === `${api}/code/repository/branches`) return { json: { status: 'Ready', defaultBranch: 'main', items: ['main'] } }
    if (path === `${api}/code/repository`) return { json: { repository, snapshot: { status: 'Ready', commit: delivery.base,
      ...(new URL(request.url()).searchParams.has('path') ? { excerpts: [{ path: 'package-lock.json', text }] }
        : { files: [{ path: 'package-lock.json', previewable: true, size: text.length }] }) } } }
  })
})

test('GitHub Kanban imports issues only through the scoped action and refreshes their Prism links', async () => {
  let imported = false
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features?view=board`)
    await page.getByRole('button', { name: 'Import issues into Prism' }).click()
    await page.getByText('1 imported · 0 linked to existing features.').waitFor()
    const linked = page.getByRole('link', { name: 'Open in Prism' })
    await linked.waitFor()
    assert.equal(await linked.getAttribute('href'), featurePath)
  }, async (path, request) => {
    if (path === `${api}/tracker/v1/board/import`) {
      assert.equal(request.method(), 'POST')
      imported = true
      return { json: { imported: 1, linked: 0, skipped: 0, truncated: false } }
    }
    if (path === `${api}/tracker/v1/board/read` && imported) return { json: { status: 'Connected', board: { ...board,
      items: board.items.map(item => ({ ...item, linkedFeatureId: featureId })) } } }
  })
})

test('Board preserves card actions during refresh, retains read-only data after timeout, and hides revoked data', async () => {
  const pending = gate()
  let reads = 0
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features?view=board`)
    const card = page.getByText('Fixture card', { exact: true })
    const move = page.getByRole('button', { name: 'Move Fixture card to another status' })
    const link = page.getByRole('button', { name: 'Link existing feature' })
    await move.waitFor()
    await page.getByRole('button', { name: 'Refresh board', exact: true }).click()
    await page.getByText(/Refreshing the GitHub board/).waitFor()
    assert.equal(await move.isEnabled(), true)
    assert.equal(await link.isEnabled(), true)
    await move.click()
    const dialog = page.getByRole('dialog', { name: 'Move Fixture card' })
    await dialog.waitFor()
    pending.release({ status: 503, json: { status: 'ReadTimedOut' } })
    await dialog.getByText(/latest board read could not be confirmed/).waitFor()
    assert.equal(await dialog.getByRole('button', { name: 'Move card' }).isDisabled(), true)
    await dialog.getByRole('button', { name: 'Cancel' }).click()
    await card.waitFor()
    assert.equal(await move.isDisabled(), true)
    assert.equal(await link.isDisabled(), true)
    await page.getByRole('button', { name: 'Refresh board', exact: true }).click()
    await page.getByText('GitHub denied access to the selected board.', { exact: true }).waitFor()
    await card.waitFor({ state: 'hidden' })
    await page.getByRole('button', { name: 'Check board access' }).click()
    await page.getByText('GitHub did not finish the board read in time.', { exact: true }).waitFor()
    assert.equal(await card.count(), 0, 'a later timeout must not resurrect the revoked snapshot')
  }, async path => {
    if (!path.endsWith('/board/read')) return
    reads++
    if (reads === 2) return pending.result
    if (reads === 3) return { status: 403, json: { status: 'AccessDenied' } }
    if (reads === 4) return { status: 503, json: { status: 'ReadTimedOut' } }
  })
})

test('temporary session failure keeps the editor; confirmed expiry conceals protected content', async () => {
  let sessionStatus = 200
  await withPage(async page => {
    await page.clock.install()
    await page.goto(`${origin}${projectPath}/features/design`)
    const specification = page.getByLabel('Specification', { exact: true })
    await specification.fill('Keep this unfinished text.')
    sessionStatus = 503
    await page.clock.fastForward(61_000)
    const interruption = page.getByRole('dialog', { name: 'Workspace temporarily unavailable' })
    await interruption.waitFor()
    assert.equal(new URL(page.url()).pathname, `${projectPath}/features/design`)
    assert.equal(await page.getByRole('heading', { name: 'Sign in to Prism' }).count(), 0)
    sessionStatus = 200
    await interruption.getByRole('button', { name: 'Check again' }).click()
    await interruption.waitFor({ state: 'hidden' })
    assert.equal(await specification.inputValue(), 'Keep this unfinished text.')
    assert.equal(await specification.evaluate(element => element === document.activeElement), true)
    sessionStatus = 401
    await page.clock.fastForward(61_000)
    await page.getByRole('heading', { name: 'Sign in to Prism' }).waitFor()
    assert.equal(await specification.count(), 0)
  }, async path => path === '/api/v1/auth/session' && sessionStatus !== 200 ? { status: sessionStatus, json: {} } : undefined,
  { width: 1280, height: 720 })
})

test('temporary database readiness failure keeps the save dialog mounted', async () => {
  let database = 'ready'
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/new`)
    await page.getByLabel('Describe the feature').fill('A local feature without a runner.')
    await page.getByRole('button', { name: 'Next', exact: true }).click()
    await page.getByRole('button', { name: 'Skip design', exact: true }).click()
    await page.getByRole('button', { name: 'Save feature', exact: true }).click()
    const save = page.getByRole('dialog', { name: 'Save local feature' })
    await save.getByRole('textbox', { name: 'Name', exact: true }).fill('My unfinished feature')
    database = 'unreachable'
    const health = page.waitForResponse(res => res.url() === `${origin}/api/v1/health` && res.status() === 503)
    await page.evaluate(() => window.dispatchEvent(new Event('visibilitychange')))
    await health
    const interruption = page.getByRole('dialog', { name: 'Workspace temporarily unavailable' })
    await interruption.waitFor()
    assert.equal(await page.evaluate(() => {
      const button = [...document.querySelectorAll('dialog button')].find(element => element.textContent.trim() === 'Save feature')
      const { x, y, width, height } = button.getBoundingClientRect()
      const top = document.elementFromPoint(x + width / 2, y + height / 2)
      return top === button || button.contains(top)
    }), false, 'the interruption dialog must intercept clicks to the save dialog')
    database = 'ready'
    await interruption.getByRole('button', { name: 'Check again' }).click()
    await interruption.waitFor({ state: 'hidden' })
    assert.equal(await save.getByRole('textbox', { name: 'Name', exact: true }).inputValue(), 'My unfinished feature')
  }, async path => path === '/api/v1/health' && database !== 'ready' ? { status: 503, json: { database } } : undefined)
})

test('an incomplete publication is checked before a retry is offered', async () => {
  let writes = 0
  let verifications = 0
  const incomplete = { ...delivery, state: 'PublishUnknown', publication: { status: 'PullUnconfirmed', message: 'Pull request not confirmed.' },
    evidence: { run: { status: 'Passed', branch: 'feature/rooms', commit: 'b'.repeat(40), message: 'Checks passed' }, diff: 'diff --git a/file.txt b/file.txt\n@@ -1 +1 @@\n-old\n+new' } }
  await withPage(async page => {
    await page.goto(`${origin}${featurePath}?tab=delivery`)
    const verify = page.getByRole('button', { name: 'Verify publication' })
    const retry = page.getByRole('button', { name: 'Review and retry publishing' })
    await verify.waitFor()
    assert.equal(await retry.count(), 0)
    await verify.click()
    await retry.waitFor()
    await retry.click()
    await page.getByRole('dialog', { name: 'Review tested changes' }).waitFor()
    assert.equal(verifications, 1)
    assert.equal(writes, 0)
  }, async path => {
    if (path === `${featureApi}/delivery`) return { json: incomplete }
    if (path.endsWith('/delivery/publish')) writes++
    if (path.endsWith('/delivery/reconcile')) {
      verifications++
      return { json: { ...incomplete, updatedAt: '2026-12-01T10:01:00Z' } }
    }
  })
})

test('a delayed specification is a suggestion and never overwrites the current editor', async () => {
  const pending = gate()
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/features/design`)
    const idea = page.getByLabel('Your idea', { exact: true })
    const specification = page.getByLabel('Specification', { exact: true })
    await idea.fill('Draft A')
    await page.getByRole('button', { name: 'Generate specification with AI' }).click()
    await page.getByRole('button', { name: 'Reviewing project and drafting…' }).waitFor()
    await idea.fill('Draft B')
    await specification.fill('My latest specification')
    pending.release({ json: { specification: { title: 'Suggested title', description: 'Suggested description', criteria: [] } } })
    await page.getByText(/This suggestion uses your earlier idea/).waitFor()
    assert.equal(await specification.inputValue(), 'My latest specification')
    await page.getByRole('button', { name: 'Use suggested specification' }).click()
    assert.equal(await specification.inputValue(), 'Suggested description')
  }, async path => path === `${api}/feature-briefs/generate` ? pending.result : undefined)
})

test('Ask Prism preserves the next draft and retries the failed message with the same identity', async () => {
  const sessions = `${api}/chat/sessions`
  const current = { id: sessionId, createdAt: stamp, updatedAt: stamp, turnCount: 0 }
  const pending = gate()
  const requests = []
  let turns = []
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/chat`)
    const message = page.getByRole('textbox', { name: 'Message', exact: true })
    await message.fill('What was verified?')
    const send = page.getByRole('button', { name: 'Send', exact: true })
    await send.click()
    await page.getByText('Checking project sources…', { exact: true }).waitFor()
    await message.fill('What remains to do?')
    assert.equal(await send.isDisabled(), true)
    pending.release({ status: 503, json: {} })
    await page.getByRole('button', { name: 'Retry this message' }).click()
    await page.getByText('Fixture response', { exact: true }).waitFor()
    assert.equal(await message.inputValue(), 'What remains to do?')
    assert.equal(requests.length, 2)
    assert.deepEqual(requests[0], requests[1])
    assert.equal(requests[0].intent, 'ai-chat')
    assert.equal(requests[0].allowIbm, true)
    assert.equal(requests[0].verifySources, true)
    assert.equal(requests[0].expectedModel, 'fixture-model')
  }, async (path, request) => {
    if (path === '/api/v1/ai/profiles') return { json: [{ id: 'coding-agents', client: 'opencode', testStatus: 'Ready', modelId: 'fixture-model' }] }
    if (path === sessions) return { json: { items: [current] } }
    if (path === `${sessions}/${sessionId}`) return { json: { session: current, turns, receipts: [] } }
    if (path === `${sessions}/${sessionId}/messages`) {
      const input = request.postDataJSON()
      requests.push(input)
      if (requests.length === 1) return pending.result
      const turn = { id: input.requestId, createdAt: stamp, text: input.text, reply: { origin: 'FeatureFacts', guidance: 'Fixture response' } }
      turns = [turn]
      return { json: turn }
    }
  })
})

test('Ask Prism sends the first message without a session or mode picker', async () => {
  const sessions = `${api}/chat/sessions`
  const session = { id: sessionId, createdAt: stamp, updatedAt: stamp, turnCount: 0 }
  const calls = []
  const pending = gate()
  let turn
  await withPage(async page => {
    await page.goto(`${origin}${projectPath}/chat`)
    const field = page.getByRole('textbox', { name: 'Message', exact: true })
    const send = page.getByRole('button', { name: 'Send', exact: true })
    await field.fill('Ce erori sunt în app noastră?')
    assert.equal(await page.getByRole('switch').count(), 0)
    assert.equal(await page.getByRole('link', { name: 'New feature', exact: true }).count(), 0)
    const [box, button] = await Promise.all([field.boundingBox(), send.boundingBox()])
    assert.ok(button.x >= box.x + box.width)
    await field.press('Control+Enter')
    await page.getByText('Checking project sources…', { exact: true }).waitFor()
    await field.fill('And in the last hour?')
    pending.release()
    await page.getByText('Grafana MCP · fixture runtime result.', { exact: true }).waitFor()
    assert.deepEqual(calls, ['create', 'send'])
    assert.equal(await field.inputValue(), 'And in the last hour?')
  }, async (path, request) => {
    if (path === sessions && request.method() === 'POST') { calls.push('create'); return { status: 201, json: session } }
    if (path === sessions) return { json: { items: turn ? [session] : [] } }
    if (path === `${sessions}/${sessionId}`) return { json: { session, turns: turn ? [turn] : [], receipts: [] } }
    if (path === `${sessions}/${sessionId}/messages`) {
      calls.push('send')
      const input = request.postDataJSON()
      assert.equal(input.intent, 'feature-facts')
      assert.equal(input.verifySources, true)
      assert.equal(input.allowIbm, undefined)
      await pending.result
      turn = { id: input.requestId, createdAt: stamp, text: input.text, reply: { origin: 'MonitoringErrors', guidance: 'Grafana MCP · fixture runtime result.' } }
      return { json: turn }
    }
  })
})
