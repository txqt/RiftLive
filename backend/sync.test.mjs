import { test } from 'node:test'
import assert from 'node:assert/strict'
import { mkdtempSync, readFileSync, rmSync, existsSync } from 'node:fs'
import { join } from 'node:path'
import { tmpdir } from 'node:os'
import { prepare } from './sync.mjs'

const ids = Object.keys(JSON.parse(readFileSync(new URL('../src/Guide/champion-ids.json', import.meta.url)))).map(Number)
const row = { Id: 1205, Rank: 1, Total: 5, Win: null, Pick: 0.1, Games: 12 }
const read = name => name === 'sync/complete.json' ? { Version: '16.24.3', Champions: ids, private: true } :
  { Champion: Number(name.match(/\/(\d+)\.json$/)[1]), Version: '16.24.3', Rows: [{ ...row, raw: 'discard' }] }

function output(t) {
  const tmp = mkdtempSync(join(tmpdir(), 'riftlive-test-'))
  t.after(() => rmSync(tmp, { recursive: true, force: true }))
  return join(tmp, 'site')
}

test('publish only the complete approved schema and static fallback', t => {
  const path = output(t)
  assert.throws(() => prepare(read, path, '16.24.2'), /no longer current/)
  prepare(read, path, '16.24.3')
  assert.deepEqual(JSON.parse(readFileSync(`${path}/manifest.json`)), { Version: '16.24.3', Champions: ids })
  assert.deepEqual(JSON.parse(readFileSync(`${path}/103.json`)), { Champion: 103, Version: '16.24.3', Rows: [row] })
  assert.ok(existsSync(`${path}/404.html`) && existsSync(`${path}/_headers`))
})

test('no manifest for incomplete, mixed or corrupted snapshots', t => {
  for (const bad of [{ Champion: 1 }, { Demo: true }, { Version: '16.24.2' }, { Rows: [] },
    { Rows: [row, row] }, { Rows: [{ ...row, Win: 25 }] }]) {
    const dir = output(t)
    assert.throws(() => prepare(key => key.endsWith('/103.json') ? { ...read(key), ...bad } : read(key), dir))
    assert.ok(!existsSync(`${dir}/manifest.json`))
  }
  assert.throws(() => prepare(() => ({ Version: '16.24.3', Champions: [103] }), output(t)))
  assert.throws(() => prepare(key => ({ ...read(key), Demo: key === 'sync/complete.json' }), output(t)))
})
