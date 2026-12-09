<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { checkInBooking, getBookingBoard, type HostBookingBoard, type HostBookingItem } from '@/api/hostBookings'
import {
  addDays,
  boardDayChoices,
  bookingStatusLabel,
  checkInRefusalText,
  groupByLocalDate,
  isCancelled,
  parseBoardDays,
  parseIsoDate,
} from '@/booking/bookingStatus'
import { clockTime } from '@/booking/holdClock'

const route = useRoute()
const router = useRouter()
const venueId = computed(() => String(route.params.id))
/** Null = today at the venue (the API decides, on its clock and in the venue's zone). */
const from = computed(() => parseIsoDate(route.query.from))
const days = computed(() => parseBoardDays(route.query.days))

const board = ref<HostBookingBoard | null>(null)
const loading = ref(true)
const notFound = ref(false)
const error = ref<string | null>(null)
const busy = ref<string | null>(null)
const rowMessages = ref<Record<string, string>>({})

const groups = computed(() => groupByLocalDate(board.value?.bookings ?? []))

async function load() {
  loading.value = true
  notFound.value = false
  error.value = null
  try {
    board.value = await getBookingBoard(venueId.value, from.value, days.value)
  } catch (problem) {
    if (problem instanceof ApiError && problem.status === 404) notFound.value = true
    else error.value = problem instanceof ApiError ? problem.message : 'The bookings could not be loaded. Try again in a moment.'
  } finally {
    loading.value = false
  }
}

watch([venueId, from, days], () => {
  rowMessages.value = {}
  void load()
}, { immediate: true })

function go(query: { from?: string | null; days?: number }) {
  const next: Record<string, string> = {}
  const nextFrom = query.from === undefined ? from.value : query.from
  const nextDays = query.days ?? days.value
  if (nextFrom) next.from = nextFrom
  if (nextDays !== 7) next.days = String(nextDays)
  void router.replace({ query: next })
}

function shift(direction: 1 | -1) {
  const start = from.value ?? board.value?.from
  if (start) go({ from: addDays(start, direction * days.value) })
}

