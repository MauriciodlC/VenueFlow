import { describe, expect, it } from 'vitest'
import { clockTime, formatRemaining, remainingMs, serverClockOffset, spokenRemaining } from '@/booking/holdClock'

describe('holdClock', () => {
  const received = Date.parse('2026-11-27T10:00:00Z')

  it('measures how far the device clock is from the server', () => {
    expect(serverClockOffset('2026-11-27T10:02:00Z', received)).toBe(120_000)
    expect(serverClockOffset('2026-11-27T09:59:30Z', received)).toBe(-30_000)
    expect(serverClockOffset('not a date', received)).toBe(0)
  })

  it('counts down on the server clock even when the device is wrong', () => {
    // Device runs 2 minutes slow: the hold that expires at 10:10 server time has 8 minutes left, not 10.
    const offset = serverClockOffset('2026-11-27T10:02:00Z', received)
    expect(remainingMs('2026-11-27T10:10:00Z', offset, received)).toBe(8 * 60_000)
    expect(remainingMs('2026-11-27T10:10:00Z', offset, received + 9 * 60_000)).toBe(0)
    expect(remainingMs('garbage', 0, received)).toBe(0)
  })

  it('formats the visible timer and rounds partial seconds up', () => {
    expect(formatRemaining(600_000)).toBe('10:00')
    expect(formatRemaining(59_001)).toBe('1:00')
    expect(formatRemaining(9_000)).toBe('0:09')
    expect(formatRemaining(1)).toBe('0:01')
    expect(formatRemaining(0)).toBe('0:00')
    expect(formatRemaining(-5)).toBe('0:00')
  })

  it('announces coarse steps to screen readers', () => {
    expect(spokenRemaining(9 * 60_000 + 1)).toBe('About 10 minutes left to confirm.')
    expect(spokenRemaining(61_000)).toBe('About 2 minutes left to confirm.')
    expect(spokenRemaining(44_000)).toBe('Less than 45 seconds left to confirm.')
    expect(spokenRemaining(3_000)).toBe('Less than 15 seconds left to confirm.')
    expect(spokenRemaining(0)).toBe('Your hold has run out.')
  })

  it('shows the expiry as wall-clock time in the venue zone', () => {
    expect(clockTime('2026-11-27T10:10:00Z', 'Europe/Madrid', 'en-GB')).toBe('11:10 CET')
    expect(clockTime('2026-07-01T10:10:00Z', 'Europe/Madrid', 'en-GB')).toBe('12:10 CEST')
  })
})
