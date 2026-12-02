/**
 * Countdown maths for holds. The server decides when a hold expires; the
 * device clock may be minutes off, so we measure the gap between the two
 * once per response and count down on the server's time.
 */

/** Milliseconds to add to `Date.now()` to get the server's time. */
export function serverClockOffset(serverNowUtc: string, receivedAtMs: number): number {
  const server = Date.parse(serverNowUtc)
  return Number.isNaN(server) ? 0 : server - receivedAtMs
}

/** Milliseconds left before `expiresAtUtc` on the server's clock, never negative. */
export function remainingMs(expiresAtUtc: string, offsetMs: number, nowMs: number): number {
  const expires = Date.parse(expiresAtUtc)
  if (Number.isNaN(expires)) return 0
  return Math.max(0, expires - (nowMs + offsetMs))
}

/** `m:ss` for the visible timer; rounds up so "0:00" appears only once time is really up. */
export function formatRemaining(ms: number): string {
  const totalSeconds = Math.ceil(Math.max(0, ms) / 1000)
  const minutes = Math.floor(totalSeconds / 60)
  const seconds = totalSeconds % 60
  return `${minutes}:${String(seconds).padStart(2, '0')}`
}

/**
 * Words for screen readers. Announcing every second would drown the page, so
 * this changes once a minute, then every 15 seconds in the last minute.
 */
export function spokenRemaining(ms: number): string {
  const totalSeconds = Math.ceil(Math.max(0, ms) / 1000)
  if (totalSeconds === 0) return 'Your hold has run out.'
  if (totalSeconds <= 60) {
    const rounded = Math.max(15, Math.ceil(totalSeconds / 15) * 15)
    return `Less than ${rounded} seconds left to confirm.`
  }
  const minutes = Math.ceil(totalSeconds / 60)
  return `About ${minutes} minutes left to confirm.`
}

/** An instant as wall-clock time in a time zone, e.g. "14:32 CET". */
export function clockTime(instantUtc: string, timeZoneId: string, locale?: string): string {
  return new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', timeZone: timeZoneId, timeZoneName: 'short' }).format(
    new Date(instantUtc),
  )
}
