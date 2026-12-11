<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { acceptWaitlistOffer, declineWaitlistOffer, listMyWaitlist, type WaitlistEntry } from '@/api/waitlist'
import { clockTime, formatRemaining, remainingMs, serverClockOffset } from '@/booking/holdClock'
import { forgetIntent, intentKey } from '@/booking/intentKeys'
import { effectiveStatus, queuePlace, sortForGuest, waitlistAction, waitlistProblem, waitlistStatusLabel } from '@/booking/waitlist'

/**
 * The guest's waitlist entries. An offer holds real seats for 30 minutes; the
 * countdown follows the server's clock and the server decides on accept, so a
 * late click gets a clear refusal rather than a booking.
 */

const router = useRouter()

const entries = ref<WaitlistEntry[]>([])
const offsetMs = ref(0)
const now = ref(Date.now())
const loading = ref(true)
const error = ref<string | null>(null)
const notice = ref<string | null>(null)
/** Offer id with a request in flight, and which one. */
const busy = ref<{ offerId: string; action: 'accept' | 'decline' } | null>(null)
const confirmingDecline = ref<string | null>(null)
const rowError = ref<{ entryId: string; message: string } | null>(null)

let timer: ReturnType<typeof setInterval> | undefined
/** Poll while waiting so a new offer shows up without a reload; the API is the only source of offers. */
let poller: ReturnType<typeof setInterval> | undefined
const POLL_MS = 30_000

const sorted = computed(() => sortForGuest(entries.value, offsetMs.value, now.value))

async function load(quiet = false) {
  if (!quiet) loading.value = true
  if (!quiet) error.value = null
  try {
    const result = await listMyWaitlist()
    entries.value = result.value
    const first = result.value[0]
    if (first) offsetMs.value = serverClockOffset(first.serverNowUtc, result.receivedAtMs)
    now.value = Date.now()
  } catch (problem) {
    if (!quiet) error.value = problem instanceof ApiError ? problem.message : 'Your waitlist could not be loaded. Try again in a moment.'
  } finally {
    loading.value = false
  }
}

onMounted(() => {
  void load()
  timer = setInterval(() => (now.value = Date.now()), 1000)
  poller = setInterval(() => {
    if (!busy.value && entries.value.some((entry) => entry.status === 'waiting' || entry.status === 'offered')) void load(true)
  }, POLL_MS)
})

onBeforeUnmount(() => {
  if (timer !== undefined) clearInterval(timer)
  if (poller !== undefined) clearInterval(poller)
})

function left(entry: WaitlistEntry): number {
  return entry.offer ? remainingMs(entry.offer.expiresAtUtc, offsetMs.value, now.value) : 0
}

