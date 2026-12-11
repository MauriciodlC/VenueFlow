import { MAX_QUESTION_LENGTH, type PolicySource } from '@/api/policies'

/** A piece of an answer: plain text, or a citation of source `sourceId`. */
export type AnswerSegment = { kind: 'text'; text: string } | { kind: 'citation'; sourceId: number }

/** Splits "Refunds need 7 days [1][2]." into text and citation pieces. */
export function answerSegments(answer: string): AnswerSegment[] {
  const segments: AnswerSegment[] = []
  const marker = /\[(\d{1,2})\]/g
  let last = 0
  for (const match of answer.matchAll(marker)) {
    const index = match.index ?? 0
    if (index > last) segments.push({ kind: 'text', text: answer.slice(last, index) })
    segments.push({ kind: 'citation', sourceId: Number(match[1]) })
    last = index + match[0].length
  }

  if (last < answer.length) segments.push({ kind: 'text', text: answer.slice(last) })
  return segments
}

const KIND_LABELS: Record<string, string> = {
  house_rules: 'House rules',
  cancellation: 'Cancellation',
  accessibility: 'Accessibility',
  arrival_and_parking: 'Arrival and parking',
  food_and_drink: 'Food and drink',
  safety: 'Safety',
}

export function policyKindLabel(kind: string): string {
  return KIND_LABELS[kind] ?? kind.replace(/_/g, ' ')
}

/** Why there is no answer, in words the guest can act on. */
export function noAnswerMessage(reason: string | null): string {
  switch (reason) {
    case 'no_relevant_policy':
      return "The venue's policies don't mention this. Ask the host before you book."
    case 'model_no_answer':
      return "The passages below don't answer this directly. Read them, or ask the host."
    case 'unsupported_answer':
      return "We couldn't write an answer that sticks to the venue's own words. Read the passages below."
    case 'assistant_off':
    case 'assistant_unavailable':
      return 'Written answers are unavailable right now. The most relevant passages are below.'
    default:
      return 'No answer this time. Read the passages below, or ask the host.'
  }
}

export function policyErrorMessage(status: number | null, code: string | null): string {
  if (code === 'question_required') return 'Type a question first.'
  if (code === 'question_too_long') return `Keep the question to ${MAX_QUESTION_LENGTH} characters.`
  if (status === 404) return 'This venue is not available.'
  if (status === 429) return 'Too many questions in a minute. Try again shortly.'
  return 'Policy answers are unavailable right now. Try again later.'
}

/** Why a passage was picked, from what the API reports. */
export function sourceReason(source: PolicySource): string {
  const parts: string[] = []
  if (source.matchedTerms.length > 0) parts.push(`mentions ${source.matchedTerms.map((term) => `“${term}”`).join(', ')}`)
  if (source.similarity !== null && source.similarity >= 0.35) parts.push('similar wording')
  return parts.length > 0 ? `Picked because it ${parts.join(' and has ')}.` : 'Picked as the closest passage.'
}
