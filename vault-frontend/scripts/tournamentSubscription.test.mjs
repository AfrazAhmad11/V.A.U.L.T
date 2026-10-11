import assert from 'node:assert/strict'
import test from 'node:test'
import { subscribeTournament } from '../src/api/tournamentSubscription.mjs'

const flush = () => new Promise(resolve => setImmediate(resolve))
function fixture(failures = 0) {
  const timers = new Map()
  let serial = 0
  const connection = {
    state: 'Disconnected', starts: 0, joins: 0, stops: 0,
    on(_, callback) { this.update = callback },
    onreconnected(callback) { this.reconnected = callback },
    onclose(callback) { this.closed = callback },
    async start() { this.starts++; assert.equal(this.state, 'Disconnected'); this.state = 'Connected' },
    async invoke(method, id) {
      assert.equal(method, 'JoinTournamentGroup'); assert.equal(id, '7')
      this.joins++; if (this.joins <= failures) throw new Error('join failed')
    },
    async stop() { this.stops++; this.state = 'Disconnected'; this.closed() },
  }
  let refreshed = 0
  const stop = subscribeTournament(connection, 7, () => refreshed++,
    callback => { timers.set(++serial, callback); return serial }, id => timers.delete(id))
  return { connection, timers, stop, refreshed: () => refreshed,
    async tick() { const [id, callback] = timers.entries().next().value; timers.delete(id); callback(); await flush() } }
}
test('failed group invoke retries on connected transport without restarting it', async () => {
  const f = fixture(1); await flush(); assert.equal(f.refreshed(), 0)
  await f.tick(); assert.equal(f.connection.starts, 1); assert.equal(f.connection.joins, 2)
  assert.equal(f.refreshed(), 1); f.stop()
})
test('reconnect subscription failures are caught, retried and refresh after joining', async () => {
  const f = fixture(); await flush()
  f.connection.invoke = async () => { f.connection.invoke = async () => {}; throw new Error('rejoin failed') }
  f.connection.reconnected(); await flush(); assert.equal(f.timers.size, 1)
  await f.tick(); assert.equal(f.refreshed(), 2); assert.equal(f.connection.starts, 1); f.stop()
})
test('retries remain bounded when group always fails', async () => {
  const f = fixture(100); await flush()
  for (let i = 0; i < 4; i++) await f.tick()
  assert.equal(f.connection.joins, 5); assert.equal(f.timers.size, 0); f.stop()
})
test('cleanup cancels retries and ignores stale notifications', async () => {
  const f = fixture(1); await flush(); f.stop(); await flush()
  assert.equal(f.timers.size, 0); f.connection.reconnected(); f.connection.update(); await flush()
  assert.equal(f.refreshed(), 0); assert.equal(f.connection.starts, 1)
})
test('exhausted transport reconnect starts a disconnected connection and rejoins', async () => {
  const f = fixture(); await flush(); f.connection.state = 'Disconnected'; f.connection.closed()
  await f.tick(); assert.equal(f.connection.starts, 2); assert.equal(f.refreshed(), 2); f.stop()
})
