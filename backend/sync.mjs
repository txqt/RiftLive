// Publish only a completed R2 snapshot. This job never contacts ARAMGG.
import { execFileSync } from 'node:child_process'
import { copyFileSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'

const ids = Object.keys(JSON.parse(readFileSync(new URL('../src/Guide/champion-ids.json', import.meta.url)))).map(Number)

export function prepare(read, directory, requestedVersion) {
  const manifest = read('sync/complete.json')
  const version = manifest.Version
  if (requestedVersion && version !== requestedVersion) throw Error('Requested snapshot is no longer current')
  if (manifest.Demo || typeof version !== 'string' || !/^\d+(?:\.\d+){1,3}$/.test(version) || version.length > 32 ||
      JSON.stringify(ids) !== JSON.stringify(manifest.Champions)) throw Error('No matching completed snapshot')
  mkdirSync(directory)
  const rate = n => n === null || typeof n === 'number' && n >= 0 && n <= 1
  for (const id of ids) {
    const record = read(`versions/${version}/${id}.json`)
    if (record?.Champion !== id || record.Version !== version || record.Demo ||
        !Array.isArray(record.Rows) || !record.Rows.length || record.Rows.length > 2000) throw Error(`Invalid champion ${id}`)
    const seen = new Set()
    const Rows = record.Rows.map(({ Id, Rank, Total, Win, Pick, Games }) => {
      if (![Id, Rank, Total].every(n => Number.isInteger(n) && n > 0 && n <= 1000000) || Rank > Total ||
          !rate(Win) || !rate(Pick) || !Number.isInteger(Games) || Games < 0 || Games > 2147483647 || seen.has(Id))
        throw Error(`Invalid stats for champion ${id}`)
      seen.add(Id)
      return { Id, Rank, Total, Win, Pick, Games }
    })
    writeFileSync(`${directory}/${id}.json`, JSON.stringify({ Champion: id, Version: version, Rows }))
  }
  writeFileSync(`${directory}/manifest.json`, JSON.stringify({ Version: version, Champions: ids }))
  for (const file of ['404.html', '_headers']) copyFileSync(new URL(`demo/${file}`, import.meta.url), `${directory}/${file}`)
}

if (import.meta.main) {
  const env = process.env
  if (env.PUBLISH_STATS !== 'approved' || !/^[a-f0-9]{32}$/.test(env.CLOUDFLARE_ACCOUNT_ID) ||
      !env.AWS_ACCESS_KEY_ID || !env.AWS_SECRET_ACCESS_KEY || !env.RUNNER_TEMP) throw Error('Missing approval or credentials')
  const read = key => JSON.parse(execFileSync('aws', ['--endpoint-url', `https://${env.CLOUDFLARE_ACCOUNT_ID}.r2.cloudflarestorage.com`,
    's3', 'cp', `s3://riftlive-data/${key}`, '-', '--only-show-errors'], { encoding: 'utf8' }))
  try {
    prepare(read, `${env.RUNNER_TEMP}/riftlive-site`, env.REQUESTED_VERSION)
  } catch {
    console.error('Static publish aborted. Check the completed snapshot and read-only R2 access.')
    process.exitCode = 1
  }
}
