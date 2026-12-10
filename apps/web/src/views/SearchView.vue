<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { listCities, searchVenues, type VenueSearchResult, type VenueSummary } from '@/api/discovery'
import { ApiError } from '@/api/client'
import IntentSearch from '@/components/discovery/IntentSearch.vue'
import ResultSkeleton from '@/components/discovery/ResultSkeleton.vue'
import SearchForm from '@/components/discovery/SearchForm.vue'
import { parseSearchQuery, toRouteQuery, type SearchQuery } from '@/discovery/searchQuery'
import { formatMoney } from '@/pricing/money'

const PAGE_SIZE = 6
const SKELETON_COUNT = 3

const route = useRoute()
const router = useRouter()

const search = computed(() => parseSearchQuery(route.query))
const cities = ref<string[]>([])
const result = ref<VenueSearchResult | null>(null)
const loading = ref(false)
const error = ref<string | null>(null)
let latest = 0

async function load(query: SearchQuery) {
  const request = ++latest
  loading.value = true
  error.value = null
  try {
    const found = await searchVenues({ ...query, city: query.city || undefined, date: query.date || undefined, pageSize: PAGE_SIZE })
    // A slower, older response must not overwrite a newer search.
    if (request === latest) result.value = found
  } catch (problem) {
    if (request !== latest) return
    result.value = null
    error.value = problem instanceof ApiError ? problem.message : 'Search is unavailable right now. Try again in a moment.'
  } finally {
    if (request === latest) loading.value = false
  }
}

function go(query: SearchQuery) {
  void router.push({ name: 'search', query: toRouteQuery(query) })
}

watch(search, (query) => void load(query), { immediate: true })

onMounted(async () => {
  try {
    cities.value = await listCities()
  } catch {
    // The form still works with "Any city".
  }
})

const summary = computed(() => {
  const found = result.value
  if (!found) return ''
  const parts = [found.totalItems === 1 ? '1 venue' : `${found.totalItems} venues`]
  if (found.city) parts.push(`in ${found.city}`)
  parts.push(`for ${found.guests === 1 ? '1 guest' : `${found.guests} guests`}`)
  if (found.date) parts.push(`with free slots on ${found.date}`)
  return parts.join(' ')
})

function fromPrice(venue: VenueSummary): string | null {
  if (venue.fromHourlyRateMinor === null || venue.currency === null || venue.currencyExponent === null) return null
  return formatMoney(venue.fromHourlyRateMinor, venue.currency, venue.currencyExponent)
}

function venueLink(venue: VenueSummary) {
  const query: Record<string, string> = { guests: String(search.value.guests) }
  if (search.value.date) query.date = search.value.date
  return { name: 'venue', params: { id: venue.id }, query }
}
</script>

<template>
  <section>
    <h1>Find a space</h1>
    <p class="hint">
      Published venues only. Prices are per guest per hour before the service fee and demo tax; open a venue to see
      the full breakdown for a slot.
    </p>

    <IntentSearch
      :current="search"
      :cities="cities"
      @apply="go"
    />

    <SearchForm
      :model-value="search"
      :cities="cities"
      :busy="loading"
      @search="go"
    />

    <p
      v-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>

    <ul
      v-if="loading"
      class="results"
      aria-busy="true"
      aria-label="Loading results"
    >
      <ResultSkeleton
        v-for="n in SKELETON_COUNT"
        :key="n"
      />
    </ul>

    <template v-else-if="result">
      <p
        class="results-summary"
        aria-live="polite"
      >
        {{ summary }}
      </p>

      <p
        v-if="result.items.length === 0"
        class="notice"
      >
        No published venue matches. Try another date, fewer guests or any city.
      </p>

      <ul
        v-else
        class="results"
      >
        <li
          v-for="venue in result.items"
          :key="venue.id"
          class="result-card"
          data-testid="result"
        >
          <h2>
            <RouterLink :to="venueLink(venue)">
              {{ venue.name }}
            </RouterLink>
          </h2>
          <p class="hint">
            {{ venue.city ?? 'City not set' }} · {{ venue.timeZoneId }} · up to {{ venue.maxRoomCapacity }} guests in
            {{ venue.roomCount === 1 ? '1 room' : `${venue.roomCount} rooms` }}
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
          <p class="result-price">
            <template v-if="fromPrice(venue)">
              From <strong>{{ fromPrice(venue) }}</strong> per guest per hour
            </template>
            <template v-else>
              Prices not published yet
            </template>
            <template v-if="venue.availableSlotCount !== null">
              · {{ venue.availableSlotCount === 1 ? '1 free slot' : `${venue.availableSlotCount} free slots` }}
            </template>
          </p>
        </li>
      </ul>

      <nav
        v-if="result.totalPages > 1"
        class="pagination"
        aria-label="Result pages"
      >
        <button
          type="button"
          class="secondary"
          :disabled="result.page <= 1"
          @click="go({ ...search, page: result.page - 1 })"
        >
          Previous
        </button>
        <span>Page {{ result.page }} of {{ result.totalPages }}</span>
        <button
          type="button"
          class="secondary"
          :disabled="result.page >= result.totalPages"
          @click="go({ ...search, page: result.page + 1 })"
        >
          Next
        </button>
      </nav>
    </template>
  </section>
</template>
