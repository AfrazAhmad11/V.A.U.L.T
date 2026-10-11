import * as signalR from '@microsoft/signalr'
import { BACKEND_URL } from './config'
import { subscribeTournament } from './tournamentSubscription.mjs'

export function connectTournamentHub(id, refresh) {
  const connection = new signalR.HubConnectionBuilder()
    .withUrl(BACKEND_URL + '/tournamentHub')
    .withAutomaticReconnect([0, 2000, 10000, 30000])
    .build()
  return subscribeTournament(connection, id, refresh)
}
