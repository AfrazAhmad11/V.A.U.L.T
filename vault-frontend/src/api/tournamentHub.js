import * as signalR from '@microsoft/signalr'
import { BACKEND_URL } from './config'

export function connectTournamentHub(id, refresh) {
  const connection = new signalR.HubConnectionBuilder()
    .withUrl(BACKEND_URL + '/tournamentHub')
    .withAutomaticReconnect([0, 2000, 10000, 30000])
    .build()
  let stopped = false
  let timer
  let attempts = 0
  const join = async () => {
    await connection.invoke('JoinTournamentGroup', String(id))
    if (!stopped) refresh()
  }
  const start = async () => {
    if (stopped) return
    try {
      await connection.start()
      if (stopped) { await connection.stop(); return }
      attempts = 0
      await join()
    } catch {
      if (!stopped && ++attempts <= 4) timer = setTimeout(start, 15000)
    }
  }
  connection.on('MatchUpdated', refresh)
  connection.onreconnected(join)
  connection.onclose(() => {
    if (!stopped && ++attempts <= 4) timer = setTimeout(start, 15000)
  })
  start()
  return () => {
    stopped = true
    clearTimeout(timer)
    connection.stop()
  }
}
