<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { getVenueDraft } from '@/api/hostVenues'
import {
  getRoomSchedule,
  listHostRooms,
  listRoomSlots,
  saveRoomSchedule,
  type HostRoom,
  type RoomSchedule,
  type RoomScheduleInput,
  type RoomSlots,
  type ScheduleException,
} from '@/api/hostInventory'
import {
  addDays,
  buildWeek,
  dayLabel,
  describeClockChange,
  describeException,
  emptyExceptionDraft,
  mondayOf,
  noteMaxLength,
  offsetLabel,
  offsetOn,
  parseIsoDate,
  skipReasonLabels,
  toExceptionInput,
  todayIn,
  validateExceptionDraft,
  weekdays,
  withException,
  withoutException,
  type ExceptionDraft,
  type ExceptionErrors,
} from '@/inventory/calendar'

const route = useRoute()
const router = useRouter()
const venueId = computed(() => String(route.params.id))

const venueName = ref('')
const rooms = ref<HostRoom[]>([])
const schedule = ref<RoomSchedule | null>(null)
const etag = ref<string | null>(null)
const slots = ref<RoomSlots | null>(null)
const loading = ref(true)
const loadingSlots = ref(false)
const saving = ref(false)
const failure = ref<string | null>(null)
const message = ref<string | null>(null)
const stale = ref(false)
const draft = ref<ExceptionDraft>(emptyExceptionDraft(''))
const errors = ref<ExceptionErrors>({})

const roomId = computed(() => {
  const requested = typeof route.query.room === 'string' ? route.query.room : undefined
  return rooms.value.some((room) => room.id === requested) ? requested : rooms.value[0]?.id
})

const timeZoneId = computed(() => schedule.value?.timeZoneId ?? '')

/** Monday of the shown week, from `?week=` (any date in it) or today at the venue. */
const monday = computed(() => {
  const requested = typeof route.query.week === 'string' && parseIsoDate(route.query.week) ? route.query.week : null
  if (requested) return mondayOf(requested)
  return timeZoneId.value ? mondayOf(todayIn(timeZoneId.value)) : null
})

const days = computed(() =>
  schedule.value && slots.value && monday.value && slots.value.from === monday.value
    ? buildWeek(monday.value, slots.value, schedule.value)
    : [],
)

const clockChanges = computed(() => days.value.filter((day) => day.clockChange))
const weekOffset = computed(() => (monday.value && timeZoneId.value ? offsetOn(timeZoneId.value, monday.value) : null))
const weekTitle = computed(() => (monday.value ? `${dayLabel(monday.value)} – ${dayLabel(addDays(monday.value, 6))}` : ''))

const sortedRules = computed(() =>
  [...(schedule.value?.rules ?? [])].sort(
    (a, b) => weekdays.indexOf(a.weekday) - weekdays.indexOf(b.weekday) || a.startLocal.localeCompare(b.startLocal),
  ),
)

function describe(cause: unknown, fallback: string): string {
  if (cause instanceof ApiError) {
    if (cause.code === 'revision_mismatch') {
      stale.value = true
      return "Someone else changed this room's schedule since you opened it. Reload it, then make your change again."
    }
    if (cause.status === 404) return 'This venue or room does not exist or belongs to another host.'
    return cause.message
  }
  return fallback
}

async function loadVenue() {
  loading.value = true
  failure.value = null
  try {
    const [venue, venueRooms] = await Promise.all([getVenueDraft(venueId.value), listHostRooms(venueId.value)])
    venueName.value = venue.data.name
    rooms.value = venueRooms
  } catch (cause) {
    failure.value = describe(cause, 'Could not load the venue. Try again in a moment.')
  } finally {
    loading.value = false
  }
  if (roomId.value) await loadSchedule()
}

