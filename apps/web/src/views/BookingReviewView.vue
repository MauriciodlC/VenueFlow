<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { confirmBooking, getHold, type Hold } from '@/api/bookings'
import { ApiError } from '@/api/client'
import PriceBreakdown from '@/components/discovery/PriceBreakdown.vue'
import { clockTime, formatRemaining, remainingMs, serverClockOffset, spokenRemaining } from '@/booking/holdClock'
import { intentKey } from '@/booking/intentKeys'

/**
 * Review a hold and confirm it before it runs out. The countdown follows the
 * server's clock (see holdClock.ts); when it reaches zero the page asks the
 * server again rather than trusting the device.
 */

const route = useRoute()
const router = useRouter()

const holdId = computed(() => String(route.params.holdId))

const hold = ref<Hold | null>(null)
const offsetMs = ref(0)
const now = ref(Date.now())
const loading = ref(true)
const notFound = ref(false)
const error = ref<string | null>(null)

const confirming = ref(false)
const confirmError = ref<string | null>(null)
/** Set when another tab (or an earlier visit) already turned this hold into a booking. */
const confirmedElsewhere = ref<string | null>(null)

let timer: ReturnType<typeof setInterval> | undefined
let refreshingAfterExpiry = false

const left = computed(() => (hold.value ? remainingMs(hold.value.expiresAtUtc, offsetMs.value, now.value) : 0))
const status = computed(() => {
  const current = hold.value
  if (!current) return null
  if (current.status === 'active' && left.value === 0) return 'expired'
  return current.status
})
const timeZoneId = computed(() => hold.value?.quote.slot.timeZoneId ?? 'UTC')
const spoken = computed(() => spokenRemaining(left.value))
const venueLink = computed(() => {
  const quote = hold.value?.quote
  if (!quote) return { name: 'search' as const }
  const query: Record<string, string> = { date: quote.slot.localDate }
  if (quote.price.partySize !== 1) query.guests = String(quote.price.partySize)
  return { name: 'venue' as const, params: { id: quote.venueId }, query }
})

function apply(value: Hold, receivedAtMs: number) {
  hold.value = value
  offsetMs.value = serverClockOffset(value.serverNowUtc, receivedAtMs)
  now.value = Date.now()
}

function startTimer() {
  stopTimer()
  timer = setInterval(() => {
    now.value = Date.now()
    if (status.value === 'expired' && hold.value?.status === 'active' && !refreshingAfterExpiry) void refreshAfterExpiry()
  }, 1000)
}

function stopTimer() {
  if (timer !== undefined) clearInterval(timer)
  timer = undefined
}

async function load() {
  loading.value = true
  notFound.value = false
  error.value = null
  try {
    const result = await getHold(holdId.value)
    apply(result.value, result.receivedAtMs)
    if (result.value.status === 'confirmed' && result.value.bookingId) {
      await router.replace({ name: 'booking', params: { bookingId: result.value.bookingId } })
      return
    }
    startTimer()
  } catch (problem) {
    if (problem instanceof ApiError && problem.status === 404) notFound.value = true
    else error.value = problem instanceof ApiError ? problem.message : 'This hold could not be loaded. Try again in a moment.'
  } finally {
    loading.value = false
  }
}

/** The local countdown hit zero: let the server say what the hold is now. */
async function refreshAfterExpiry() {
  refreshingAfterExpiry = true
  try {
    const result = await getHold(holdId.value)
    apply(result.value, result.receivedAtMs)
  } catch {
    // Keep showing it as expired; confirming would be refused anyway.
  } finally {
    refreshingAfterExpiry = false
  }
}

async function confirm() {
  const current = hold.value
  if (!current || confirming.value) return
  confirming.value = true
  confirmError.value = null
  try {
    const result = await confirmBooking(current.id, intentKey('confirm', current.id))
    stopTimer()
    await router.replace({ name: 'booking', params: { bookingId: result.value.id } })
  } catch (problem) {
    await explain(problem)
  } finally {
    confirming.value = false
  }
}

