import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { test } from 'node:test'

// Run the exact read-only script shipped to the plugin against its documented proxy contract.
const source = await readFile(new URL('../../src/DevPrism.Api/Mcp/PenpotImplementationContext.cs', import.meta.url), 'utf8')
const script = source.match(/const string DesignProgram = """\s*\n([\s\S]*?)\s*""";/)?.[1]
assert.ok(script)
const read = new Function('input', 'penpot', 'penpotMgmt', script)

test('Penpot handoff uses the exact board, applied active-set tokens, nested layers, and reference CSS', () => {
  const input = { file: 'file', page: 'page', team: 'team', frame: 'frame', operation: 'op' }
  const headline = { type: 'text', name: 'Heading', x: 24, y: 36, width: 200, height: 50, characters: 'Piese auto', fontFamily: 'Inter', fontSize: '32',
    tokens: { fontSize: 'type.heading', fill: 'color.brand', borderRadius: 'missing' } }
  const board = { id: 'frame', type: 'board', name: 'Catalog', x: 12, y: 20, width: 800, height: 500,
    children: [{ type: 'group', name: 'Hero', x: 24, y: 36, width: 300, height: 100, children: [headline] }],
    getPluginData: key => ({ 'prism-operation': 'op', 'prism-complete': 'true' })[key] }
  const penpot = { currentFile: { id: 'file', revn: 21 }, currentPage: { id: 'page', getShapeById: id => id === board.id ? board : null },
    library: { local: { tokens: { sets: [
      { active: true, tokens: [{ name: 'type.heading', type: 'fontSizes', resolvedValueString: '32px' }, { name: 'color.brand', type: 'color', resolvedValueString: '#000000' }] },
      { active: true, tokens: [{ name: 'color.brand', type: 'color', resolvedValueString: '#ee4400' }] },
      { active: false, tokens: [{ name: 'color.brand', type: 'color', resolvedValueString: '#ffffff' }] },
    ] } } },
    generateStyle(shapes, options) {
      assert.deepEqual(shapes, [board])
      assert.deepEqual(options, { type: 'css', includeChildren: true })
      return '.card { color: #ee4400; background-image: url(data:image/png;base64,fixture); border-radius: 8px; }'
    },
  }
  const mgmt = { workspace: { teamId: 'team' } }
  const result = read(input, penpot, mgmt)
  assert.equal(result.status, 'Confirmed')
  assert.equal(result.frame, 'frame')
  assert.equal(result.revision, 21)
  assert.deepEqual(result.design.layers.map(layer => [layer.type, layer.depth, layer.x, layer.y]), [['board', 0, 0, 0], ['group', 1, 12, 16], ['text', 2, 12, 16]])
  assert.equal(result.design.layers[2].text, 'Piese auto')
  assert.match(result.design.layers[2].style, /font-family: Inter/)
  assert.deepEqual(result.design.appliedTokens.map(token => [token.layer, token.property, token.name, token.value]), [
    [2, 'fontSize', 'type.heading', '32px'], [2, 'fill', 'color.brand', '#ee4400'], [2, 'borderRadius', 'missing', ''],
  ])
  assert.match(result.design.css, /border-radius: 8px/)
  assert.doesNotMatch(result.design.css, /url\(/)
  assert.equal(result.design.limited, false)
  assert.equal(read({ ...input, frame: 'other' }, penpot, mgmt).status, 'FrameMissing')
  assert.equal(read({ ...input, page: 'other' }, penpot, mgmt).status, 'DifferentTarget')
  assert.equal(read({ ...input, operation: 'other' }, penpot, mgmt).status, 'FrameIncomplete')
  assert.equal(read({ ...input, operation: null }, penpot, mgmt).status, 'Confirmed')
})
