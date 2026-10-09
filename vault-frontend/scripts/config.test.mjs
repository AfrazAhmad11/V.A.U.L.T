import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'
import test from 'node:test'

test('Vercel serves SPA routes and deploys only main', () => {
  const config = JSON.parse(readFileSync(new URL('../vercel.json', import.meta.url)))
  assert.equal(config.git.deploymentEnabled['**'], false)
  assert.equal(config.git.deploymentEnabled.main, true)
  assert.equal(config.rewrites[0].destination, '/index.html')
  assert.equal(config.outputDirectory, 'dist')
})

test('API and SignalR share the configured origin; reconnect rejoins and refreshes', () => {
  const api = readFileSync(new URL('../src/api/config.js', import.meta.url), 'utf8')
  const hub = readFileSync(new URL('../src/api/tournamentHub.js', import.meta.url), 'utf8')
  assert.match(api, /VITE_BACKEND_URL/)
  assert.match(hub, /BACKEND_URL \+ '\/tournamentHub'/)
  assert.match(hub, /onreconnected\(join\)/)
  assert.match(hub, /JoinTournamentGroup/)
  assert.match(hub, /refresh\(\)/)
  assert.doesNotMatch(hub, /localhost/)
})
