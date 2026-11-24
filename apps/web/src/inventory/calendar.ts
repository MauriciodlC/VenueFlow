/**
 * Date and time helpers for the host calendar.
 *
 * Everything shown on the calendar is in the venue's timezone, never the
 * browser's: dates are ISO strings ("2026-03-29") and times "HH:mm" exactly as
 * the API returns them, and date arithmetic runs on UTC midnights so the
 * browser's own DST changes cannot shift a day. The only place a timezone is
 * evaluated here is `clockChangeOn`/`todayIn`, and both use the venue's IANA
 * zone explicitly.
 */
import type {
  ExceptionKind,
  OpeningRule,
  RoomSchedule,
  RoomScheduleInput,
  RoomSlots,
  ScheduleException,
  ScheduleExceptionInput,
  SkipReason,
  SkippedSlot,
  Slot,
  Weekday,
} from '@/api/hostInventory'

const DAY_MS = 24 * 60 * 60 * 1000
const isoDatePattern = /^(\d{4})-(\d{2})-(\d{2})$/
const timePattern = /^([01]\d|2[0-3]):([0-5]\d)$/

/** Same rules as the API (OpeningRule.MinuteStep, ScheduleException.NoteMaxLength). */
export const minuteStep = 5
export const noteMaxLength = 200

export const weekdays: readonly Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday']

const weekdayShort: Record<Weekday, string> = {
  monday: 'Mon',
  tuesday: 'Tue',
  wednesday: 'Wed',
  thursday: 'Thu',
  friday: 'Fri',
  saturday: 'Sat',
  sunday: 'Sun',
}

const monthShort = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec']

export const skipReasonLabels: Record<SkipReason, string> = {
  closed: 'closed',
  nonexistent_local_time: 'not offered: this time does not exist when the clocks go forward',
  dst_transition_within_slot: 'not offered: the clocks change during this slot',
}

/** Parses "YYYY-MM-DD" into a UTC midnight, or null for anything that is not a real date. */
export function parseIsoDate(value: string): Date | null {
  const match = isoDatePattern.exec(value)
  if (!match) return null
  const [year, month, day] = [Number(match[1]), Number(match[2]), Number(match[3])]
  const date = new Date(Date.UTC(year, month - 1, day))
  return date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day ? date : null
}

function requireIsoDate(value: string): Date {
  const date = parseIsoDate(value)
  if (!date) throw new RangeError(`Not a date: ${value}`)
  return date
}

export function formatIsoDate(date: Date): string {
  return date.toISOString().slice(0, 10)
}

export function addDays(isoDate: string, days: number): string {
  return formatIsoDate(new Date(requireIsoDate(isoDate).getTime() + days * DAY_MS))
}

export function weekdayOf(isoDate: string): Weekday {
  // getUTCDay: 0 = Sunday.
  return weekdays[(requireIsoDate(isoDate).getUTCDay() + 6) % 7]!
}

/** The Monday of the week containing the date; the calendar shows Monday to Sunday. */
export function mondayOf(isoDate: string): string {
  return addDays(isoDate, -weekdays.indexOf(weekdayOf(isoDate)))
}

/** "Sun 29 Mar". */
export function dayLabel(isoDate: string): string {
  const date = requireIsoDate(isoDate)
  return `${weekdayShort[weekdayOf(isoDate)]} ${date.getUTCDate()} ${monthShort[date.getUTCMonth()]}`
}

/** "+02:00" → "UTC+02:00"; "+00:00" → "UTC". */
export function offsetLabel(offset: string): string {
  return offset === '+00:00' || offset === '-00:00' ? 'UTC' : `UTC${offset}`
}

/** Today's date at the venue, whatever the browser's timezone. */
export function todayIn(timeZone: string, now: Date = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(now)
  const part = (type: string) => parts.find((item) => item.type === type)?.value ?? ''
  return `${part('year')}-${part('month')}-${part('day')}`
}

const offsetFormats = new Map<string, Intl.DateTimeFormat>()

function offsetFormat(timeZone: string): Intl.DateTimeFormat {
  let format = offsetFormats.get(timeZone)
  if (!format) {
    format = new Intl.DateTimeFormat('en-CA', {
      timeZone,
      timeZoneName: 'longOffset',
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hourCycle: 'h23',
    })
    offsetFormats.set(timeZone, format)
  }
  return format
}

