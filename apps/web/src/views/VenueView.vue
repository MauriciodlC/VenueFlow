<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import {
  createQuote,
  getAvailability,
  getVenue,
  previewQuote,
  type AvailableSlot,
  type Quote,
  type RoomAvailability,
  type VenueAvailability,
  type VenueDetail,
} from '@/api/discovery'
import { ApiError } from '@/api/client'
import { placeHold } from '@/api/bookings'
import { joinWaitlist, type WaitlistEntry } from '@/api/waitlist'
import { forgetIntent, intentKey } from '@/booking/intentKeys'
import { queuePlace, waitlistProblem } from '@/booking/waitlist'
import PriceBreakdown from '@/components/discovery/PriceBreakdown.vue'
import PolicyQuestionPanel from '@/components/policies/PolicyQuestionPanel.vue'
import { parseSearchQuery } from '@/discovery/searchQuery'
import { todayIn } from '@/inventory/calendar'
import { formatMoney } from '@/pricing/money'
import { useSessionStore } from '@/stores/session'

const route = useRoute()
const router = useRouter()
const session = useSessionStore()

const venueId = computed(() => String(route.params.id))
const search = computed(() => parseSearchQuery(route.query))

const venue = ref<VenueDetail | null>(null)
const availability = ref<VenueAvailability | null>(null)
const loading = ref(true)
const notFound = ref(false)
const error = ref<string | null>(null)

/** `soldOut`: the party no longer fits, so the saved quote goes to the slot's waitlist instead of a hold. */
const selected = ref<{ room: RoomAvailability; slot: AvailableSlot; soldOut: boolean } | null>(null)
const quote = ref<Quote | null>(null)
const quoting = ref(false)
const quoteError = ref<string | null>(null)
const saved = ref<Quote | null>(null)
const saving = ref(false)
const holding = ref(false)
const joining = ref(false)
const joined = ref<WaitlistEntry | null>(null)

const date = ref('')
const guests = ref(1)

function message(problem: unknown, fallback: string): string {
  return problem instanceof ApiError ? problem.message : fallback
}

async function load() {
  loading.value = true
  error.value = null
  notFound.value = false
  selected.value = null
  quote.value = null
  saved.value = null
  joined.value = null
  try {
    const detail = await getVenue(venueId.value)
    venue.value = detail
    // Without a date in the URL, show today as the venue's own calendar sees it.
    const day = search.value.date || todayIn(detail.timeZoneId)
    date.value = day
    guests.value = search.value.guests
    availability.value = await getAvailability(detail.id, day, search.value.guests)
  } catch (problem) {
    if (problem instanceof ApiError && problem.status === 404) notFound.value = true
    else error.value = message(problem, 'This venue could not be loaded. Try again in a moment.')
  } finally {
    loading.value = false
  }
}

watch(() => [venueId.value, search.value.date, search.value.guests], () => void load(), { immediate: true })

function applyFilters() {
  const query: Record<string, string> = { date: date.value }
  if (guests.value !== 1) query.guests = String(guests.value)
  void router.push({ name: 'venue', params: { id: venueId.value }, query })
}

async function choose(room: RoomAvailability, slot: AvailableSlot, soldOut = false) {
  selected.value = { room, slot, soldOut }
  quote.value = null
  saved.value = null
  joined.value = null
  quoteError.value = null
  quoting.value = true
  try {
    quote.value = await previewQuote({ venueId: venueId.value, roomId: room.roomId, startUtc: slot.startUtc, partySize: search.value.guests })
  } catch (problem) {
    quoteError.value = message(problem, 'The price could not be calculated. Pick the slot again.')
  } finally {
    quoting.value = false
  }
}

async function save() {
  if (!selected.value) return
  const request = {
    venueId: venueId.value,
    roomId: selected.value.room.roomId,
    startUtc: selected.value.slot.startUtc,
    partySize: search.value.guests,
  }
  saving.value = true
  quoteError.value = null
  try {
    saved.value = await createQuote({ ...request, currency: quote.value?.price.currency })
    quote.value = saved.value
  } catch (problem) {
    quoteError.value = message(problem, 'The quote could not be saved.')
    // The venue switched currency since the preview: show the new price so the
    // guest can decide again rather than saving amounts they never saw.
    if (problem instanceof ApiError && problem.code === 'currency_mismatch') {
      try {
        quote.value = await previewQuote(request)
      } catch {
        quote.value = null
      }
    }
  } finally {
    saving.value = false
  }
}

