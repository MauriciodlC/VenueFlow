/**
 * Idempotency keys, one per user intent ("hold this quote", "confirm this
 * hold"). The key is created on the first attempt and reused on every retry,
 * including after a reload, so a timed-out request that did reach the server
 * is answered with its first result instead of running twice.
 *
 * Keys live in `sessionStorage`, which belongs to one tab. A second tab makes
 * its own key, so the API tells the two attempts apart: the first one wins
 * and the other gets a clear conflict (for example `hold_already_confirmed`).
 */

export type Intent = 'hold' | 'confirm' | 'waitlist-join' | 'waitlist-accept'

const PREFIX = 'venueflow:intent:'

function storageKey(intent: Intent, targetId: string): string {
  return `${PREFIX}${intent}:${targetId}`
}

function newKey(intent: Intent): string {
  const random =
    typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
      ? crypto.randomUUID()
      : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}`
  return `${intent}-${random}`
}

/** The key for this intent in this tab, created on first use. */
export function intentKey(intent: Intent, targetId: string, storage: Storage = sessionStorage): string {
  const name = storageKey(intent, targetId)
  const existing = storage.getItem(name)
  if (existing) return existing
  const key = newKey(intent)
  storage.setItem(name, key)
  return key
}

/** Forget a key once the intent has a final answer, so a fresh attempt gets a fresh key. */
export function forgetIntent(intent: Intent, targetId: string, storage: Storage = sessionStorage): void {
  storage.removeItem(storageKey(intent, targetId))
}