async function explain(problem: unknown) {
  if (!(problem instanceof ApiError)) {
    // Network failure: the request may or may not have arrived. The button
    // retries with the same key, so a second try cannot book twice.
    confirmError.value = 'We could not reach VenueFlow. Your booking may not be confirmed yet. Try again; it will not book twice.'
    return
  }

  if (problem.code === 'hold_already_confirmed') {
    try {
      const result = await getHold(holdId.value)
      apply(result.value, result.receivedAtMs)
      confirmedElsewhere.value = result.value.bookingId
    } catch {
      confirmedElsewhere.value = null
    }
    stopTimer()
    confirmError.value = 'This hold was already confirmed, probably in another tab or window. Nothing was booked twice.'
    return
  }

  if (problem.code === 'hold_expired') {
    await refreshAfterExpiry()
    confirmError.value = 'Your hold ran out before it could be confirmed. The seats are back on sale.'
    return
  }

  confirmError.value = problem.message
}

watch(holdId, () => void load(), { immediate: true })
onBeforeUnmount(stopTimer)
</script>

<template>
  <section class="booking-review">
    <p>
      <RouterLink :to="venueLink">
        ← Back to the venue
      </RouterLink>
    </p>
    <h1>Review your booking</h1>

    <div
      v-if="loading && !hold"
      class="skeleton-block"
      aria-busy="true"
      data-testid="hold-skeleton"
    >
      <span class="skeleton-line title" />
      <span class="skeleton-line" />
    </div>

    <p
      v-else-if="notFound"
      class="notice"
    >
      This hold does not exist or belongs to another account.
    </p>

    <p
      v-else-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>

    <div
      v-else-if="hold"
      class="venue-layout"
    >
      <div>
        <h2>{{ hold.quote.venueName }} · {{ hold.quote.roomName }}</h2>
        <p data-testid="slot-time">
          {{ hold.quote.slot.localDate }}, {{ hold.quote.slot.localStart }}–{{ hold.quote.slot.localEnd }}
          <span class="hint">(UTC{{ hold.quote.slot.utcOffset }}, {{ hold.quote.slot.timeZoneId }})</span>
        </p>
        <p>{{ hold.quantity === 1 ? '1 seat held' : `${hold.quantity} seats held` }}</p>
        <PriceBreakdown :price="hold.quote.price" />
      </div>

      <aside
        class="quote-panel hold-panel"
        :data-status="status"
      >
        <template v-if="status === 'active'">
          <p class="hold-timer-label">
            Seats held for
          </p>
          <p
            class="hold-timer"
            role="timer"
            aria-hidden="true"
            data-testid="hold-countdown"
          >
            {{ formatRemaining(left) }}
          </p>
          <p
            class="visually-hidden"
            aria-live="polite"
          >
            {{ spoken }}
          </p>
          <p
            class="hint"
            data-testid="hold-expiry"
          >
            Until {{ clockTime(hold.expiresAtUtc, timeZoneId) }}, venue time. The server's clock decides, not this device's.
          </p>
          <button
            type="button"
            :disabled="confirming"
            data-testid="confirm-booking"
            @click="confirm"
          >
            {{ confirming ? 'Confirming…' : 'Confirm booking' }}
          </button>
          <p class="hint">
            Demo only: no payment is taken.
          </p>
        </template>

        <template v-else-if="status === 'expired'">
          <p
            class="notice"
            data-testid="hold-expired"
          >
            Your hold ran out at {{ clockTime(hold.expiresAtUtc, timeZoneId) }}, venue time, and the seats are back on sale.
          </p>
          <RouterLink :to="venueLink">
            Pick a slot again
          </RouterLink>
        </template>

        <template v-else-if="status === 'confirmed'">
          <p class="success">
            This hold is confirmed.
          </p>
        </template>

        <p
          v-if="confirmError"
          class="error"
          role="alert"
        >
          {{ confirmError }}
        </p>
        <RouterLink
          v-if="confirmedElsewhere"
          :to="{ name: 'booking', params: { bookingId: confirmedElsewhere } }"
          data-testid="existing-booking"
        >
          See the booking
        </RouterLink>
      </aside>
    </div>
  </section>
</template>