async function loadSchedule() {
  if (!roomId.value) return
  stale.value = false
  try {
    const response = await getRoomSchedule(venueId.value, roomId.value)
    schedule.value = response.data
    etag.value = response.etag
    if (!draft.value.date && monday.value) draft.value = emptyExceptionDraft(monday.value)
  } catch (cause) {
    failure.value = describe(cause, 'Could not load the schedule. Try again in a moment.')
    return
  }
  await loadSlots()
}

async function loadSlots() {
  if (!roomId.value || !monday.value) return
  loadingSlots.value = true
  try {
    slots.value = await listRoomSlots(venueId.value, roomId.value, monday.value, addDays(monday.value, 6))
  } catch (cause) {
    failure.value = describe(cause, 'Could not load the slots. Try again in a moment.')
  } finally {
    loadingSlots.value = false
  }
}

onMounted(loadVenue)

watch(roomId, (next, previous) => {
  if (next && previous && next !== previous) {
    message.value = null
    failure.value = null
    void loadSchedule()
  }
})

watch(monday, (next, previous) => {
  if (next && previous && next !== previous && schedule.value) void loadSlots()
})

function showWeek(date: string) {
  void router.replace({ query: { ...route.query, week: mondayOf(date) } })
}

function chooseRoom(event: Event) {
  const id = (event.target as HTMLSelectElement).value
  schedule.value = null
  slots.value = null
  void router.replace({ query: { ...route.query, room: id } })
}

function pickWeek(event: Event) {
  const value = (event.target as HTMLInputElement).value
  if (parseIsoDate(value)) showWeek(value)
}

async function save(input: RoomScheduleInput, done: string): Promise<boolean> {
  if (!schedule.value || !roomId.value) return false
  saving.value = true
  message.value = null
  failure.value = null
  try {
    const response = await saveRoomSchedule(venueId.value, roomId.value, input, etag.value ?? '"0"')
    schedule.value = response.data
    etag.value = response.etag
    message.value = done
    await loadSlots()
    return true
  } catch (cause) {
    failure.value = describe(cause, 'Could not reach the server. Nothing was saved; try again.')
    return false
  } finally {
    saving.value = false
  }
}

async function addException() {
  if (!schedule.value) return
  errors.value = validateExceptionDraft(draft.value, schedule.value.roomCapacity)
  if (Object.keys(errors.value).length > 0) return

  const input = toExceptionInput(draft.value)
  const what = input.kind === 'closure' ? 'Closure' : 'Capacity limit'
  const saved = await save(withException(schedule.value, input), `${what} added for ${dayLabel(input.date)}.`)
  if (saved) {
    draft.value = emptyExceptionDraft(input.date)
    if (monday.value !== mondayOf(input.date)) showWeek(input.date)
  }
}

async function removeException(exception: ScheduleException) {
  if (!schedule.value) return
  await save(
    withoutException(schedule.value, exception.id),
    `Removed: ${describeException(exception).toLowerCase()} on ${dayLabel(exception.date)}.`,
  )
}

function exceptionLabel(exception: ScheduleException): string {
  return `${describeException(exception)} on ${dayLabel(exception.date)}`
}
</script>

