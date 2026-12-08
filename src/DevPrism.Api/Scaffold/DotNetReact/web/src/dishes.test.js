import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { loadDishes } from './dishes.js'

test('loads dishes from the application API', async () => {
  const dishes = [{ id: 1, name: 'Tomato soup' }]
  assert.deepEqual(await loadDishes(async path => {
    assert.equal(path, '/api/dishes')
    return { ok: true, json: async () => dishes }
  }), dishes)
})

test('surfaces an API failure', async () => {
  await assert.rejects(() => loadDishes(async () => ({ ok: false })), /could not be loaded/)
})
