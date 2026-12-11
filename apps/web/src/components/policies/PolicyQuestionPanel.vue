<script setup lang="ts">
import { nextTick, ref } from 'vue'
import { ApiError } from '@/api/client'
import { MAX_QUESTION_LENGTH, askPolicyQuestion, type PolicyAnswer } from '@/api/policies'
import { answerSegments, noAnswerMessage, policyErrorMessage, policyKindLabel, sourceReason } from '@/policies/answer'

const props = defineProps<{ venueId: string }>()

const question = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const result = ref<PolicyAnswer | null>(null)
const resultHeading = ref<HTMLElement | null>(null)
let latest = 0

async function ask() {
  const text = question.value.trim()
  if (!text) {
    error.value = policyErrorMessage(null, 'question_required')
    return
  }

  const request = ++latest
  busy.value = true
  error.value = null
  try {
    const answer = await askPolicyQuestion(props.venueId, text)
    if (request !== latest) return
    result.value = answer
    await nextTick()
    resultHeading.value?.focus()
  } catch (problem) {
    if (request !== latest) return
    result.value = null
    error.value = problem instanceof ApiError
      ? policyErrorMessage(problem.status, problem.code)
      : policyErrorMessage(null, null)
  } finally {
    if (request === latest) busy.value = false
  }
}

function sourceAnchor(sourceId: number) {
  return `policy-source-${sourceId}`
}
</script>

<template>
  <section
    class="policy-panel"
    aria-labelledby="policy-panel-title"
  >
    <h2 id="policy-panel-title">
      Questions about the venue's policies
    </h2>
    <form
      class="policy-question"
      @submit.prevent="ask"
    >
      <label>
        Your question
        <textarea
          v-model="question"
          name="policy-question"
          rows="2"
          :maxlength="MAX_QUESTION_LENGTH"
          placeholder="Can I get a refund if I cancel two days before?"
        />
      </label>
      <button
        type="submit"
        :disabled="busy"
      >
        {{ busy ? 'Looking…' : 'Ask' }}
      </button>
      <p
        v-if="error"
        class="error"
        role="alert"
      >
        {{ error }}
      </p>
    </form>

    <div
      v-if="result"
      class="policy-result"
      data-testid="policy-result"
    >
      <h3
        ref="resultHeading"
        tabindex="-1"
      >
        {{ result.status === 'answered' ? 'Answer from the venue\'s policies' : 'No written answer' }}
      </h3>
      <template v-if="result.status === 'answered' && result.answer">
        <p
          class="policy-answer"
          data-testid="policy-answer"
        >
          <template
            v-for="(segment, index) in answerSegments(result.answer)"
            :key="index"
          >
            <span v-if="segment.kind === 'text'">{{ segment.text }}</span>
            <a
              v-else
              class="citation"
              :href="`#${sourceAnchor(segment.sourceId)}`"
              :aria-label="`Source ${segment.sourceId}`"
            >[{{ segment.sourceId }}]</a>
          </template>
        </p>
        <p class="hint">
          Written automatically from the passages below; every sentence cites one. The venue's text is what counts — check it before you book.
        </p>
      </template>
      <p
        v-else
        class="notice"
        data-testid="policy-no-answer"
      >
        {{ noAnswerMessage(result.reason) }}
      </p>

      <ol
        v-if="result.sources.length > 0"
        class="policy-sources"
        aria-label="Policy passages, most relevant first"
      >
        <li
          v-for="source in result.sources"
          :id="sourceAnchor(source.sourceId)"
          :key="source.sourceId"
          class="policy-source"
          :class="{ cited: source.cited }"
        >
          <p class="policy-source-title">
            <strong>[{{ source.sourceId }}] {{ policyKindLabel(source.kind) }}</strong>
            <span class="hint"> · {{ source.policyTitle }}, version {{ source.version }}<template v-if="source.heading"> · {{ source.heading }}</template></span>
          </p>
          <blockquote>{{ source.excerpt }}</blockquote>
          <p class="hint">
            {{ sourceReason(source) }}<template v-if="source.cited">
              Cited in the answer.
            </template>
          </p>
        </li>
      </ol>
    </div>
  </section>
</template>