/** Claim the seats for 10 minutes and move on to the review page. */
async function hold() {
  const quoteId = saved.value?.id
  if (!quoteId || holding.value) return
  holding.value = true
  quoteError.value = null
  try {
    const result = await placeHold(quoteId, intentKey('hold', quoteId))
    await router.push({ name: 'booking-review', params: { holdId: result.value.id } })
  } catch (problem) {
    quoteError.value = message(problem, 'We could not reach VenueFlow. Try again; your seats will not be held twice.')
    if (problem instanceof ApiError && problem.code === 'inventory_unavailable') {
      // Someone else took the seats first: a new attempt needs a new key, and
      // the slot list should show what is really left.
      // Someone else took the seats first: the saved quote can still join the waitlist.
      forgetIntent('hold', quoteId)
      if (selected.value) selected.value = { ...selected.value, soldOut: true }
      quoteError.value = 'Those seats were just taken. Join the waitlist below, or pick another slot.'
      await refreshAvailability()
    } else if (problem instanceof ApiError && problem.code === 'quote_expired') {
      forgetIntent('hold', quoteId)
      saved.value = null
      quoteError.value = 'This price expired after 15 minutes. Save the quote again to see the current price.'
    }
  } finally {
    holding.value = false
  }
}

/** Queue for the sold-out slot with the saved quote; seats are offered later as a real hold. */
async function joinQueue() {
  const quoteId = saved.value?.id
  if (!quoteId || joining.value) return
  joining.value = true
  quoteError.value = null
  try {
    const result = await joinWaitlist(quoteId, intentKey('waitlist-join', quoteId))
    joined.value = result.value
    forgetIntent('waitlist-join', quoteId)
  } catch (problem) {
    const code = problem instanceof ApiError ? problem.code : null
    quoteError.value =
      waitlistProblem(code) ?? message(problem, 'We could not reach VenueFlow. Try again; you will not be queued twice.')
    if (code === 'seats_available' && selected.value) {
      // Seats came back: offer the hold instead.
      forgetIntent('waitlist-join', quoteId)
      selected.value = { ...selected.value, soldOut: false }
      await refreshAvailability()
    } else if (code === 'quote_expired') {
      forgetIntent('waitlist-join', quoteId)
      saved.value = null
    } else if (code === 'waitlist_already_joined') {
      forgetIntent('waitlist-join', quoteId)
    }
  } finally {
    joining.value = false
  }
}

async function refreshAvailability() {
  const current = venue.value
  if (!current) return
  try {
    availability.value = await getAvailability(current.id, date.value, search.value.guests)
  } catch {
    // Keep the list we have; the error above already tells the guest what happened.
  }
}

function rate(slot: AvailableSlot): string {
  const current = availability.value
  if (!current?.currency || current.currencyExponent === null) return ''
  return formatMoney(slot.hourlyRateMinor, current.currency, current.currencyExponent)
}

function partyLabel(count: number): string {
  return count === 1 ? '1 guest' : `${count} guests`
}

function isSelected(room: RoomAvailability, slot: AvailableSlot): boolean {
  return selected.value?.room.roomId === room.roomId && selected.value.slot.startUtc === slot.startUtc
}

function expiresAt(value: string, timeZoneId: string): string {
  return new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', timeZone: timeZoneId, timeZoneName: 'short' }).format(new Date(value))
}
</script>

