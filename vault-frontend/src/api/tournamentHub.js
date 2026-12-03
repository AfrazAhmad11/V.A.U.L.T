import * as signalR from '@microsoft/signalr'
import { BACKEND_URL, PUBLIC_DEMO } from './config'
import { subscribeTournament } from './tournamentSubscription.mjs'

export function connectTournamentHub(id, refresh) {
  // Vercel Hobby service instances can scale independently and have bounded
  // lifetimes, so a process-local SignalR group is not a reliable public-demo
  // notification channel. Poll the same-origin API instead; writes remain
  // disabled for the public demo and clients refresh missed state safely.
  if (PUBLIC_DEMO) {
    let stopped = false
    let refreshing = false
    const poll = async () => {
      if (stopped || refreshing) return
      refreshing = true
      try {
        await refresh()
      } catch {
        // The next interval retries a transient read failure.
      } finally {
        refreshing = false
      }
    }
    const timer = setInterval(() => { void poll() }, 30000)
    return () => {
      stopped = true
      clearInterval(timer)
    }
  }

  const connection = new signalR.HubConnectionBuilder()
    .withUrl(BACKEND_URL + '/tournamentHub')
    .withAutomaticReconnect([0, 2000, 10000, 30000])
    .build()
  return subscribeTournament(connection, id, refresh)
}