/** The venue's local date and UTC offset ("+02:00") at an instant. */
function localDateAndOffset(timeZone: string, instant: number): { date: string; offset: string } {
  const parts = offsetFormat(timeZone).formatToParts(new Date(instant))
  const part = (type: string) => parts.find((item) => item.type === type)?.value ?? ''
  // "GMT+02:00", "GMT-05:00", or plain "GMT" for a zero offset.
  const zoneName = part('timeZoneName').replace('GMT', '')
  return { date: `${part('year')}-${part('month')}-${part('day')}`, offset: zoneName === '' ? '+00:00' : zoneName }
}

export interface ClockChange {
  /** Offset before the change, e.g. "+01:00". */
  from: string
  /** Offset after the change, e.g. "+02:00". */
  to: string
  /** Forward = an hour is skipped (spring); back = an hour happens twice (autumn). */
  direction: 'forward' | 'back'
}

function offsetMinutes(offset: string): number {
  const sign = offset.startsWith('-') ? -1 : 1
  const [hours, minutes] = offset.slice(1).split(':').map(Number)
  return sign * ((hours ?? 0) * 60 + (minutes ?? 0))
}

/**
 * Whether the venue's clocks change on this local date. Samples every 15
 * minutes across the day (zones use whole or half hours, and changes happen
 * on 15-minute boundaries), so it does not depend on any slot existing.
 */
export function clockChangeOn(timeZone: string, isoDate: string): ClockChange | null {
  const midnightUtc = requireIsoDate(isoDate).getTime()
  const step = 15 * 60 * 1000
  const offsets: string[] = []
  // Local midnight is somewhere between UTC-14h and UTC+12h.
  for (let instant = midnightUtc - 14 * 60 * 60 * 1000; instant <= midnightUtc + 38 * 60 * 60 * 1000; instant += step) {
    const local = localDateAndOffset(timeZone, instant)
    if (local.date === isoDate && offsets[offsets.length - 1] !== local.offset) offsets.push(local.offset)
  }
  if (offsets.length < 2) return null
  const from = offsets[0]!
  const to = offsets[offsets.length - 1]!
  return { from, to, direction: offsetMinutes(to) > offsetMinutes(from) ? 'forward' : 'back' }
}

/** The venue's UTC offset at local noon of the date (outside any clock change). */
export function offsetOn(timeZone: string, isoDate: string): string {
  const noonUtc = requireIsoDate(isoDate).getTime() + 12 * 60 * 60 * 1000
  // Local noon is within ±14h of noon UTC; take the sample on the right local date closest to it.
  for (const shift of [0, -1, 1, -2, 2, -3, 3, -6, 6, -9, 9, -12, 12, -14, 14]) {
    const local = localDateAndOffset(timeZone, noonUtc + shift * 60 * 60 * 1000)
    if (local.date === isoDate) return local.offset
  }
  return localDateAndOffset(timeZone, noonUtc).offset
}

export interface CalendarDay {
  date: string
  weekday: Weekday
  label: string
  slots: Slot[]
  skipped: SkippedSlot[]
  exceptions: ScheduleException[]
  /** Weekly rules for this weekday; none means the room is not open that day. */
  rules: OpeningRule[]
  clockChange: ClockChange | null
}

/**
 * Groups slots by the venue-local date the API gives them. Slots are never
 * regrouped by their UTC instant, which would move late or early slots to a
 * neighbouring day for venues far from UTC.
 */
export function buildWeek(monday: string, slots: RoomSlots, schedule: RoomSchedule): CalendarDay[] {
  return weekdays.map((weekday, index) => {
    const date = addDays(monday, index)
    return {
      date,
      weekday,
      label: dayLabel(date),
      slots: slots.slots.filter((slot) => slot.localDate === date),
      skipped: slots.skipped.filter((slot) => slot.localDate === date),
      exceptions: schedule.exceptions.filter((exception) => exception.date === date),
      rules: schedule.rules.filter((rule) => rule.weekday === weekday),
      clockChange: clockChangeOn(schedule.timeZoneId, date),
    }
  })
}

