import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const penpot = 'http://127.0.0.1:9001'
const prism = 'https://localhost:5082'

test('Live Penpot provides assets for generation and implementation and retains the exact frame after reload', {
  skip: process.env.PRISM_PENPOT_LIVE !== '1' || process.env.PRISM_CORE_DISPOSABLE !== '1', timeout: 160_000,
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
      const plugin = tab.frameLocator('iframe')
      await plugin.getByRole('button', { name: /connect mcp server/i, exact: true }).click()
      await plugin.getByRole('button', { name: 'Disconnect MCP Server', exact: true }).waitFor()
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
    const workspace = await editor.evaluate(async suffix => {
      async function rpc(command, body) {
        const result = await fetch(`/api/rpc/command/${command}`, { method: 'POST',
          headers: { Accept: 'application/json', 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
        if (!result.ok) throw new Error(`${command} returned ${result.status}`)
        return result.json()
      }
      const [team] = await rpc('get-teams', {})
      const projects = await rpc('get-projects', { teamId: team.id })
      const project = projects.find(item => item.isDefault) ?? projects[0]
      const file = await rpc('create-file', { projectId: project.id, name: `Prism E2E ${suffix}` })
      return { file: file.id, page: file.data.pages[0], team: team.id }
    }, suffix)
    await editor.goto(`${penpot}/?screen=workspace&file-id=${workspace.file}&page-id=${workspace.page}&team-id=${workspace.team}`)
    await editor.getByText('Page 1', { exact: true }).first().waitFor()
    await editor.keyboard.press('Control+Alt+p')
    const url = editor.getByPlaceholder(/write a plugin url/i)
    await url.fill('http://localhost:4400/manifest.json')
    await editor.getByRole('button', { name: /^install$/i }).click()
    await editor.getByRole('button', { name: /^allow$/i }).click()
    await editor.getByRole('button', { name: /^open$/i }).first().click()
    await connectPlugin(editor)

    const app = await context.newPage()
    await app.goto(`${prism}/projects`)
    await app.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
    await app.getByLabel('Password', { exact: true }).fill(process.env.PRISM_CORE_MANAGER)
    await app.getByRole('button', { name: 'Sign in', exact: true }).click()
    await app.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
    const root = `/api/v1/projects/${process.env.PRISM_CORE_PROJECT}`
    const request = (path, body, method = 'POST') => app.evaluate(async ({ path, body, method }) => {
      const result = await fetch(path, body === undefined ? {} : { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
      return { status: result.status, data: await result.json() }
    }, { path, body, method })
    const destination = await request(`${root}/feature-briefs/penpot/destination`, {})
    assert.equal(destination.data.status, 'Ready', JSON.stringify(destination.data))
    assert.equal(new URL(destination.data.url).searchParams.get('file-id'), workspace.file)
    const resources = await executeCode(`
        if (penpot.currentFile?.id !== ${JSON.stringify(workspace.file)} || penpot.currentPage?.id !== ${JSON.stringify(workspace.page)})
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
  } finally { await browser.close() }
})
