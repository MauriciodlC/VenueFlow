import { describe, expect, it } from 'vitest'
import { answerSegments, noAnswerMessage, policyErrorMessage, policyKindLabel, sourceReason } from '@/policies/answer'
import type { PolicySource } from '@/api/policies'

const source = (overrides: Partial<PolicySource> = {}): PolicySource => ({
  sourceId: 1,
  kind: 'cancellation',
  policyTitle: 'Cancellation and refunds',
  version: 1,
  heading: 'Refunds',
  excerpt: 'Cancel 7 days or more before the start for a full refund.',
  start: 11,
  length: 58,
  matchedTerms: ['refund'],
  keywordScore: 1.2,
  similarity: 0.2,
  cited: true,
  ...overrides,
})

describe('answerSegments', () => {
  it('splits text and citation markers in order', () => {
    expect(answerSegments('Full refund 7 days ahead [1]. Half from 48 hours [1][2].')).toEqual([
      { kind: 'text', text: 'Full refund 7 days ahead ' },
      { kind: 'citation', sourceId: 1 },
      { kind: 'text', text: '. Half from 48 hours ' },
      { kind: 'citation', sourceId: 1 },
      { kind: 'citation', sourceId: 2 },
      { kind: 'text', text: '.' },
    ])
  })

  it('leaves text without markers alone', () => {
    expect(answerSegments('No markers here.')).toEqual([{ kind: 'text', text: 'No markers here.' }])
  })
})

describe('labels and messages', () => {
  it('names known kinds and falls back for new ones', () => {
    expect(policyKindLabel('arrival_and_parking')).toBe('Arrival and parking')
    expect(policyKindLabel('noise_limits')).toBe('noise limits')
  })

  it('explains every no-answer reason', () => {
    expect(noAnswerMessage('no_relevant_policy')).toContain('Ask the host')
    expect(noAnswerMessage('unsupported_answer')).toContain('passages below')
    expect(noAnswerMessage('assistant_off')).toBe(noAnswerMessage('assistant_unavailable'))
    expect(noAnswerMessage('something_new')).toContain('passages below')
  })

  it('maps request problems', () => {
    expect(policyErrorMessage(422, 'question_required')).toBe('Type a question first.')
    expect(policyErrorMessage(422, 'question_too_long')).toContain('300')
    expect(policyErrorMessage(429, 'policy_question_quota_exceeded')).toContain('Too many')
    expect(policyErrorMessage(null, null)).toContain('unavailable')
  })

  it('says why a passage was picked', () => {
    expect(sourceReason(source())).toBe('Picked because it mentions “refund”.')
    expect(sourceReason(source({ matchedTerms: ['refund', 'cancel'], similarity: 0.5 }))).toBe(
      'Picked because it mentions “refund”, “cancel” and has similar wording.',
    )
    expect(sourceReason(source({ matchedTerms: [], similarity: null }))).toBe('Picked as the closest passage.')
  })
})
