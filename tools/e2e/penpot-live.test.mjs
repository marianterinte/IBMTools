import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const penpot = 'http://127.0.0.1:9001'
const prism = 'https://localhost:5082'

test('Live Penpot provisions the project file and retains feature frames and design assets after reload', {
  skip: process.env.PRISM_PENPOT_LIVE !== '1' || process.env.PRISM_CORE_DISPOSABLE !== '1', timeout: 210_000,
}, async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: true })
  try {
    const context = await browser.newContext()
    const editor = await context.newPage()
    editor.setDefaultTimeout(16_000)
    const suffix = randomUUID().slice(0, 8)
    const title = `Prism E2E frame ${suffix}`
    const email = `prism-canvas-${suffix}@example.test`
    const password = `Prism1!${randomUUID()}`
    async function connectPlugin(tab) {
      await tab.bringToFront()
      const plugin = tab.frameLocator('iframe')
      const connect = plugin.getByRole('button', { name: /connect mcp server/i, exact: true })
      const status = plugin.locator('#connection-status')
      // The iframe button is rendered before its module registers the event handler.
      for (let attempt = 0; attempt < 3; attempt++) {
        await connect.click()
        try { await plugin.locator('#connection-status:not([data-status="idle"])').waitFor({ timeout: 1500 }); break }
        catch (error) { if (attempt === 2 || await status.getAttribute('data-status') !== 'idle') throw error }
      }
      try { await plugin.getByRole('button', { name: 'Disconnect MCP Server', exact: true }).waitFor() }
      catch (error) {
        const status = await plugin.locator('#status-text').textContent({ timeout: 2000 }).catch(() => 'unavailable')
        throw new Error(`Penpot plugin did not connect: ${status}`, { cause: error })
      }
    }
    async function executeCode(code) {
      const reply = await fetch('http://[::1]:4401/mcp', { method: 'POST', headers: { Accept: 'application/json, text/event-stream',
        'Content-Type': 'application/json', 'MCP-Protocol-Version': '2025-11-25' }, body: JSON.stringify({ jsonrpc: '2.0', id: 1,
        method: 'tools/call', params: { name: 'execute_code', arguments: { code } } }) })
      assert.ok(reply.ok, `MCP returned HTTP ${reply.status}`)
      const body = await reply.text()
      const event = body.split(/\r?\n/).find(line => line.startsWith('data: '))
      const envelope = JSON.parse(event ? event.slice(6) : body)
      const result = envelope.result?.content?.[0]?.text
      assert.ok(result?.startsWith('{'), result ?? envelope.error?.message ?? 'No plugin result')
      return JSON.parse(result).result
    }
    await editor.goto(penpot)
    await editor.getByText('Create an account', { exact: true }).click()
    await editor.getByLabel('Full name').fill(`Prism canvas E2E ${suffix}`)
    await editor.getByLabel('Work email').fill(email)
    await editor.getByLabel('Password', { exact: false }).fill(password)
    await editor.getByRole('button', { name: 'Create an account', exact: true }).click()
    await editor.waitForURL(/screen=dashboard/, { timeout: 25_000 })
    const fixture = await editor.evaluate(async () => {
      async function rpc(command, body) {
        const result = await fetch(`/api/rpc/command/${command}`, { method: 'POST',
          headers: { Accept: 'application/json', 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
        if (!result.ok) throw new Error(`${command} returned ${result.status}`)
        return result.json()
      }
      const [team] = await rpc('get-teams', {})
      const access = await rpc('create-access-token', { name: 'Prism E2E', expiration: '1h' })
      return { team: team.id, token: access.token }
    })

    const app = await context.newPage()
    await app.goto(`${prism}/projects`)
    await app.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
    await app.getByLabel('Password', { exact: true }).fill(process.env.PRISM_CORE_MANAGER)
    await app.getByRole('button', { name: 'Sign in', exact: true }).click()
    await app.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
    const request = (path, body, method = 'POST') => app.evaluate(async ({ path, body, method }) => {
      const result = await fetch(path, body === undefined ? {} : { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
      return { status: result.status, data: result.status === 204 ? null : await result.json() }
    }, { path, body, method })
    assert.ok(fixture.token, 'Penpot returned a PAT for the disposable account')
    const api = '/api/v1/projects'
    const root = `${api}/${process.env.PRISM_CHAIN_PROJECT}`
    let connected
    for (let attempt = 0; attempt < 5; attempt++) {
      connected = await request('/api/v1/mcp/penpot/credentials', { token: fixture.token }, 'PUT')
      if (connected.status !== 409) break
      await new Promise(resolve => setTimeout(resolve, 300))
    }
    assert.equal(connected.status, 200, 'Prism verifies the disposable account')
    const createProject = { operation: process.env.PRISM_CHAIN_PROJECT, name: `Prism E2E ${suffix}`, slug: `penpot-e2e-${suffix}`,
      setup: { penpotTeam: fixture.team } }
    const projectCreated = await request(api, createProject)
    assert.equal(projectCreated.status, 201, JSON.stringify(projectCreated.data))
    const space = projectCreated.data.integrations.find(link => link.provider === 'Penpot')
    assert.equal(space.state, 'Created')
    assert.equal(new URL(space.url).searchParams.get('screen'), 'dashboard-files')
    const canvasUrl = new URL(space.canvasUrl)
    assert.equal(canvasUrl.searchParams.get('board-id'), null)
    const file = canvasUrl.searchParams.get('file-id')
    assert.ok(file)
    const replayProject = await request(api, createProject)
    assert.equal(replayProject.status, 200, JSON.stringify(replayProject.data))
    assert.deepEqual(replayProject.data.integrations, projectCreated.data.integrations)
    const files = await editor.evaluate(async projectId => {
      const result = await fetch('/api/rpc/command/get-project-files', { method: 'POST',
        headers: { Accept: 'application/json', 'Content-Type': 'application/json' }, body: JSON.stringify({ projectId }) })
      if (!result.ok) throw new Error(`Penpot project files returned ${result.status}`)
      return result.json()
    }, space.resourceId)
    assert.deepEqual(files.map(item => item.id), [file])
    console.log('Confirmed by real Penpot API: new Prism project provisioned one default design file; replay did not duplicate it.')
    await editor.goto(canvasUrl.href)
    await editor.getByText('Page 1', { exact: true }).first().waitFor()
    await editor.keyboard.press('Control+Alt+p')
    await editor.getByPlaceholder(/write a plugin url/i).fill('http://localhost:4400/manifest.json')
    await editor.getByRole('button', { name: /^install$/i }).click()
    await editor.getByRole('button', { name: /^allow$/i }).click()
    await editor.getByRole('button', { name: /^open$/i }).first().click()
    await connectPlugin(editor)

    const checked = await request(`${root}/feature-briefs/penpot/destination?fileUrl=${encodeURIComponent(canvasUrl.href)}`, {})
    assert.equal(checked.data.status, 'Ready', JSON.stringify(checked.data))
    const wrongFileUrl = new URL(canvasUrl.href)
    wrongFileUrl.searchParams.set('file-id', randomUUID())
    const wrongDestination = await request(`${root}/feature-briefs/penpot/destination?fileUrl=${encodeURIComponent(wrongFileUrl.href)}`, {})
    assert.equal(wrongDestination.data.status, 'DifferentTarget')
    const destination = await request(`${root}/feature-briefs/penpot/destination`, {})
    assert.equal(destination.data.status, 'Ready', JSON.stringify(destination.data))
    const page = new URL(destination.data.url).searchParams.get('page-id')
    assert.equal(new URL(destination.data.url).searchParams.get('file-id'), file)
    const resources = await executeCode(`
        if (penpot.currentFile?.id !== ${JSON.stringify(file)} || penpot.currentPage?.id !== ${JSON.stringify(page)})
          return { status: 'WrongFixture' };
        const set = penpot.library.local.tokens.addSet({name: 'Prism E2E', active: true});
        set.addToken({type: 'color', name: 'brand.accent', value: '#171819'});
        const icon = penpot.createRectangle();
        icon.name = 'Fixture icon';
        icon.resize(32, 32);
        icon.fills = [{fillColor: '#ee5500', fillOpacity: 1}];
        const component = penpot.library.local.createComponent([icon]);
        const bytes = await icon.export({type: 'png'});
        const image = await penpot.uploadMediaData('Fixture image', bytes, 'image/png');
        const source = penpot.createRectangle();
        source.name = 'Fixture image';
        source.resize(32, 32);
        source.fills = [{fillImage: image, fillOpacity: 1}];
        return {status: 'Ready', component: component.id, image: source.id};
    `)
    assert.equal(resources.status, 'Ready')
    const brief = { title, description: 'Synthetic Penpot persistence check', criteria: ['The exact frame can be reopened.'] }
    const generated = await request(`${root}/feature-briefs/generate`, { ...brief, allowIbm: true,
      visual: true, usageGroup: randomUUID(), penpotUrl: destination.data.url })
    assert.equal(generated.status, 200, JSON.stringify(generated.data))
    const { layout } = generated.data
    assert.equal(layout.layers[0].colorToken, 'brand.accent')
    assert.deepEqual(layout.layers.slice(1).map(layer => layer.assetId), [resources.component, resources.image])
    const approval = { requestId: randomUUID(), approved: true, targetUrl: destination.data.url, layout, brief }
    const write = await request(`${root}/feature-briefs/penpot`, approval)
    assert.equal(write.status, 200, JSON.stringify(write.data))
    assert.deepEqual(await request(`${root}/feature-briefs/penpot`, approval), write)
    const saved = await request(`${root}/feature-briefs`, { ...brief, requestId: randomUUID(), designOperationId: write.data.designOperationId })
    assert.equal(saved.status, 201, JSON.stringify(saved.data))
    const savedLink = await request(`${root}/features/${saved.data.featureId}/delivery/design`)
    assert.equal(savedLink.data.url, write.data.url)
    const secondBrief = { ...brief, title: `Second feature ${suffix}` }
    const secondWrite = await request(`${root}/feature-briefs/penpot`, { ...approval, requestId: randomUUID(), brief: secondBrief })
    assert.equal(secondWrite.status, 200, JSON.stringify(secondWrite.data))
    const secondSaved = await request(`${root}/feature-briefs`, { ...secondBrief, requestId: randomUUID(), designOperationId: secondWrite.data.designOperationId })
    assert.equal(secondSaved.status, 201, JSON.stringify(secondSaved.data))
    const secondDesign = await request(`${root}/features/${secondSaved.data.featureId}/delivery/design`)
    const secondFrame = new URL(secondDesign.data.url)
    assert.equal(secondFrame.searchParams.get('file-id'), file)
    assert.equal(secondFrame.searchParams.get('board-id'), secondWrite.data.frameId)
    assert.notEqual(secondWrite.data.frameId, write.data.frameId)
    await editor.close()
    const reopened = await context.newPage()
    await reopened.goto(savedLink.data.url)
    await reopened.getByText(title, { exact: true }).first().waitFor({ timeout: 25_000 })
    await reopened.reload()
    await reopened.getByText(title, { exact: true }).first().waitFor({ timeout: 25_000 })
    assert.equal(new URL(reopened.url()).searchParams.get('board-id'), write.data.frameId)
    await reopened.keyboard.press('Control+Alt+p')
    await reopened.getByRole('button', { name: /^open$/i }).first().click()
    await connectPlugin(reopened)
    assert.deepEqual(await executeCode(`
      const board = penpot.currentPage.getShapeById(${JSON.stringify(write.data.frameId)});
      return {token: board.children.find(shape => shape.type === 'text')?.tokens?.fill,
        component: board.children.some(shape => shape.component?.()?.id === ${JSON.stringify(resources.component)}),
        image: board.children.some(shape => shape.getPluginData('prism-asset') === ${JSON.stringify(resources.image)} && shape.fills?.some(fill => fill.fillImage))};
    `), { token: 'brand.accent', component: true, image: true })
    console.log(`Confirmed by real Penpot editor after reload: ${title} · ${savedLink.data.url}`)
    const project = await request(root)
    const settings = await request(`${root}/delivery-settings`, { expectedVersion: project.data.version,
      gitHubRepository: 'fixture/catalog', backendStack: '.NET', frontendStack: 'React' }, 'PUT')
    assert.equal(settings.status, 200, JSON.stringify(settings.data))
    const plan = await request(`${root}/features/${saved.data.featureId}/implementation-plan`, { usePenpot: true, penpotUrl: savedLink.data.url })
    assert.equal(plan.status, 200, JSON.stringify(plan.data))
    const handoff = plan.data.designContext.design
    assert.ok(handoff.appliedTokens.some(token => token.name === 'brand.accent' && token.value.toLowerCase() === '#171819'))
    assert.ok(handoff.layers.some(layer => layer.name === title))
    assert.ok(plan.data.designContext.assetCount >= 2, 'Both icon and photo were exported for the approved handoff')

    // Existing feature: recover a local preview, then save directly with the editor closed.
    const existingTitle = `Prism E2E existing feature ${suffix}`
    const existing = await request(`${root}/feature-briefs`, { ...brief, title: existingTitle, requestId: randomUUID() })
    assert.equal(existing.status, 201, JSON.stringify(existing.data))
    const feature = `${root}/features/${existing.data.featureId}`
    const visualPath = `${feature}/visual-design`
    const delivery = await request(`${feature}/delivery`)
    await reopened.frameLocator('iframe').getByRole('button', { name: 'Disconnect MCP Server', exact: true }).click()
    await reopened.frameLocator('iframe').getByRole('button', { name: 'Connect MCP Server', exact: true }).waitFor()
    await app.goto(`${prism}${feature.replace('/api/v1', '')}?tab=design`)
    const design = app.getByRole('region', { name: 'Visual design iterations' })
    const generation = app.waitForResponse(response => new URL(response.url()).pathname === `${visualPath}/generate`)
    await design.getByRole('button', { name: 'Generate design', exact: true }).click()
    const generatedDraft = await generation
    assert.equal(generatedDraft.status(), 200, await generatedDraft.text())
    await design.getByRole('img', { name: 'Proposed feature design' }).getByText('Editable product heading').waitFor()
    const prior = (await request(visualPath)).data
    assert.equal(prior.frame, null)
    await design.getByRole('button', { name: 'Save preview in Prism', exact: true }).click()
    await design.getByRole('heading', { name: 'Preview saved in Prism', exact: true }).waitFor()
    await app.reload()
    await design.getByRole('img', { name: 'Design preview saved in Prism' }).getByText('Editable product heading').waitFor()
    const savedPreview = (await request(visualPath)).data
    assert.equal(savedPreview.frame, null)
    assert.notEqual(savedPreview.operation, prior.operation)
    const stale = await request(`${visualPath}/preview`, { version: prior.version, lifecycleRevision: prior.lifecycleRevision, layout: savedPreview.layout })
    assert.equal(stale.status, 409)
    await reopened.close()
    assert.equal((await request(visualPath)).data.frame, null)
    const directDestination = await request(`${visualPath}/destination`, { provider: 'PenpotLocal', url: canvasUrl.href, direct: true })
    assert.equal(directDestination.data.status, 'Ready', JSON.stringify(directDestination.data))
    assert.equal(directDestination.data.direct, true)
    const writingFrame = app.waitForResponse(response => new URL(response.url()).pathname === `${visualPath}/create`)
    await design.getByRole('button', { name: 'Save design to Penpot', exact: true }).click()
    const writtenFrame = await writingFrame
    assert.equal(writtenFrame.request().postDataJSON().direct, true)
    assert.equal(writtenFrame.status(), 200, await writtenFrame.text())
    assert.deepEqual(await request(`${visualPath}/create`, writtenFrame.request().postDataJSON()), { status: 200, data: await writtenFrame.json() })
    const link = design.getByRole('link', { name: 'Open frame in Penpot', exact: true })
    await link.waitFor({ timeout: 35_000 })
    const confirmed = (await request(visualPath)).data
    const exact = new URL(confirmed.frame.url)
    const boardId = exact.searchParams.get('board-id')
    assert.equal(exact.searchParams.get('file-id'), file)
    assert.equal(exact.searchParams.get('page-id'), page)
    assert.ok(boardId && boardId !== write.data.frameId && boardId !== secondWrite.data.frameId)
    assert.equal(confirmed.implementationPenpotUrl, exact.href)
    assert.deepEqual(await request(`${feature}/delivery`), delivery)
    const briefDestination = await request(`${root}/feature-briefs/penpot/destination?direct=true&fileUrl=${encodeURIComponent(canvasUrl.href)}`, {})
    assert.equal(briefDestination.data.direct, true)
    assert.equal(briefDestination.data.status, 'Ready')
    const directBrief = { ...brief, title: `Prism direct new feature ${suffix}` }
    const directApproval = { ...approval, requestId: randomUUID(), brief: directBrief, targetUrl: briefDestination.data.url, layout: savedPreview.layout, direct: true }
    const newFrame = await request(`${root}/feature-briefs/penpot`, directApproval)
    assert.equal(newFrame.status, 200, JSON.stringify(newFrame.data))
    const newFeature = await request(`${root}/feature-briefs`, { ...directBrief, requestId: randomUUID(), designOperationId: newFrame.data.designOperationId })
    assert.equal(newFeature.status, 201, JSON.stringify(newFeature.data))
    assert.equal((await request(`${root}/features/${newFeature.data.featureId}/delivery/design`)).data.url, newFrame.data.url)
    await app.reload()
    assert.equal(await link.getAttribute('href'), exact.href)
    const popup = app.waitForEvent('popup')
    await link.click()
    const existingEditor = await popup
    await existingEditor.waitForURL(url => url.searchParams.get('board-id') === boardId)
    await existingEditor.getByText(existingTitle, { exact: true }).first().waitFor()
    await existingEditor.keyboard.press('Control+Alt+p')
    await existingEditor.getByRole('button', { name: /^open$/i }).first().click()
    await connectPlugin(existingEditor)
    assert.deepEqual(await executeCode(`
      const board = penpot.currentPage.getShapeById(${JSON.stringify(boardId)});
      const heading = board?.children.find(shape => shape.type === 'text');
      const original = heading?.characters;
      heading.characters = 'Edited in Penpot';
      return { name: board.name, original, edited: heading.characters };
    `), { name: existingTitle, original: 'Editable product heading', edited: 'Edited in Penpot' })
    const replacement = { ...confirmed.layout, layers: confirmed.layout.layers.map(layer => layer.kind === 'text'
      ? { ...layer, text: 'An unpushed iteration' } : layer) }
    const localOnly = await request(`${visualPath}/preview`, { version: confirmed.version, lifecycleRevision: confirmed.lifecycleRevision,
      previousOperation: confirmed.operation, layout: replacement })
    assert.equal(localOnly.status, 204)
    const afterPreview = (await request(visualPath)).data
    assert.deepEqual(afterPreview.frame, confirmed.frame)
    assert.equal(afterPreview.implementationPenpotUrl, exact.href)
    assert.deepEqual(afterPreview.savedPreview, replacement)
    console.log('Confirmed in Chrome and real Penpot: existing feature saved using the account token with the editor closed and reopened the exact editable frame.')
  } finally { await browser.close() }
})
