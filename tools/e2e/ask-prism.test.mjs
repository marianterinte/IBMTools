// Runs against the disposable Prism instance with CumulativeModel installed.
import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { test } from 'node:test'
import { chromium } from 'playwright-core'

const origin = process.env.PRISM_CHAT_TEST_ORIGIN ?? 'https://localhost:5082'

test('Ask Prism grounds project explanations and reports missing runtime coverage separately',
  { skip: process.env.PRISM_CHAIN_DISPOSABLE !== '1', timeout: 60_000 }, async () => {
    const browser = await chromium.launch({ channel: 'chrome' })
    try {
      const page = await browser.newPage({ baseURL: origin })
      await page.goto('/projects')
      await page.getByLabel('Email', { exact: true }).fill('manager@prism.demo')
      await page.getByLabel('Password', { exact: true }).fill(process.env.PRISM_CHAIN_MANAGER)
      await page.getByRole('button', { name: 'Sign in', exact: true }).click()
      await page.getByRole('heading', { name: 'Projects', exact: true }).waitFor()
      const create = (path, body) => page.evaluate(async ({ path, body }) => {
        const response = await fetch(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })
        return { status: response.status, data: await response.json() }
      }, { path, body })
      const project = await create('/api/v1/projects', { name: 'Chat evidence fixture', slug: `chat-evidence-${randomUUID().slice(0, 8)}`,
        backendStack: '.NET', frontendStack: 'React' })
      assert.equal(project.status, 201, JSON.stringify(project.data))
      const route = `/projects/${project.data.id}`
      const feature = await create(`/api/v1${route}/features`, { key: 'menu-hours', name: 'Fixture menu hours', description: 'Displays kitchen opening hours.' })
      assert.equal(feature.status, 201, JSON.stringify(feature.data))
      await page.goto(`${route}/chat`)

      async function ask(text, expectedOrigin) {
        await page.getByLabel('Message', { exact: true }).fill(text)
        const reply = page.waitForResponse(res => /\/chat\/sessions\/[^/]+\/messages$/.test(new URL(res.url()).pathname) && res.request().method() === 'POST')
        await page.getByRole('button', { name: 'Send', exact: true }).click()
        const response = await reply
        const turn = await response.json()
        assert.equal(response.status(), 200, JSON.stringify(turn))
        const { intent, verifySources, allowIbm } = response.request().postDataJSON()
        assert.deepEqual({ intent, verifySources, allowIbm }, { intent: 'ai-chat', verifySources: true, allowIbm: true })
        assert.equal(turn.reply.origin, expectedOrigin, turn.reply.guidance)
        return turn.reply
      }

      const explanation = await ask('Can you explain the purpose of Fixture menu hours?', 'IbmConversation')
      assert.equal(explanation.model.modelId, 'fixture-model')
      assert.ok(explanation.evidence.some(item => item.url === `${route}/features/${feature.data.id}`))
      await page.getByText(/The feature displays the kitchen opening hours/).waitFor()
      await page.getByRole('link', { name: /Sursa \d+/ }).waitFor()

      const runtime = await ask('vreau sa stiu ce erori sunt in app noastra?', 'MonitoringErrors')
      assert.match(runtime.guidance, /Nu există o sursă Grafana/)
      assert.equal(runtime.model, null)
      assert.deepEqual(runtime.monitoring, { minutes: 30, errorsOnly: true })
      const ambiguous = await ask('Ce erori sunt?', 'Clarify')
      assert.match(ambiguous.guidance, /aplicația rulată.*erorile din cod/)
    } finally { await browser.close() }
  })
