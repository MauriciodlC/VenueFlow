import { describe, expect, it } from 'vitest'
import type { RoomSchedule, RoomSlots } from '@/api/hostInventory'
import {
  addDays,
  buildWeek,
  clockChangeOn,
  dayLabel,
  describeClockChange,
  describeException,
  emptyExceptionDraft,
  mondayOf,
  offsetLabel,
  offsetOn,
  parseIsoDate,
  toExceptionInput,
  todayIn,
  validateExceptionDraft,
  weekdayOf,
  withException,
  withoutException,
  type ExceptionDraft,
} from '@/inventory/calendar'

function schedule(overrides: Partial<RoomSchedule> = {}): RoomSchedule {
  return {
    venueId: 'v1',
    roomId: 'r1',
    roomName: 'Workshop Hall',
    roomCapacity: 24,
    timeZoneId: 'Europe/Madrid',
    revision: 3,
    rules: [{ id: 'rule-sun', weekday: 'sunday', startLocal: '00:00', endLocal: '05:00', slotMinutes: 60 }],
    exceptions: [
      { id: 'x1', date: '2026-03-27', startLocal: null, endLocal: null, kind: 'closure', capacity: null, note: 'Inventory day' },
      { id: 'x2', date: '2026-03-29', startLocal: '03:00', endLocal: '05:00', kind: 'capacity_limit', capacity: 10, note: null },
    ],
    ...overrides,
  }
}

/** What the API returns for Madrid's spring-forward Sunday with the rule above. */
const springSlots: RoomSlots = {
  roomId: 'r1',
  timeZoneId: 'Europe/Madrid',
  from: '2026-03-23',
  to: '2026-03-29',
  slots: [
    slot('2026-03-29', '00:00', '01:00', '2026-03-28T23:00:00Z', '+01:00', 24),
    slot('2026-03-29', '01:00', '02:00', '2026-03-29T00:00:00Z', '+01:00', 24),
    slot('2026-03-29', '03:00', '04:00', '2026-03-29T01:00:00Z', '+02:00', 10),
    slot('2026-03-29', '04:00', '05:00', '2026-03-29T02:00:00Z', '+02:00', 10),
  ],
  skipped: [{ localDate: '2026-03-29', localStart: '02:00', localEnd: '03:00', reason: 'nonexistent_local_time' }],
}

function slot(localDate: string, localStart: string, localEnd: string, startUtc: string, utcOffset: string, capacity: number) {
  const end = new Date(new Date(startUtc).getTime() + 60 * 60 * 1000).toISOString().replace('.000', '')
  return { localDate, localStart, localEnd, startUtc, endUtc: end, utcOffset, capacity, capacityLimited: capacity < 24 }
}

describe('date arithmetic', () => {
  it('parses only real ISO dates', () => {
    expect(parseIsoDate('2026-03-29')?.toISOString()).toBe('2026-03-29T00:00:00.000Z')
    expect(parseIsoDate('2026-02-30')).toBeNull()
    expect(parseIsoDate('29/03/2026')).toBeNull()
  })

  it('moves by whole calendar days across clock changes and year ends', () => {
    expect(addDays('2026-03-28', 1)).toBe('2026-03-29')
    expect(addDays('2026-03-29', 1)).toBe('2026-03-30')
    expect(addDays('2026-10-25', -1)).toBe('2026-10-24')
    expect(addDays('2026-12-28', 7)).toBe('2027-01-04')
  })

  it('starts weeks on Monday', () => {
    expect(weekdayOf('2026-03-29')).toBe('sunday')
    expect(mondayOf('2026-03-29')).toBe('2026-03-23')
    expect(mondayOf('2026-03-23')).toBe('2026-03-23')
    expect(mondayOf('2027-01-01')).toBe('2026-12-28')
    expect(dayLabel('2026-03-29')).toBe('Sun 29 Mar')
  })

  it("uses the venue's date for today, not the browser's", () => {
    // 23:30 UTC on 31 Dec: already 1 Jan in Madrid, still 31 Dec in Bogota.
    const now = new Date('2026-12-31T23:30:00Z')
    expect(todayIn('Europe/Madrid', now)).toBe('2027-01-01')
    expect(todayIn('America/Bogota', now)).toBe('2026-12-31')
  })
})

describe('clock changes', () => {
  it('finds the spring-forward night in Madrid', () => {
    expect(clockChangeOn('Europe/Madrid', '2026-03-29')).toEqual({ from: '+01:00', to: '+02:00', direction: 'forward' })
    expect(clockChangeOn('Europe/Madrid', '2026-03-28')).toBeNull()
    expect(clockChangeOn('Europe/Madrid', '2026-03-30')).toBeNull()
  })

  it('finds the fall-back night in Madrid and New York', () => {
    expect(clockChangeOn('Europe/Madrid', '2026-10-25')).toEqual({ from: '+02:00', to: '+01:00', direction: 'back' })
    expect(clockChangeOn('America/New_York', '2026-11-01')).toEqual({ from: '-04:00', to: '-05:00', direction: 'back' })
  })

  it('never reports a change for fixed-offset zones', () => {
    for (const date of ['2026-03-08', '2026-03-29', '2026-10-25', '2026-11-01']) {
      expect(clockChangeOn('America/Bogota', date)).toBeNull()
      expect(clockChangeOn('Asia/Kolkata', date)).toBeNull()
    }
    expect(offsetOn('America/Bogota', '2026-11-01')).toBe('-05:00')
    expect(offsetOn('Asia/Kolkata', '2026-03-29')).toBe('+05:30')
  })

  it('labels offsets for the timezone note', () => {
    expect(offsetOn('Europe/Madrid', '2026-03-23')).toBe('+01:00')
    expect(offsetOn('Europe/Madrid', '2026-03-30')).toBe('+02:00')
    expect(offsetLabel('+02:00')).toBe('UTC+02:00')
    expect(offsetLabel('+00:00')).toBe('UTC')
    expect(describeClockChange({ from: '+01:00', to: '+02:00', direction: 'forward' }, 'Sun 29 Mar')).toBe(
      'Clocks go forward on Sun 29 Mar (UTC+01:00 → UTC+02:00). Start times that do not exist that night are not offered.',
    )
  })
})

