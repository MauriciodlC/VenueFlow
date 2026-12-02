<script setup lang="ts">
import { reactive, watch } from 'vue'
import { MAX_GUESTS, type SearchQuery } from '@/discovery/searchQuery'

const props = defineProps<{
  modelValue: SearchQuery
  cities: string[]
  busy?: boolean
}>()

const emit = defineEmits<{
  search: [query: SearchQuery]
}>()

const form = reactive({ city: '', date: '', guests: 1 })

// Follow the URL when it changes (back/forward, shared links).
watch(
  () => props.modelValue,
  (value) => {
    form.city = value.city
    form.date = value.date
    form.guests = value.guests
  },
  { immediate: true },
)

function submit() {
  const guests = Math.min(MAX_GUESTS, Math.max(1, Math.trunc(Number(form.guests)) || 1))
  // A new search always starts on the first page.
  emit('search', { city: form.city.trim(), date: form.date, guests, page: 1 })
}
</script>

<template>
  <form
    class="search-form"
    role="search"
    @submit.prevent="submit"
  >
    <label>
      City
      <select
        v-model="form.city"
        name="city"
      >
        <option value="">Any city</option>
        <option
          v-for="city in cities"
          :key="city"
          :value="city"
        >
          {{ city }}
        </option>
      </select>
    </label>
    <label>
      Date
      <input
        v-model="form.date"
        name="date"
        type="date"
      >
    </label>
    <label>
      Guests
      <input
        v-model.number="form.guests"
        name="guests"
        type="number"
        min="1"
        :max="MAX_GUESTS"
        required
      >
    </label>
    <button
      type="submit"
      :disabled="busy"
    >
      Search
    </button>
  </form>
</template>
