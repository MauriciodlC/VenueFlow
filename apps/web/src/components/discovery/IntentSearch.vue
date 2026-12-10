<script setup lang="ts">
import { nextTick, reactive, ref } from 'vue'
import { ApiError } from '@/api/client'
import { parseIntent, type ParsedIntent } from '@/api/searchIntent'
import { MAX_GUESTS, type SearchQuery } from '@/discovery/searchQuery'
import { MAX_INTENT_LENGTH, describeDraft, draftFromIntent, intentErrorMessage } from '@/discovery/intentFilters'

const props = defineProps<{
  current: SearchQuery
  cities: string[]
}>()

const emit = defineEmits<{
  apply: [query: SearchQuery]
}>()

const sentence = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const intent = ref<ParsedIntent | null>(null)
const draft = reactive<SearchQuery>({ city: '', date: '', guests: 1, page: 1 })
const heading = ref<HTMLElement | null>(null)
let latest = 0

async function suggest() {
  const text = sentence.value.trim()
  if (!text) {
    error.value = intentErrorMessage(null, 'query_required')
    return
  }

  const request = ++latest
  busy.value = true
  error.value = null
  try {
    const parsed = await parseIntent(text)
    if (request !== latest) return
    intent.value = parsed
    Object.assign(draft, draftFromIntent(parsed, props.current, props.cities))
    await nextTick()
    heading.value?.focus()
  } catch (problem) {
    if (request !== latest) return
    intent.value = null
    error.value = problem instanceof ApiError
      ? intentErrorMessage(problem.status, problem.code)
      : intentErrorMessage(null, null)
  } finally {
    if (request === latest) busy.value = false
  }
}

function apply() {
  const guests = Math.min(MAX_GUESTS, Math.max(1, Math.trunc(Number(draft.guests)) || 1))
  emit('apply', { city: draft.city, date: draft.date, guests, page: 1 })
  intent.value = null
}

function dismiss() {
  intent.value = null
}
</script>

<template>
  <form
    class="intent-search"
    @submit.prevent="suggest"
  >
    <label>
      Describe what you need
      <textarea
        v-model="sentence"
        name="intent"
        rows="2"
        :maxlength="MAX_INTENT_LENGTH"
        placeholder="e.g. a workshop space for 12 people in Madrid on Saturday"
      />
    </label>
    <button
      type="submit"
      class="secondary"
      :disabled="busy"
    >
      {{ busy ? 'Reading…' : 'Suggest filters' }}
    </button>
    <p
      v-if="error"
      class="error"
      role="alert"
    >
      {{ error }}
    </p>
  </form>

  <section
    v-if="intent"
    class="intent-drawer"
    role="dialog"
    aria-labelledby="intent-drawer-title"
    data-testid="intent-drawer"
  >
    <h2
      id="intent-drawer-title"
      ref="heading"
      tabindex="-1"
    >
      Check these filters
    </h2>
    <p class="notice">
      Suggested from your description. They are not a booking and don't mean a venue is free — the search below
      shows what is actually available.
    </p>

    <ul
      v-if="describeDraft(intent).length"
      class="intent-read"
    >
      <li
        v-for="line in describeDraft(intent)"
        :key="line"
      >
        {{ line }}
      </li>
    </ul>

    <div class="intent-fields">
      <label>
        City
        <select
          v-model="draft.city"
          name="intent-city"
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
          v-model="draft.date"
          name="intent-date"
          type="date"
        >
      </label>
      <label>
        Guests
        <input
          v-model.number="draft.guests"
          name="intent-guests"
          type="number"
          min="1"
          :max="MAX_GUESTS"
        >
      </label>
    </div>

    <template v-if="intent.unresolved.length">
      <h3>Not used as filters</h3>
      <ul
        class="intent-unresolved"
        data-testid="intent-unresolved"
      >
        <li
          v-for="note in intent.unresolved"
          :key="note.code"
        >
          {{ note.message }}
        </li>
      </ul>
    </template>

    <div class="intent-actions">
      <button
        type="button"
        @click="apply"
      >
        Search with these filters
      </button>
      <button
        type="button"
        class="secondary"
        @click="dismiss"
      >
        Discard
      </button>
    </div>
  </section>
</template>