describe('buildWeek', () => {
  it('groups slots by their venue-local date and marks the clock-change day', () => {
    const week = buildWeek('2026-03-23', springSlots, schedule())

    expect(week.map((day) => day.date)).toEqual([
      '2026-03-23',
      '2026-03-24',
      '2026-03-25',
      '2026-03-26',
      '2026-03-27',
      '2026-03-28',
      '2026-03-29',
    ])
    const sunday = week[6]!
    // The first slot starts on Saturday in UTC but belongs to Sunday at the venue.
    expect(sunday.slots.map((item) => item.localStart)).toEqual(['00:00', '01:00', '03:00', '04:00'])
    expect(sunday.skipped).toEqual([springSlots.skipped[0]])
    expect(sunday.clockChange?.direction).toBe('forward')
    expect(sunday.exceptions.map((item) => item.id)).toEqual(['x2'])
    expect(sunday.rules).toHaveLength(1)

    expect(week[5]!.slots).toEqual([])
    expect(week[4]!.exceptions.map((item) => item.id)).toEqual(['x1'])
    expect(week.filter((day) => day.clockChange)).toHaveLength(1)
  })
})

describe('exceptions', () => {
  const draft = (overrides: Partial<ExceptionDraft> = {}): ExceptionDraft => ({ ...emptyExceptionDraft('2026-12-24'), ...overrides })

  it('describes closures and limits for the calendar', () => {
    expect(describeException({ kind: 'closure', startLocal: null, endLocal: null, capacity: null })).toBe('Closed all day')
    expect(describeException({ kind: 'closure', startLocal: '10:00', endLocal: '11:00', capacity: null })).toBe('Closed 10:00–11:00')
    expect(describeException({ kind: 'capacity_limit', startLocal: '14:00', endLocal: '18:00', capacity: 10 })).toBe(
      'Capacity 10 from 14:00 to 18:00',
    )
  })

  it('accepts a whole-day closure and a windowed capacity limit', () => {
    expect(validateExceptionDraft(draft(), 24)).toEqual({})
    expect(
      validateExceptionDraft(draft({ kind: 'capacity_limit', capacity: 10, wholeDay: false, startLocal: '14:00', endLocal: '18:00' }), 24),
    ).toEqual({})
  })

  it('applies the same rules as the API', () => {
    expect(validateExceptionDraft(draft({ date: '' }), 24)).toEqual({ date: 'Choose a date.' })
    expect(validateExceptionDraft(draft({ wholeDay: false, startLocal: '10:02', endLocal: '11:00' }), 24)).toHaveProperty('startLocal')
    expect(validateExceptionDraft(draft({ wholeDay: false, startLocal: '11:00', endLocal: '10:00' }), 24)).toEqual({
      endLocal: 'The end must be after the start on the same day.',
    })
    expect(validateExceptionDraft(draft({ kind: 'capacity_limit', capacity: null }), 24)).toHaveProperty('capacity')
    expect(validateExceptionDraft(draft({ kind: 'capacity_limit', capacity: 0 }), 24)).toHaveProperty('capacity')
    expect(validateExceptionDraft(draft({ kind: 'capacity_limit', capacity: 24 }), 24)).toEqual({
      capacity: 'The room already has 24 seats; a limit must be lower.',
    })
    expect(validateExceptionDraft(draft({ note: 'x'.repeat(201) }), 24)).toEqual({ note: 'At most 200 characters.' })
  })

  it('sends times only for a window and a capacity only for a limit', () => {
    expect(toExceptionInput(draft({ startLocal: '10:00', endLocal: '11:00', capacity: 5, note: '  ' }))).toEqual({
      date: '2026-12-24',
      startLocal: null,
      endLocal: null,
      kind: 'closure',
      capacity: null,
      note: null,
    })
    expect(
      toExceptionInput(draft({ kind: 'capacity_limit', capacity: 10, wholeDay: false, startLocal: '14:00', endLocal: '18:00', note: ' Staff ' })),
    ).toEqual({ date: '2026-12-24', startLocal: '14:00', endLocal: '18:00', kind: 'capacity_limit', capacity: 10, note: 'Staff' })
  })

  it('builds the full PUT body without server ids when adding or removing', () => {
    const added = withException(schedule(), toExceptionInput(draft()))
    expect(added.rules).toEqual([{ weekday: 'sunday', startLocal: '00:00', endLocal: '05:00', slotMinutes: 60 }])
    expect(added.exceptions.map((item) => item.date)).toEqual(['2026-03-27', '2026-03-29', '2026-12-24'])
    expect(added.exceptions.every((item) => !('id' in item))).toBe(true)

    const removed = withoutException(schedule(), 'x1')
    expect(removed.exceptions).toEqual([
      { date: '2026-03-29', startLocal: '03:00', endLocal: '05:00', kind: 'capacity_limit', capacity: 10, note: null },
    ])
  })
})