function localDay(entry: WaitlistEntry): string {
  return new Intl.DateTimeFormat(undefined, { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric', timeZone: entry.timeZoneId }).format(
    new Date(entry.slotStartUtc),
  )
}

function refusal(problem: unknown, fallback: string): string {
  if (problem instanceof ApiError) return waitlistProblem(problem.code) ?? problem.message
  return fallback
}

async function accept(entry: WaitlistEntry) {
  const offer = entry.offer
  if (!offer || busy.value) return
  busy.value = { offerId: offer.id, action: 'accept' }
  rowError.value = null
  confirmingDecline.value = null
  try {
    const result = await acceptWaitlistOffer(offer.id, intentKey('waitlist-accept', offer.id))
    forgetIntent('waitlist-accept', offer.id)
    await router.push({ name: 'booking', params: { bookingId: result.value.id } })
  } catch (problem) {
    rowError.value = { entryId: entry.id, message: refusal(problem, 'We could not reach VenueFlow. Try again; you will not be booked twice.') }
    if (problem instanceof ApiError && problem.code?.startsWith('waitlist_offer_')) {
      // The offer has a final answer: a new attempt would need a new key, and the list should show it.
      forgetIntent('waitlist-accept', offer.id)
      await load(true)
    }
  } finally {
    busy.value = null
  }
}

async function decline(entry: WaitlistEntry) {
  const offer = entry.offer
  if (!offer || busy.value) return
  busy.value = { offerId: offer.id, action: 'decline' }
  rowError.value = null
  try {
    const updated = await declineWaitlistOffer(offer.id)
    entries.value = entries.value.map((item) => (item.id === updated.id ? updated : item))
    confirmingDecline.value = null
    notice.value = `You declined the seats at ${entry.venueName}; they go to the next person in line.`
  } catch (problem) {
    rowError.value = { entryId: entry.id, message: refusal(problem, 'We could not reach VenueFlow. Try again.') }
    if (problem instanceof ApiError && problem.code?.startsWith('waitlist_offer_')) {
      confirmingDecline.value = null
      await load(true)
    }
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <section class="my-waitlist">
    <h1>My waitlist</h1>
    <p class="hint">
      When seats free up in a sold-out slot, the next people in line get an offer that holds the seats for 30 minutes at
      the price they were quoted.
    </p>

    <p
      v-if="notice"
      class="notice"
      role="status"
    >
      {{ notice }}
    </p>

    <p
      v-if="loading && entries.length === 0"
      aria-busy="true"
    >
      Loading your waitlist…
    </p>
    <p
      v-else-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>
    <p v-else-if="entries.length === 0">
      You are not on any waitlist.
      <RouterLink :to="{ name: 'search' }">
        Find a space
      </RouterLink>
    </p>

    <ul
      v-else
      class="waitlist"
    >
      <li
        v-for="entry in sorted"
        :key="entry.id"
        :data-testid="`waitlist-${entry.id}`"
        :class="{ offered: waitlistAction(entry, offsetMs, now) === 'answer_offer' }"
      >
        <div class="waitlist-row">
          <div>
            <strong>{{ entry.venueName }}</strong> · {{ entry.roomName }}
            <div>
              {{ localDay(entry) }}, {{ clockTime(entry.slotStartUtc, entry.timeZoneId) }}–{{ clockTime(entry.slotEndUtc, entry.timeZoneId) }}
              <span class="hint">venue time</span>
            </div>
            <div class="hint">
              {{ entry.partySize }} {{ entry.partySize === 1 ? 'guest' : 'guests' }}
              <template v-if="waitlistAction(entry, offsetMs, now) === 'wait' && entry.position">
                · {{ queuePlace(entry.position) }}
              </template>
            </div>
          </div>
          <span
            class="status"
            data-testid="waitlist-status"
          >{{ waitlistStatusLabel(effectiveStatus(entry, offsetMs, now)) }}</span>
        </div>

        <p
          v-if="rowError?.entryId === entry.id"
          class="error"
          role="alert"
        >
          {{ rowError.message }}
        </p>

        <div
          v-if="waitlistAction(entry, offsetMs, now) === 'answer_offer' && entry.offer"
          class="offer"
          role="region"
          :aria-label="`Offer for ${entry.venueName}`"
        >
          <p>
            Seats are held for you until {{ clockTime(entry.offer.expiresAtUtc, entry.timeZoneId) }}
            (<span data-testid="offer-countdown">{{ formatRemaining(left(entry)) }}</span> left).
          </p>
          <div
            v-if="confirmingDecline === entry.offer.id"
            class="offer-actions"
          >
            <span>Give the seats to the next person in line?</span>
            <button
              type="button"
              class="secondary"
              :disabled="busy !== null"
              data-testid="decline-confirm"
              @click="decline(entry)"
            >
              {{ busy?.action === 'decline' ? 'Declining…' : 'Yes, decline' }}
            </button>
            <button
              type="button"
              class="secondary"
              :disabled="busy !== null"
              @click="confirmingDecline = null"
            >
              Keep the offer
            </button>
          </div>
          <div
            v-else
            class="offer-actions"
          >
            <button
              type="button"
              :disabled="busy !== null"
              data-testid="accept-offer"
              @click="accept(entry)"
            >
              {{ busy?.offerId === entry.offer.id && busy.action === 'accept' ? 'Booking…' : 'Accept and book' }}
            </button>
            <button
              type="button"
              class="secondary"
              :disabled="busy !== null"
              data-testid="decline-offer"
              @click="confirmingDecline = entry.offer.id"
            >
              Decline…
            </button>
          </div>
        </div>

        <p v-else-if="waitlistAction(entry, offsetMs, now) === 'view_booking' && entry.offer?.bookingId">
          <RouterLink :to="{ name: 'booking', params: { bookingId: entry.offer.bookingId } }">
            View booking
          </RouterLink>
        </p>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.waitlist {
  list-style: none;
  padding: 0;
  display: grid;
  gap: 0.75rem;
}

.waitlist > li {
  border: 1px solid #d0d5dd;
  border-radius: 8px;
  padding: 0.75rem 1rem;
}

.waitlist > li.offered {
  border-color: #1d4ed8;
  box-shadow: 0 0 0 1px #1d4ed8;
}

.waitlist-row {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  align-items: flex-start;
  gap: 0.75rem;
}

.offer {
  margin-top: 0.75rem;
  padding-top: 0.75rem;
  border-top: 1px dashed #d0d5dd;
}

.offer-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.5rem;
}
</style>
