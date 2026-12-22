// Cloudflare scheduled handler only. No public HTTP route or dynamic data endpoint.
// Keep this list in sync with src/Guide/champion-ids.json (checked by cron.test.mjs).
const ids = [1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,48,50,51,53,54,55,56,57,58,59,60,61,62,63,64,67,68,69,72,74,75,76,77,78,79,80,81,82,83,84,85,86,89,90,91,92,96,98,99,101,102,103,104,105,106,107,110,111,112,113,114,115,117,119,120,121,122,126,127,131,133,134,136,141,142,143,145,147,150,154,157,161,163,164,166,200,201,202,203,221,222,223,233,234,235,236,238,240,245,246,254,266,267,268,350,360,412,420,421,427,429,432,497,498,516,517,518,523,526,555,711,777,799,800,804,805,875,876,887,888,893,895,897,901,902,904,910,950]
const origin = 'https://data.dtodo.cn/api/v1/en/'
const progress = 'sync/status.json'
const latest = 'sync/complete.json'
const dispatched = 'sync/dispatched.json'

async function request(path, key) {
  const response = await fetch(origin + path, {
    redirect: 'manual', signal: AbortSignal.timeout(12000),
    headers: key ? { Authorization: `Bearer ${key}` } : {}
  })
  if (!response.ok) throw new Error(`HTTP ${response.status}`)
  return response.json()
}

async function version() {
  const value = (await request('config.json')).dataVersion
  if (typeof value !== 'string' || !/^\d+(?:\.\d+){1,3}$/.test(value) || value.length > 32) throw Error('bad version')
  return value
}

function champion(body, id, Version) {
  const raw = body?.data ?? body
  const tuple = Array.isArray(raw?.[0]) ? raw[0] : raw
  if (!Array.isArray(tuple) || Number(tuple[0]) !== id || typeof tuple[1] !== 'string') throw Error('bad champion')
  const augments = JSON.parse(tuple[1]).augments
  const rate = n => (typeof n === 'number' || typeof n === 'string' && n.trim()) && Number(n) >= 0 && Number(n) <= 1 ? Number(n) : null
  const Rows = []
  for (const [key, s] of Object.entries(augments ?? {})) {
    const Id = Number(key), Rank = Number(s?.rank), Total = Number(s?.total)
    if (![Id, Rank, Total].every(n => Number.isInteger(n) && n > 0 && n <= 1000000) || Rank > Total) continue
    const games = Number(s.games ?? s.num_games)
    Rows.push({ Id, Rank, Total, Win: rate(s.winRate ?? s.win_rate), Pick: rate(s.pickRate ?? s.pick_rate),
      Games: Number.isInteger(games) && games > 0 && games <= 2147483647 ? games : 0 })
  }
  if (!Rows.length || Rows.length > 2000 || new Set(Rows.map(r => r.Id)).size !== Rows.length) throw Error('bad ranks')
  return { Champion: id, Version, Rows }
}

function matches(snapshot, version) {
  return snapshot?.Version === version && JSON.stringify(snapshot.Champions) === JSON.stringify(ids)
}

async function sync(state, env, read, write) {
  const bucket = env.DATA
  const resumed = !!state.version
  state.version ??= await version()
  const current = state.version
  const prefix = `versions/${current}/`
  const files = await bucket.list({ prefix, limit: 1000 })
  const ready = new Set(files.objects.map(o => o.key))
  const pending = ids.filter(id => !ready.has(`${prefix}${id}.json`))
  state.count = ids.length - pending.length
  // Bound CPU, requests and overlap. Each successful object is its own restart point.
  const start = Date.now()
  for (const id of pending.slice(0, 8)) {
    if (Date.now() - start > 35000) break
    const body = await request(`data/champion-augments/${id}.json`, env.ARAMGG_API_KEY)
    const row = champion(body, id, current)
    await write(`${prefix}${id}.json`, row)
    state.count++
  }
  if (state.count === ids.length) {
    if ((resumed || pending.length) && await version() !== current) throw Error('version changed')
    if (!matches(await read(latest), current))
      await write(latest, { Version: current, Champions: ids })
    state.done = true
  }
}

async function dispatch(version, token) {
  if (!token) throw Error('missing dispatch token')
  const response = await fetch('https://api.github.com/repos/txqt/RiftLive/actions/workflows/overlay-data.yml/dispatches', {
    method: 'POST', redirect: 'manual', signal: AbortSignal.timeout(10000),
    headers: {
      Authorization: `Bearer ${token}`, 'User-Agent': 'riftlive-sync',
      Accept: 'application/vnd.github+json', 'Content-Type': 'application/json'
    },
    body: JSON.stringify({ ref: 'main', inputs: { version } })
  })
  if (!response.ok) throw Error(`GitHub ${response.status}`)
}

export default {
  async scheduled(event, env) {
    const now = new Date(event.scheduledTime)
    if (now.getUTCHours() === 0 && now.getUTCMinutes() < 15) return
    const day = now.toISOString().slice(0, 10)
    const bucket = env.DATA
    const read = async name => (await bucket.get(name))?.json()
    const write = (name, value) => bucket.put(name, JSON.stringify(value), { httpMetadata: { contentType: 'application/json' } })
    const previous = await read(progress)
    const publish = env.ARAMGG_DISTRIBUTION === 'approved'
    if (previous?.day === day && (previous.retryAt > +now || previous.done && (!publish || previous.queued))) return
    if (!env.ARAMGG_API_KEY) throw Error('Missing ARAMGG secret')
    const state = previous?.day === day ? previous : { day, done: false, count: 0, failures: 0 }
    try {
      if (!state.done) await sync(state, env, read, write)
      if (state.done && publish) {
        if (!matches(await read(dispatched), state.version)) {
          await dispatch(state.version, env.GITHUB_ACTIONS_TOKEN)
          await write(dispatched, { Version: state.version, Champions: ids })
        }
        state.queued = true
      }
      state.failures = 0
      delete state.error
      delete state.retryAt
    } catch (error) {
      state.failures++
      const safe = /^(?:(?:HTTP|GitHub) \d{3}|bad (?:version|champion|ranks)|version changed|missing dispatch token)$/
      state.error = safe.test(error.message) ? error.message : state.done ? 'dispatch failed' : 'sync failed'
      if (state.error === 'version changed') delete state.version
      const stop = state.failures >= 3 || / (401|403|429)$/.test(state.error) || state.error === 'missing dispatch token'
      state.retryAt = +now + (stop ? 86400000 : 120000)
    }
    await write(progress, state)
    console.log(JSON.stringify(state))
  }
}
