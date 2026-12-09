<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import {
  cancelBooking,
  getCancellationPreview,
  listMyBookings,
  type BookingListPeriod,
  type BookingSummary,
  type CancellationPreview,
} from '@/api/bookings'
import { ApiError } from '@/api/client'
import { bookingStatusLabel, cancellationSummary, isCancelled } from '@/booking/bookingStatus'
import { clockTime } from '@/booking/holdClock'
import { formatMoney } from '@/pricing/money'

const route = useRoute()
const router = useRouter()
const period = computed<BookingListPeriod>(() => (route.query.when === 'past' ? 'past' : 'upcoming'))

const bookings = ref<BookingSummary[]>([])
const loading = ref(true)
const error = ref<string | null>(null)
const notice = ref<string | null>(null)

/** The booking whose cancellation is being confirmed, with the terms the guest is looking at. */
const confirming = ref<{ booking: BookingSummary; preview: CancellationPreview } | null>(null)
const previewLoading = ref<string | null>(null)
const cancelling = ref(false)
const cancelError = ref<string | null>(null)

async function load() {
  loading.value = true
  error.value = null
  try {
    bookings.value = await listMyBookings(period.value)
  } catch (problem) {
    error.value = problem instanceof ApiError ? problem.message : 'Your bookings could not be loaded. Try again in a moment.'
  } finally {
    loading.value = false
  }
}

watch(period, () => {
  confirming.value = null
  void load()
}, { immediate: true })

function showPeriod(when: BookingListPeriod) {
  void router.replace({ query: when === 'upcoming' ? {} : { when } })
}