/** "Closed all day", "Closed 10:00–11:00", "Capacity 10 from 14:00 to 18:00". */
export function describeException(exception: Pick<ScheduleException, 'kind' | 'startLocal' | 'endLocal' | 'capacity'>): string {
  const window = exception.startLocal && exception.endLocal ? `${exception.startLocal}–${exception.endLocal}` : null
  if (exception.kind === 'closure') return window ? `Closed ${window}` : 'Closed all day'
  return window
    ? `Capacity ${exception.capacity} from ${exception.startLocal} to ${exception.endLocal}`
    : `Capacity ${exception.capacity} all day`
}

export function describeClockChange(change: ClockChange, label: string): string {
  const offsets = `${offsetLabel(change.from)} → ${offsetLabel(change.to)}`
  return change.direction === 'forward'
    ? `Clocks go forward on ${label} (${offsets}). Start times that do not exist that night are not offered.`
    : `Clocks go back on ${label} (${offsets}). The repeated hour is offered once, at its first occurrence.`
}

/** The editable fields of a new closure or capacity limit. */
export interface ExceptionDraft {
  date: string
  kind: ExceptionKind
  wholeDay: boolean
  startLocal: string
  endLocal: string
  capacity: number | null
  note: string
}

export type ExceptionErrors = Partial<Record<'date' | 'startLocal' | 'endLocal' | 'capacity' | 'note', string>>

export function emptyExceptionDraft(date: string): ExceptionDraft {
  return { date, kind: 'closure', wholeDay: true, startLocal: '', endLocal: '', capacity: null, note: '' }
}

function isTimeOnGrid(value: string): boolean {
  const match = timePattern.exec(value)
  return !!match && Number(match[2]) % minuteStep === 0
}

/** Mirrors the API's checks so the host gets field messages before saving. */
export function validateExceptionDraft(draft: ExceptionDraft, roomCapacity: number): ExceptionErrors {
  const errors: ExceptionErrors = {}
  if (!parseIsoDate(draft.date)) errors.date = 'Choose a date.'

  if (!draft.wholeDay) {
    if (!isTimeOnGrid(draft.startLocal)) errors.startLocal = `Use a time like 09:30, on a ${minuteStep}-minute step.`
    if (!isTimeOnGrid(draft.endLocal)) errors.endLocal = `Use a time like 13:00, on a ${minuteStep}-minute step.`
    if (!errors.startLocal && !errors.endLocal && draft.endLocal <= draft.startLocal) {
      errors.endLocal = 'The end must be after the start on the same day.'
    }
  }

  if (draft.kind === 'capacity_limit') {
    const capacity = draft.capacity
    if (capacity === null || !Number.isInteger(capacity) || capacity < 1) {
      errors.capacity = 'Enter at least 1 seat; use a closure to stop sales.'
    } else if (capacity >= roomCapacity) {
      errors.capacity = `The room already has ${roomCapacity} seats; a limit must be lower.`
    }
  }

  if (draft.note.trim().length > noteMaxLength) errors.note = `At most ${noteMaxLength} characters.`
  return errors
}

export function toExceptionInput(draft: ExceptionDraft): ScheduleExceptionInput {
  const note = draft.note.trim()
  return {
    date: draft.date,
    startLocal: draft.wholeDay ? null : draft.startLocal,
    endLocal: draft.wholeDay ? null : draft.endLocal,
    kind: draft.kind,
    capacity: draft.kind === 'capacity_limit' ? draft.capacity : null,
    note: note === '' ? null : note,
  }
}

/** The schedule as a PUT body, i.e. without the server ids. */
export function toScheduleInput(schedule: RoomSchedule): RoomScheduleInput {
  return {
    rules: schedule.rules.map(({ weekday, startLocal, endLocal, slotMinutes }) => ({ weekday, startLocal, endLocal, slotMinutes })),
    exceptions: schedule.exceptions.map(({ date, startLocal, endLocal, kind, capacity, note }) => ({
      date,
      startLocal,
      endLocal,
      kind,
      capacity,
      note,
    })),
  }
}

export function withException(schedule: RoomSchedule, exception: ScheduleExceptionInput): RoomScheduleInput {
  const input = toScheduleInput(schedule)
  return { ...input, exceptions: [...input.exceptions, exception] }
}

export function withoutException(schedule: RoomSchedule, exceptionId: string): RoomScheduleInput {
  return toScheduleInput({ ...schedule, exceptions: schedule.exceptions.filter((exception) => exception.id !== exceptionId) })
}
