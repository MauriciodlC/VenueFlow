import { apiRequest, type ApiResponse } from './client'

export type Weekday = 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday' | 'sunday'

export type ExceptionKind = 'closure' | 'capacity_limit'

/** Why the weekly rules describe a slot that is not offered. */
export type SkipReason = 'closed' | 'nonexistent_local_time' | 'dst_transition_within_slot'

export interface HostRoom {
  id: string
  name: string
  capacity: number
  ruleCount: number
  exceptionCount: number
  scheduleRevision: number
}

/** A weekly opening window; times are the venue's local wall clock, "HH:mm". */
export interface OpeningRule {
  id: string
  weekday: Weekday
  startLocal: string
  endLocal: string
  slotMinutes: number
}

/** A dated closure or capacity limit; no times means the whole day. */
export interface ScheduleException {
  id: string
  date: string
  startLocal: string | null
  endLocal: string | null
  kind: ExceptionKind
  capacity: number | null
  note: string | null
}

export interface RoomSchedule {
  venueId: string
  roomId: string
  roomName: string
  roomCapacity: number
  timeZoneId: string
  revision: number
  rules: OpeningRule[]
  exceptions: ScheduleException[]
}

export type OpeningRuleInput = Omit<OpeningRule, 'id'>
export type ScheduleExceptionInput = Omit<ScheduleException, 'id'>

export interface RoomScheduleInput {
  rules: OpeningRuleInput[]
  exceptions: ScheduleExceptionInput[]
}

/**
 * One slot candidate. `localDate`/`localStart`/`localEnd` are the venue's wall
 * clock and are what the calendar shows; `startUtc`/`endUtc` are instants.
 */
export interface Slot {
  localDate: string
  localStart: string
  localEnd: string
  startUtc: string
  endUtc: string
  /** "+02:00", "-05:00", "+05:30". */
  utcOffset: string
  capacity: number
  capacityLimited: boolean
}

export interface SkippedSlot {
  localDate: string
  localStart: string
  localEnd: string
  reason: SkipReason
}

export interface RoomSlots {
  roomId: string
  timeZoneId: string
  from: string
  to: string
  slots: Slot[]
  skipped: SkippedSlot[]
}

const venuePath = (venueId: string) => `/api/host/venues/${venueId}/rooms`

export async function listHostRooms(venueId: string): Promise<HostRoom[]> {
  return (await apiRequest<HostRoom[]>(venuePath(venueId))).data
}

export function getRoomSchedule(venueId: string, roomId: string): Promise<ApiResponse<RoomSchedule>> {
  return apiRequest<RoomSchedule>(`${venuePath(venueId)}/${roomId}/schedule`)
}

/** Replaces rules and exceptions. A room that never had a schedule has ETag "0". */
export function saveRoomSchedule(
  venueId: string,
  roomId: string,
  input: RoomScheduleInput,
  etag: string,
): Promise<ApiResponse<RoomSchedule>> {
  return apiRequest<RoomSchedule>(`${venuePath(venueId)}/${roomId}/schedule`, { method: 'PUT', body: input, ifMatch: etag })
}

/** Slot candidates for local dates `from`..`to`, both inclusive. */
export async function listRoomSlots(venueId: string, roomId: string, from: string, to: string): Promise<RoomSlots> {
  const query = new URLSearchParams({ from, to })
  return (await apiRequest<RoomSlots>(`${venuePath(venueId)}/${roomId}/slots?${query}`)).data
}
