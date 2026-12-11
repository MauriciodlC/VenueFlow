import { apiRequest } from './client'

/**
 * `POST /api/venues/{id}/policy-questions`: an answer written only from the
 * venue's published policies, shown when every sentence cites a passage
 * below; otherwise `no_answer` with the passages so the guest can read them.
 * Answers never change a booking or promise availability.
 */

export interface PolicySource {
  sourceId: number
  /** house_rules, cancellation, accessibility, arrival_and_parking, food_and_drink or safety. */
  kind: string
  policyTitle: string
  version: number
  heading: string | null
  excerpt: string
  /** UTF-16 offset of the excerpt in the policy text (same unit as JS strings). */
  start: number
  length: number
  matchedTerms: string[]
  keywordScore: number
  similarity: number | null
  cited: boolean
}

export interface PolicyAnswer {
  schema: string
  status: 'answered' | 'no_answer'
  reason: string | null
  answer: string | null
  citations: number[]
  sources: PolicySource[]
  retrieval: { method: string; embeddingModel: string; usedVectors: boolean; candidates: number }
  model: { provider: string; model: string; promptVersion: string; promptHash: string } | null
}

export const MAX_QUESTION_LENGTH = 300

export async function askPolicyQuestion(venueId: string, question: string): Promise<PolicyAnswer> {
  const { data } = await apiRequest<PolicyAnswer>(`/api/venues/${encodeURIComponent(venueId)}/policy-questions`, {
    method: 'POST',
    body: { question },
  })
  return data
}
