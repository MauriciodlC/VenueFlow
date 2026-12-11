import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import PolicyQuestionPanel from '@/components/policies/PolicyQuestionPanel.vue'

const sources = [
  {
    sourceId: 1,
    kind: 'cancellation',
    policyTitle: 'Cancellation and refunds',
    version: 2,
    heading: 'Refunds',
    excerpt: 'Cancel at least 48 hours before the start and half of the total is refunded.',
    start: 80,
    length: 77,
    matchedTerms: ['48', 'refund'],
    keywordScore: 2.1,
    similarity: 0.41,
    cited: true,
  },
  {
    sourceId: 2,
    kind: 'house_rules',
    policyTitle: 'House rules',
    version: 1,
    heading: null,
    excerpt: 'Bookings end on time.',
    start: 0,
    length: 21,
    matchedTerms: ['booking'],
    keywordScore: 0.4,
    similarity: null,
    cited: false,
  },
]

function respond(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

describe('PolicyQuestionPanel', () => {
  const fetchMock = vi.fn<typeof fetch>()

  beforeEach(() => {
    fetchMock.mockReset()
    vi.stubGlobal('fetch', fetchMock)
  })

  afterEach(() => vi.unstubAllGlobals())

  it('asks the venue route and shows a cited answer with ranked passages', async () => {
    fetchMock.mockResolvedValue(respond({
      schema: 'policy-answer-v1',
      status: 'answered',
      reason: null,
      answer: 'Half of the total is refunded from 48 hours before [1].',
      citations: [1],
      sources,
      retrieval: { method: 'hybrid', embeddingModel: 'mock-hash-v1@256', usedVectors: true, candidates: 10 },
      model: { provider: 'mock', model: 'mock-policy-extractive-v1', promptVersion: 'policy-answer-prompt.v1', promptHash: 'x' },
    }))
    const wrapper = mount(PolicyQuestionPanel, { props: { venueId: 'v 1' } })

    await wrapper.get('textarea').setValue('  Refund 48 hours before?  ')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const [url, init] = fetchMock.mock.calls[0]!
    expect(String(url)).toBe('/api/venues/v%201/policy-questions')
    expect(JSON.parse(String(init?.body))).toEqual({ question: 'Refund 48 hours before?' })
    const answer = wrapper.get('[data-testid="policy-answer"]')
    expect(answer.text()).toBe('Half of the total is refunded from 48 hours before [1].')
    expect(answer.get('a.citation').attributes('href')).toBe('#policy-source-1')
    const items = wrapper.findAll('li.policy-source')
    expect(items.map((item) => item.attributes('id'))).toEqual(['policy-source-1', 'policy-source-2'])
    expect(items[0]!.classes()).toContain('cited')
    expect(items[0]!.text()).toContain('Cancellation · Cancellation and refunds, version 2 · Refunds')
    expect(items[0]!.text()).toContain('Cited in the answer.')
    expect(items[1]!.text()).not.toContain('Cited in the answer.')
  })

  it('explains a no-answer result and still lists passages', async () => {
    fetchMock.mockResolvedValue(respond({
      schema: 'policy-answer-v1',
      status: 'no_answer',
      reason: 'unsupported_answer',
      answer: null,
      citations: [],
      sources: [{ ...sources[0], cited: false }],
      retrieval: { method: 'hybrid', embeddingModel: 'mock-hash-v1@256', usedVectors: true, candidates: 10 },
      model: null,
    }))
    const wrapper = mount(PolicyQuestionPanel, { props: { venueId: 'v1' } })

    await wrapper.get('textarea').setValue('Refunds?')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-testid="policy-answer"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="policy-no-answer"]').text()).toContain("venue's own words")
    expect(wrapper.findAll('li.policy-source')).toHaveLength(1)
  })

  it('refuses an empty question without calling the API and reports API problems', async () => {
    const wrapper = mount(PolicyQuestionPanel, { props: { venueId: 'v1' } })
    await wrapper.get('form').trigger('submit')
    expect(fetchMock).not.toHaveBeenCalled()
    expect(wrapper.get('[role="alert"]').text()).toBe('Type a question first.')

    fetchMock.mockResolvedValue(respond({ code: 'policy_question_quota_exceeded', detail: 'Too many' }, 429))
    await wrapper.get('textarea').setValue('Pets?')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toContain('Too many questions')
  })
})