<template>
  <section class="room-calendar">
    <p>
      <RouterLink :to="{ name: 'host-venue-edit', params: { id: venueId } }">
        ← Back to the venue
      </RouterLink>
    </p>
    <h1>{{ venueName ? `${venueName} calendar` : 'Calendar' }}</h1>

    <p v-if="loading">
      Loading…
    </p>
    <p
      v-else-if="rooms.length === 0 && !failure"
      class="notice"
    >
      This venue has no rooms yet. Add one on the Rooms step of the venue, then come back to set its calendar.
    </p>

    <template v-if="!loading && rooms.length > 0">
      <div class="calendar-controls">
        <label>
          Room
          <select
            name="room"
            :value="roomId"
            @change="chooseRoom"
          >
            <option
              v-for="room in rooms"
              :key="room.id"
              :value="room.id"
            >
              {{ room.name }} ({{ room.capacity }} seats)
            </option>
          </select>
        </label>
        <label>
          Week of
          <input
            type="date"
            name="week"
            :value="monday ?? ''"
            @change="pickWeek"
          >
        </label>
        <div class="week-nav">
          <button
            type="button"
            class="secondary"
            :disabled="!monday"
            @click="showWeek(addDays(monday!, -7))"
          >
            ← Previous week
          </button>
          <button
            type="button"
            class="secondary"
            :disabled="!timeZoneId"
            @click="showWeek(todayIn(timeZoneId))"
          >
            This week
          </button>
          <button
            type="button"
            class="secondary"
            :disabled="!monday"
            @click="showWeek(addDays(monday!, 7))"
          >
            Next week →
          </button>
        </div>
      </div>

      <p
        v-if="schedule"
        class="timezone-note"
      >
        Times are local to the venue: <strong>{{ schedule.timeZoneId }}</strong>
        <template v-if="weekOffset">
          ({{ offsetLabel(weekOffset) }} on {{ monday ? dayLabel(monday) : '' }})
        </template>
        — not your browser's timezone.
      </p>
      <p
        v-for="day in clockChanges"
        :key="`change-${day.date}`"
        class="notice clock-change"
      >
        {{ describeClockChange(day.clockChange!, day.label) }}
      </p>

      <h2>{{ weekTitle }}</h2>
      <p v-if="loadingSlots">
        Loading slots…
      </p>
      <ol
        class="calendar-week"
        :aria-busy="loadingSlots"
      >
        <li
          v-for="day in days"
          :key="day.date"
          class="calendar-day"
          :data-date="day.date"
        >
          <h3>{{ day.label }}</h3>
          <p
            v-for="exception in day.exceptions"
            :key="exception.id"
            :class="['day-exception', `day-exception-${exception.kind}`]"
          >
            {{ describeException(exception) }}<template v-if="exception.note">
              — {{ exception.note }}
            </template>
          </p>
          <p
            v-if="day.rules.length === 0"
            class="hint"
          >
            Not open on {{ day.weekday }}s.
          </p>
          <ul class="slot-list">
            <li
              v-for="slot in day.slots"
              :key="slot.startUtc"
              :class="['slot', { 'slot-limited': slot.capacityLimited }]"
              :title="`${slot.startUtc} – ${slot.endUtc}`"
            >
              <span class="slot-time">{{ slot.localStart }}–{{ slot.localEnd }}</span>
              <span
                v-if="day.clockChange"
                class="slot-offset"
              >{{ offsetLabel(slot.utcOffset) }}</span>
              <span class="slot-capacity">
                {{ slot.capacityLimited ? `${slot.capacity} of ${schedule?.roomCapacity} seats` : `${slot.capacity} seats` }}
              </span>
            </li>
            <li
              v-for="skipped in day.skipped.filter((item) => item.reason !== 'closed')"
              :key="`skipped-${skipped.localStart}`"
              class="slot slot-skipped"
            >
              <span class="slot-time">{{ skipped.localStart }}–{{ skipped.localEnd }}</span>
              {{ skipReasonLabels[skipped.reason] }}
            </li>
          </ul>
        </li>
      </ol>

      <div class="calendar-panels">
        <section aria-labelledby="weekly-hours">
          <h2 id="weekly-hours">
            Weekly opening hours
          </h2>
          <p
            v-if="sortedRules.length === 0"
            class="hint"
          >
            No opening hours yet, so the room offers no slots.
          </p>
          <ul v-else>
            <li
              v-for="rule in sortedRules"
              :key="rule.id"
            >
              {{ rule.weekday[0]!.toUpperCase() + rule.weekday.slice(1) }} {{ rule.startLocal }}–{{ rule.endLocal }},
              {{ rule.slotMinutes }}-minute slots
            </li>
          </ul>
        </section>

        <section aria-labelledby="exceptions">
          <h2 id="exceptions">
            Closures and capacity limits
          </h2>
          <p
            v-if="!schedule || schedule.exceptions.length === 0"
            class="hint"
          >
            None yet.
          </p>
          <ul
            v-else
            class="exception-list"
          >
            <li
              v-for="exception in schedule.exceptions"
              :key="exception.id"
            >
              <button
                type="button"
                class="link-button"
                @click="showWeek(exception.date)"
              >
                {{ exceptionLabel(exception) }}
              </button>
              <template v-if="exception.note">
                — {{ exception.note }}
              </template>
              <button
                type="button"
                class="secondary small"
                :disabled="saving"
                :aria-label="`Remove ${exceptionLabel(exception)}`"
                @click="removeException(exception)"
              >
                Remove
              </button>
            </li>
          </ul>

          <form
            class="exception-form"
            novalidate
            @submit.prevent="addException"
          >
            <fieldset :disabled="saving || !schedule">
              <legend>Add a closure or capacity limit</legend>
              <label>
                Date
                <input
                  v-model="draft.date"
                  type="date"
                  name="exceptionDate"
                  :aria-invalid="!!errors.date"
                >
              </label>
              <p
                v-if="errors.date"
                class="field-error"
              >
                {{ errors.date }}
              </p>

              <div
                class="choice-row"
                role="radiogroup"
                aria-label="Type"
              >
                <label>
                  <input
                    v-model="draft.kind"
                    type="radio"
                    name="kind"
                    value="closure"
                  >
                  Closure
                </label>
                <label>
                  <input
                    v-model="draft.kind"
                    type="radio"
                    name="kind"
                    value="capacity_limit"
                  >
                  Capacity limit
                </label>
              </div>

              <label
                v-if="draft.kind === 'capacity_limit'"
              >
                Seats on sale
                <input
                  v-model.number="draft.capacity"
                  type="number"
                  name="capacity"
                  min="1"
                  :max="schedule ? schedule.roomCapacity - 1 : undefined"
                  :aria-invalid="!!errors.capacity"
                >
              </label>
              <p
                v-if="errors.capacity"
                class="field-error"
              >
                {{ errors.capacity }}
              </p>

              <label class="inline">
                <input
                  v-model="draft.wholeDay"
                  type="checkbox"
                  name="wholeDay"
                >
                Whole day
              </label>
              <div
                v-if="!draft.wholeDay"
                class="time-row"
              >
                <label>
                  From (local time)
                  <input
                    v-model="draft.startLocal"
                    type="time"
                    name="startLocal"
                    :step="300"
                    :aria-invalid="!!errors.startLocal"
                  >
                </label>
                <label>
                  To (local time)
                  <input
                    v-model="draft.endLocal"
                    type="time"
                    name="endLocal"
                    :step="300"
                    :aria-invalid="!!errors.endLocal"
                  >
                </label>
              </div>
              <p
                v-if="errors.startLocal || errors.endLocal"
                class="field-error"
              >
                {{ errors.startLocal ?? errors.endLocal }}
              </p>
              <p
                v-if="!draft.wholeDay"
                class="hint"
              >
                Every slot that overlaps this window is affected.
              </p>

              <label>
                Note (optional)
                <input
                  v-model="draft.note"
                  name="note"
                  :maxlength="noteMaxLength"
                  :aria-invalid="!!errors.note"
                >
              </label>
              <p
                v-if="errors.note"
                class="field-error"
              >
                {{ errors.note }}
              </p>
              <button type="submit">
                {{ saving ? 'Saving…' : 'Add to calendar' }}
              </button>
            </fieldset>
          </form>
        </section>
      </div>
    </template>

    <p
      v-if="failure"
      class="error"
      role="alert"
    >
      {{ failure }}
      <button
        v-if="stale"
        type="button"
        class="secondary small"
        @click="loadSchedule"
      >
        Reload schedule
      </button>
    </p>
    <p
      v-if="message"
      class="success"
      role="status"
    >
      {{ message }}
    </p>
  </section>
</template>