function dayHeading(date: string): string {
  // Noon UTC keeps the calendar date the same in every zone the label is formatted in.
  return new Intl.DateTimeFormat(undefined, { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' }).format(new Date(`${date}T12:00:00Z`))
}

async function checkIn(item: HostBookingItem) {
  busy.value = item.bookingId
  rowMessages.value = { ...rowMessages.value, [item.bookingId]: '' }
  try {
    const { replayed } = await checkInBooking(item.bookingId)
    rowMessages.value = {
      ...rowMessages.value,
      [item.bookingId]: replayed ? 'Already checked in from another device.' : `${item.guestName} is checked in.`,
    }
  } catch (problem) {
    rowMessages.value = {
      ...rowMessages.value,
      [item.bookingId]: checkInRefusalText(problem instanceof ApiError ? problem.code : null) ?? 'Check-in failed.',
    }
  } finally {
    busy.value = null
    // The board is the source of truth (another desk or the guest may have changed something).
    await load()
  }
}
</script>

<template>
  <section class="host-bookings">
    <p>
      <RouterLink :to="{ name: 'host' }">
        ← Host workspace
      </RouterLink>
    </p>

    <p
      v-if="notFound"
      class="notice"
    >
      This venue does not exist or belongs to another host.
    </p>

    <template v-else>
      <h1>{{ board ? `Bookings: ${board.venueName}` : 'Bookings' }}</h1>

      <div
        class="board-controls"
        role="group"
        aria-label="Date range"
      >
        <button
          type="button"
          class="secondary small"
          :disabled="loading"
          @click="shift(-1)"
        >
          ← Earlier
        </button>
        <button
          type="button"
          class="secondary small"
          :disabled="loading || from === null"
          @click="go({ from: null })"
        >
          Today
        </button>
        <button
          type="button"
          class="secondary small"
          :disabled="loading"
          @click="shift(1)"
        >
          Later →
        </button>
        <label>
          Days to show
          <select
            :value="days"
            @change="go({ days: Number(($event.target as HTMLSelectElement).value) })"
          >
            <option
              v-for="choice in boardDayChoices"
              :key="choice"
              :value="choice"
            >{{ choice === 1 ? '1 day' : `${choice} days` }}</option>
          </select>
        </label>
      </div>

      <p
        v-if="board"
        class="hint"
      >
        {{ board.from === board.to ? board.from : `${board.from} to ${board.to}` }}, times in {{ board.timeZoneId }} (venue time).
      </p>

      <p
        v-if="error"
        class="error"
        role="alert"
      >
        {{ error }}
      </p>

      <dl
        v-if="board"
        class="board-summary"
        data-testid="board-summary"
      >
        <div>
          <dt>Bookings</dt>
          <dd>{{ board.summary.bookings }}</dd>
        </div>
        <div>
          <dt>Guests expected</dt>
          <dd>{{ board.summary.guestsExpected }}</dd>
        </div>
        <div>
          <dt>Awaiting check-in</dt>
          <dd>{{ board.summary.awaitingCheckIn }}</dd>
        </div>
        <div>
          <dt>Checked in</dt>
          <dd>{{ board.summary.checkedIn }}</dd>
        </div>
        <div>
          <dt>Cancelled</dt>
          <dd>{{ board.summary.cancelled }}</dd>
        </div>
      </dl>

      <p
        v-if="loading && !board"
        aria-busy="true"
      >
        Loading bookings…
      </p>
      <p v-else-if="board && board.bookings.length === 0">
        No bookings on these dates.
      </p>

      <section
        v-for="group in groups"
        :key="group.date"
        class="board-day"
      >
        <h2>{{ dayHeading(group.date) }}</h2>
        <ul class="board-list">
          <li
            v-for="item in group.items"
            :key="item.bookingId"
            :class="{ cancelled: isCancelled(item.status) }"
            :data-testid="`board-${item.confirmationCode}`"
          >
            <div class="board-time">
              <strong>{{ item.localStart }}–{{ item.localEnd }}</strong>
              <span class="hint">UTC{{ item.utcOffset }}</span>
            </div>
            <div class="board-who">
              <strong>{{ item.guestName }}</strong> · {{ item.partySize }} {{ item.partySize === 1 ? 'guest' : 'guests' }}
              <div class="hint">
                {{ item.roomName }} · {{ item.confirmationCode }}
              </div>
            </div>
            <div class="board-state">
              <span
                class="status"
                data-testid="board-status"
              >{{ bookingStatusLabel(item.status) }}</span>
              <span
                v-if="item.checkedInAtUtc"
                class="hint"
              >at {{ clockTime(item.checkedInAtUtc, board!.timeZoneId) }}</span>
              <button
                v-if="item.status === 'confirmed'"
                type="button"
                class="small"
                :disabled="!item.canCheckIn || busy === item.bookingId"
                :aria-describedby="item.canCheckIn ? undefined : `why-${item.bookingId}`"
                @click="checkIn(item)"
              >
                {{ busy === item.bookingId ? 'Checking in…' : 'Check in' }}
              </button>
              <span
                v-if="!item.canCheckIn && item.checkInRefusal"
                :id="`why-${item.bookingId}`"
                class="hint"
              >{{ checkInRefusalText(item.checkInRefusal) }}</span>
              <span
                v-if="rowMessages[item.bookingId]"
                role="status"
              >{{ rowMessages[item.bookingId] }}</span>
            </div>
          </li>
        </ul>
      </section>
    </template>
  </section>
</template>

<style scoped>
.board-controls {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.5rem;
}

.board-summary {
  display: flex;
  flex-wrap: wrap;
  gap: 1rem 2rem;
  margin: 1rem 0;
}

.board-summary dt {
  font-size: 0.85rem;
  color: #475467;
}

.board-summary dd {
  margin: 0;
  font-size: 1.4rem;
  font-weight: 600;
}

.board-list {
  list-style: none;
  padding: 0;
  display: grid;
  gap: 0.5rem;
}

.board-list > li {
  display: grid;
  grid-template-columns: 8rem 1fr auto;
  gap: 0.75rem;
  align-items: center;
  border: 1px solid #d0d5dd;
  border-radius: 8px;
  padding: 0.6rem 0.9rem;
}

.board-list > li.cancelled {
  opacity: 0.65;
}

.board-time,
.board-state {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
}

.board-state {
  align-items: flex-end;
  text-align: right;
}

@media (max-width: 40rem) {
  .board-list > li {
    grid-template-columns: 1fr;
  }

  .board-state {
    align-items: flex-start;
    text-align: left;
  }
}
</style>
