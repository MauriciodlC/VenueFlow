<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { getBooking, type Booking } from '@/api/bookings'
import { ApiError } from '@/api/client'
import PriceBreakdown from '@/components/discovery/PriceBreakdown.vue'
import { clockTime } from '@/booking/holdClock'
import { formatMoney } from '@/pricing/money'

const route = useRoute()
const bookingId = computed(() => String(route.params.bookingId))

const booking = ref<Booking | null>(null)
const loading = ref(true)
const notFound = ref(false)
const error = ref<string | null>(null)

async function load() {
  loading.value = true
  notFound.value = false
  error.value = null
  try {
    booking.value = await getBooking(bookingId.value)
  } catch (problem) {
    if (problem instanceof ApiError && problem.status === 404) notFound.value = true
    else error.value = problem instanceof ApiError ? problem.message : 'This booking could not be loaded. Try again in a moment.'
  } finally {
    loading.value = false
  }
}

watch(bookingId, () => void load(), { immediate: true })
</script>

<template>
  <section class="booking-confirmation">
    <div
      v-if="loading && !booking"
      class="skeleton-block"
      aria-busy="true"
    >
      <span class="skeleton-line title" />
      <span class="skeleton-line" />
    </div>

    <p
      v-else-if="notFound"
      class="notice"
    >
      This booking does not exist or belongs to another account.
    </p>

    <p
      v-else-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>

    <template v-else-if="booking">
      <h1>Booking confirmed</h1>
      <p
        class="confirmation-code"
        data-testid="confirmation-code"
      >
        {{ booking.confirmationCode }}
      </p>
      <dl>
        <dt>Venue</dt>
        <dd>{{ booking.quote.venueName }} · {{ booking.quote.roomName }}</dd>
        <dt>When</dt>
        <dd>
          {{ booking.quote.slot.localDate }}, {{ booking.quote.slot.localStart }}–{{ booking.quote.slot.localEnd }}
          <span class="hint">(UTC{{ booking.quote.slot.utcOffset }}, {{ booking.quote.slot.timeZoneId }})</span>
        </dd>
        <dt>Seats</dt>
        <dd>{{ booking.quantity }}</dd>
        <dt>Status</dt>
        <dd data-testid="booking-status">
          {{ booking.status }}
        </dd>
        <dt>Total</dt>
        <dd>{{ formatMoney(booking.totalMinor, booking.currency, booking.quote.price.currencyExponent) }}</dd>
        <dt>Confirmed at</dt>
        <dd>{{ clockTime(booking.confirmedAtUtc, booking.quote.slot.timeZoneId) }}, venue time</dd>
      </dl>
      <PriceBreakdown :price="booking.quote.price" />
      <p class="hint">
        Demo only: no payment was taken. Keep the code to find this booking later.
      </p>
      <p>
        <RouterLink :to="{ name: 'search' }">
          Find another space
        </RouterLink>
      </p>
    </template>
  </section>
</template>
