import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import worker from './cron.mjs'

const ids = Object.keys(JSON.parse(readFileSync(new URL('../src/Guide/champion-ids.json', import.meta.url)))).map(Number)

function fixture(t) {
  t.mock.method(console, 'log', () => {})
  const files = new Map()
  const env = {
    ARAMGG_API_KEY: 'synthetic',
    DATA: {
      get: async key => files.has(key) ? { json: () => JSON.parse(files.get(key)) } : null,
      put: async (key, value) => files.set(key, value),
      list: async ({ prefix }) => ({ objects: [...files.keys()].filter(k => k.startsWith(prefix)).map(key => ({ key })) })
    }
  }
  return { files, env }
}

test('scheduled sync is bounded, resumes partial snapshots and skips repeats', async t => {
  const { files, env } = fixture(t)
  const config = [], credits = []
  let day = 1, fail = true, version = '16.24.3', failFinalCheck = false
  t.mock.method(globalThis, 'fetch', async (url, init) => {
    assert.equal(new URL(url).origin, 'https://data.dtodo.cn')
    assert.equal(init.redirect, 'manual')
    if (url.endsWith('config.json')) {
      assert.equal(init.headers.Authorization, undefined)
      config.push(day)
      if (failFinalCheck && credits.length === ids.length * 2) return new Response(null, { status: 503 })
      return Response.json({ dataVersion: version })
    }
    assert.equal(init.headers.Authorization, 'Bearer synthetic')
    const id = Number(url.split('/').at(-1).split('.')[0])
    if (id === ids[2] && fail) return new Response(null, { status: 429 })
    credits.push(id)
    return Response.json([[String(id), JSON.stringify({ augments: {
      1205: { rank: 1, total: 4, win_rate: null, pick_rate: 0.21, private: 'not exported' }
    } })]])
  })
  const tick = minute => worker.scheduled({ scheduledTime: Date.UTC(2026, 1, day, 0, minute) }, env)
  await tick(14)
  assert.equal(config.length, 0)
  await tick(15)
  await tick(16)
  assert.deepEqual(credits, ids.slice(0, 2))
  assert.equal(files.has('sync/complete.json'), false)
  assert.equal(JSON.parse(files.get('sync/status.json')).error, 'HTTP 429')
  fail = false
  day++
  for (let i = 15; i < 120; i++) {
    const before = credits.length
    await tick(i)
    assert.ok(credits.length - before <= 8)
  }
  assert.deepEqual(credits, ids)
  const complete = files.get('sync/complete.json')
  assert.deepEqual(JSON.parse(complete), { Version: version, Champions: ids })
  assert.deepEqual(JSON.parse(files.get('versions/16.24.3/103.json')).Rows,
    [{ Id: 1205, Rank: 1, Total: 4, Win: null, Pick: 0.21, Games: 0 }])
  day++
  await tick(15)
  assert.deepEqual(config, [1, 2, 2, 3])
  assert.deepEqual(credits, ids)
  day++
  version = '16.25.1'
  failFinalCheck = true
  for (let i = 15; i < 37; i++) await tick(i)
  assert.equal(credits.length, ids.length * 2)
  assert.equal(JSON.parse(files.get('sync/status.json')).error, 'HTTP 503')
  assert.equal(files.get('sync/complete.json'), complete)
  // All objects exist now, but ARAMGG changed versions during the failed check.
  failFinalCheck = false
  version = '16.25.2'
  await tick(38)
  assert.equal(JSON.parse(files.get('sync/status.json')).error, 'version changed')
  assert.equal(files.get('sync/complete.json'), complete)
  assert.equal(credits.length, ids.length * 2)
})

test('only approved, complete snapshots dispatch main; retry GitHub without re-fetching ARAMGG', async t => {
  const { files, env } = fixture(t)
  const tick = (day, minute = 15) => worker.scheduled({ scheduledTime: Date.UTC(2026, 1, day, 0, minute) }, env)
  const status = () => JSON.parse(files.get('sync/status.json'))
  const attempts = []
  let version = '16.24.3', checks = 0
  const cache = () => ids.forEach(id => files.set(`versions/${version}/${id}.json`, '{}'))
  t.mock.method(globalThis, 'fetch', async (url, init) => {
    if (url === 'https://data.dtodo.cn/api/v1/en/config.json') {
      checks++
      return Response.json({ dataVersion: version })
    }
    attempts.push({ url, init, complete: JSON.parse(files.get('sync/complete.json')) })
    return new Response(null, { status: attempts.length === 1 ? 503 : 204 })
  })
  cache()
  env.GITHUB_ACTIONS_TOKEN = 'synthetic-dispatch'
  await tick(1)
  assert.ok(status().done)
  assert.equal(attempts.length, 0)
  env.ARAMGG_DISTRIBUTION = 'approved'
  await tick(1, 16)
  assert.equal(status().error, 'GitHub 503')
  assert.ok(status().done && !files.has('sync/dispatched.json'))
  await tick(1, 17)
  assert.equal(attempts.length, 1)
  await tick(1, 18)
  await tick(1, 19)
  assert.ok(status().queued)
  assert.equal(checks, 1)
  await tick(2)
  assert.equal(attempts.length, 2)
  assert.equal(files.get('sync/dispatched.json'), files.get('sync/complete.json'))
  version = '16.24.4'
  cache()
  await tick(3)
  assert.equal(attempts.length, 3)
  for (const { url, init, complete } of attempts) {
    assert.equal(url, 'https://api.github.com/repos/txqt/RiftLive/actions/workflows/overlay-data.yml/dispatches')
    assert.equal(init.method, 'POST')
    assert.equal(init.redirect, 'manual')
    assert.equal(init.headers.Authorization, 'Bearer synthetic-dispatch')
    assert.deepEqual(complete.Champions, ids)
    assert.deepEqual(JSON.parse(init.body), { ref: 'main', inputs: { version: complete.Version } })
  }
  delete env.GITHUB_ACTIONS_TOKEN
  version = '16.24.5'
  cache()
  await tick(4)
  assert.equal(status().error, 'missing dispatch token')
  assert.equal(attempts.length, 3)
  assert.equal(JSON.parse(files.get('sync/dispatched.json')).Version, '16.24.4')
})