<template>
  <section>
    <p>
      <RouterLink :to="{ name: 'search', query: { ...(search.date ? { date: search.date } : {}), ...(search.guests !== 1 ? { guests: String(search.guests) } : {}) } }">
        ← Back to results
      </RouterLink>
    </p>

    <div
      v-if="loading && !venue"
      class="skeleton-block"
      aria-busy="true"
      data-testid="venue-skeleton"
    >
      <span class="skeleton-line title" />
      <span class="skeleton-line" />
      <span class="skeleton-line short" />
    </div>

    <p
      v-else-if="notFound"
      class="notice"
    >
      This venue is not available. It may not be published yet.
    </p>

    <p
      v-else-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>

    <template v-else-if="venue">
      <h1>{{ venue.name }}</h1>
      <p class="hint">
        {{ [venue.addressLine, venue.city].filter(Boolean).join(', ') }} · times are local to the venue ({{ venue.timeZoneId }})
      </p>
      <p v-if="venue.description">
        {{ venue.description }}
      </p>
      <p
        v-if="venue.accessibilityNotes"
        class="hint"
      >
        Access: {{ venue.accessibilityNotes }}
      </p>

      <form
        class="search-form"
        @submit.prevent="applyFilters"
      >
        <label>
          Date
          <input
            v-model="date"
            name="date"
            type="date"
            required
          >
        </label>
        <label>
          Guests
          <input
            v-model.number="guests"
            name="guests"
            type="number"
            min="1"
            max="1000"
            required
          >
        </label>
        <button type="submit">
          Show slots
        </button>
      </form>

      <div class="venue-layout">
        <div>
          <ul
            v-if="loading"
            class="results"
            aria-busy="true"
          >
            <li
              v-for="n in 2"
              :key="n"
              class="result-card skeleton-block"
              aria-hidden="true"
            >
              <span class="skeleton-line title" />
              <span class="skeleton-line" />
            </li>
          </ul>
          <template v-else-if="availability">
            <section
              v-for="room in availability.rooms"
              :key="room.roomId"
              class="result-card"
              :aria-label="room.name"
            >
              <h2>{{ room.name }} <span class="hint">· up to {{ room.capacity }} guests</span></h2>
              <p
                v-if="room.slots.length === 0"
                class="hint"
              >
                No free slots for {{ partyLabel(availability.guests) }} on {{ availability.date }}.
              </p>
              <ul
                v-else
                class="slot-choices"
              >
                <li
                  v-for="slot in room.slots"
                  :key="slot.startUtc"
                >
                  <button
                    type="button"
                    class="slot-choice"
                    :aria-pressed="isSelected(room, slot) ? 'true' : 'false'"
                    @click="choose(room, slot)"
                  >
                    <span class="slot-time">{{ slot.localStart }}–{{ slot.localEnd }}</span>
                    <span>{{ rate(slot) }}/guest-hour</span>
                    <span class="hint">{{ slot.seatsLeft }} seats</span>
                  </button>
                </li>
              </ul>
              <template v-if="room.soldOutSlots.length > 0">
                <h3 class="sold-out-heading">
                  Sold out for {{ partyLabel(availability.guests) }} · join the waitlist
                </h3>
                <ul
                  class="slot-choices"
                  data-testid="sold-out-slots"
                >
                  <li
                    v-for="slot in room.soldOutSlots"
                    :key="slot.startUtc"
                  >
                    <button
                      type="button"
                      class="slot-choice sold-out"
                      :aria-pressed="isSelected(room, slot) ? 'true' : 'false'"
                      :aria-label="`${slot.localStart} to ${slot.localEnd}, sold out, ${slot.seatsLeft} seats left: join the waitlist`"
                      @click="choose(room, slot, true)"
                    >
                      <span class="slot-time">{{ slot.localStart }}–{{ slot.localEnd }}</span>
                      <span>{{ rate(slot) }}/guest-hour</span>
                      <span class="hint">{{ slot.seatsLeft === 0 ? 'Full' : `Only ${slot.seatsLeft} left` }}</span>
                    </button>
                  </li>
                </ul>
              </template>
            </section>
          </template>
        </div>

        <aside
          v-if="selected"
          class="quote-panel"
          aria-live="polite"
        >
          <h2>{{ selected.room.name }}, {{ selected.slot.localStart }}–{{ selected.slot.localEnd }}</h2>
          <p class="hint">
            {{ availability?.date }} · UTC{{ selected.slot.utcOffset }} · {{ partyLabel(search.guests) }}
          </p>
          <p
            v-if="selected.soldOut && !joined"
            class="notice"
          >
            Sold out for your party. Save the quote and join the waitlist: when seats free up you get an offer that
            holds them for 30 minutes at this price.
          </p>
          <p
            v-if="quoteError"
            class="error"
            role="alert"
          >
            {{ quoteError }}
          </p>
          <PriceBreakdown
            :price="quote?.price ?? null"
            :loading="quoting"
          />
          <template v-if="quote && !quoting">
            <div
              v-if="joined"
              class="success"
              data-testid="waitlist-joined"
            >
              <p>
                You're on the waitlist{{ joined.position ? `, ${queuePlace(joined.position)}` : '' }}.
                We'll offer you the seats when they free up.
              </p>
              <RouterLink :to="{ name: 'my-waitlist' }">
                See your waitlist
              </RouterLink>
            </div>
            <template v-else-if="saved?.expiresAtUtc">
              <p class="success">
                Quote saved. This price is held for you until {{ expiresAt(saved.expiresAtUtc, saved.slot.timeZoneId) }}.
              </p>
              <button
                v-if="selected.soldOut"
                type="button"
                :disabled="joining"
                data-testid="join-waitlist"
                @click="joinQueue"
              >
                {{ joining ? 'Joining…' : 'Join the waitlist' }}
              </button>
              <button
                v-else
                type="button"
                :disabled="holding"
                data-testid="hold-seats"
                @click="hold"
              >
                {{ holding ? 'Holding seats…' : 'Hold seats and review' }}
              </button>
            </template>
            <button
              v-else-if="session.hasRole('guest')"
              type="button"
              :disabled="saving"
              @click="save"
            >
              Save this quote
            </button>
            <p
              v-else-if="!session.isSignedIn"
              class="hint"
            >
              <RouterLink :to="{ name: 'sign-in', query: { redirect: route.fullPath } }">
                Sign in as a guest
              </RouterLink>
              to save this quote.
            </p>
          </template>
        </aside>
      </div>

      <PolicyQuestionPanel :venue-id="venue.id" />
    </template>
  </section>
</template>
