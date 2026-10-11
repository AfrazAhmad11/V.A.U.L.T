// Connection startup and group subscription have separate failure states. A failed
// invoke leaves the transport connected, so retrying start() would never rejoin.
export function subscribeTournament(connection, id, refresh, schedule = setTimeout, cancel = clearTimeout) {
  let stopped = false
  let timer
  let attempts = 0
  let running = false
  const retry = () => {
    if (!stopped && timer === undefined && ++attempts <= 4)
      timer = schedule(() => { timer = undefined; void join() }, 15000)
  }
  const join = async () => {
    if (stopped || running) return
    running = true
    try {
      if (connection.state === 'Disconnected') await connection.start()
      if (stopped) { await connection.stop(); return }
      if (connection.state !== 'Connected') { retry(); return }
      await connection.invoke('JoinTournamentGroup', String(id))
      if (!stopped) {
        attempts = 0
        if (timer !== undefined) cancel(timer)
        timer = undefined
        refresh()
      }
    } catch { retry() }
    finally { running = false }
  }
  connection.on('MatchUpdated', () => { if (!stopped) refresh() })
  connection.onreconnected(() => { void join() })
  connection.onclose(retry)
  void join()
  return () => {
    stopped = true
    if (timer !== undefined) cancel(timer)
    void connection.stop().catch(() => {})
  }
}