function localDay(booking: BookingSummary): string {
  return new Intl.DateTimeFormat(undefined, { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric', timeZone: booking.timeZoneId }).format(
    new Date(booking.slotStartUtc),
  )
}

/** Started bookings can't be cancelled; the device clock is only used to hide the button (the API decides). */
function hasStarted(booking: BookingSummary): boolean {
  return Date.parse(booking.slotStartUtc) <= Date.now()
}

async function askToCancel(booking: BookingSummary) {
  notice.value = null
  cancelError.value = null
  previewLoading.value = booking.id
  try {
    confirming.value = { booking, preview: await getCancellationPreview(booking.id) }
  } catch (problem) {
    cancelError.value = problem instanceof ApiError ? problem.message : 'The cancellation terms could not be loaded.'
  } finally {
    previewLoading.value = null
  }
}

async function confirmCancel() {
  const current = confirming.value
  if (!current?.preview.terms) return
  cancelling.value = true
  cancelError.value = null
  try {
    const result = await cancelBooking(current.booking.id, current.preview.terms.refundMinor)
    notice.value = `Booking ${current.booking.confirmationCode} is cancelled. ${
      result.terms.refundMinor > 0
        ? `A refund of ${formatMoney(result.terms.refundMinor, result.terms.currency, current.booking.currencyExponent)} is pending (demo: no money moves).`
        : 'No refund is due.'
    }`
    confirming.value = null
    await load()
  } catch (problem) {
    if (problem instanceof ApiError && problem.code === 'cancellation_terms_changed') {
      // A refund window closed while the guest was deciding: show the new terms instead.
      confirming.value = { booking: current.booking, preview: await getCancellationPreview(current.booking.id) }
      cancelError.value = 'The refund changed while you were deciding. Check the new amount below.'
    } else {
      cancelError.value = problem instanceof ApiError ? problem.message : 'The booking could not be cancelled. Try again in a moment.'
    }
  } finally {
    cancelling.value = false
  }
}
</script>

<template>
  <section class="my-bookings">
    <h1>My bookings</h1>

    <div
      class="tabs"
      role="group"
      aria-label="Which bookings"
    >
      <button
        type="button"
        :class="['secondary', { active: period === 'upcoming' }]"
        :aria-pressed="period === 'upcoming'"
        @click="showPeriod('upcoming')"
      >
        Upcoming
      </button>
      <button
        type="button"
        :class="['secondary', { active: period === 'past' }]"
        :aria-pressed="period === 'past'"
        @click="showPeriod('past')"
      >
        Past
      </button>
    </div>

    <p
      v-if="notice"
      class="notice"
      role="status"
    >
      {{ notice }}
    </p>

    <p
      v-if="loading && bookings.length === 0"
      aria-busy="true"
    >
      Loading your bookings…
    </p>
    <p
      v-else-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>
    <p v-else-if="bookings.length === 0">
      {{ period === 'upcoming' ? 'You have no upcoming bookings.' : 'You have no past bookings yet.' }}
      <RouterLink :to="{ name: 'search' }">
        Find a space
      </RouterLink>
    </p>

    <ul
      v-else
      class="booking-list"
    >
      <li
        v-for="booking in bookings"
        :key="booking.id"
        :data-testid="`booking-${booking.confirmationCode}`"
      >
        <div class="booking-row">
          <div>
            <strong>{{ booking.venueName }}</strong> · {{ booking.roomName }}
            <div>
              {{ localDay(booking) }}, {{ clockTime(booking.slotStartUtc, booking.timeZoneId) }}–{{ clockTime(booking.slotEndUtc, booking.timeZoneId) }}
              <span class="hint">venue time</span>
            </div>
            <div class="hint">
              {{ booking.confirmationCode }} · {{ booking.quantity }} {{ booking.quantity === 1 ? 'seat' : 'seats' }} ·
              {{ formatMoney(booking.totalMinor, booking.currency, booking.currencyExponent) }}
            </div>
          </div>
          <div class="booking-actions">
            <span
              :class="['status', `status-${booking.status.replace('_', '-')}`]"
              data-testid="booking-status"
            >{{ bookingStatusLabel(booking.status) }}</span>
            <RouterLink :to="{ name: 'booking', params: { bookingId: booking.id } }">
              Details
            </RouterLink>
            <button
              v-if="period === 'upcoming' && booking.status === 'confirmed' && !hasStarted(booking)"
              type="button"
              class="secondary small"
              :disabled="previewLoading === booking.id"
              :aria-expanded="confirming?.booking.id === booking.id"
              @click="askToCancel(booking)"
            >
              Cancel…
            </button>
          </div>
        </div>

        <div
          v-if="confirming?.booking.id === booking.id"
          class="cancel-confirm"
          role="region"
          :aria-label="`Cancel booking ${booking.confirmationCode}`"
        >
          <p
            v-if="cancelError"
            class="error"
            role="alert"
          >
            {{ cancelError }}
          </p>
          <p data-testid="cancel-terms">
            {{ cancellationSummary(confirming.preview, booking.currencyExponent) }}
          </p>
          <ul
            v-if="confirming.preview.cancellable"
            class="hint"
          >
            <li
              v-for="window in confirming.preview.windows.filter((item) => item.refundBasisPoints > 0)"
              :key="window.code"
            >
              {{ window.refundBasisPoints === 10000 ? 'Full refund' : `${window.refundBasisPoints / 100}% refund` }}
              until {{ clockTime(window.cancelByUtc, booking.timeZoneId) }},
              {{ new Intl.DateTimeFormat(undefined, { day: 'numeric', month: 'short', timeZone: booking.timeZoneId }).format(new Date(window.cancelByUtc)) }}
            </li>
          </ul>
          <div class="booking-actions">
            <button
              v-if="confirming.preview.cancellable"
              type="button"
              :disabled="cancelling"
              @click="confirmCancel"
            >
              {{ cancelling ? 'Cancelling…' : 'Cancel booking' }}
            </button>
            <button
              type="button"
              class="secondary"
              :disabled="cancelling"
              @click="confirming = null"
            >
              Keep booking
            </button>
          </div>
        </div>
      </li>
    </ul>
    <p
      v-if="cancelError && !confirming"
      class="error"
      role="alert"
    >
      {{ cancelError }}
    </p>
    <p
      v-if="bookings.some((item) => isCancelled(item.status))"
      class="hint"
    >
      Refunds are simulated in this demo; no payment provider is involved.
    </p>
  </section>
</template>

<style scoped>
.tabs {
  display: flex;
  gap: 0.5rem;
  margin-bottom: 1rem;
}

.tabs .active {
  font-weight: 600;
  text-decoration: underline;
}

.booking-list {
  list-style: none;
  padding: 0;
  display: grid;
  gap: 0.75rem;
}

.booking-list > li {
  border: 1px solid #d0d5dd;
  border-radius: 8px;
  padding: 0.75rem 1rem;
}

.booking-row {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: 0.75rem;
}

.booking-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.75rem;
}

.cancel-confirm {
  margin-top: 0.75rem;
  padding-top: 0.75rem;
  border-top: 1px dashed #d0d5dd;
}
</style>
