import { beforeEach, describe, expect, it } from 'vitest'
import { forgetIntent, intentKey } from '@/booking/intentKeys'

class MemoryStorage implements Storage {
  private items = new Map<string, string>()
  get length() {
    return this.items.size
  }
  clear() {
    this.items.clear()
  }
  getItem(key: string) {
    return this.items.get(key) ?? null
  }
  key(index: number) {
    return [...this.items.keys()][index] ?? null
  }
  removeItem(key: string) {
    this.items.delete(key)
  }
  setItem(key: string, value: string) {
    this.items.set(key, value)
  }
}

describe('intentKeys', () => {
  let tab: MemoryStorage

  beforeEach(() => {
    tab = new MemoryStorage()
  })

  it('reuses one key for every retry of the same intent in a tab', () => {
    const first = intentKey('confirm', 'h1', tab)
    expect(first).toMatch(/^confirm-[0-9a-f-]{36}$/)
    expect(intentKey('confirm', 'h1', tab)).toBe(first)
  })

  it('gives different intents, targets and tabs different keys', () => {
    const confirm = intentKey('confirm', 'h1', tab)
    expect(intentKey('hold', 'h1', tab)).not.toBe(confirm)
    expect(intentKey('confirm', 'h2', tab)).not.toBe(confirm)
    expect(intentKey('confirm', 'h1', new MemoryStorage())).not.toBe(confirm)
  })

  it('makes a fresh key after the intent is forgotten', () => {
    const first = intentKey('hold', 'q1', tab)
    forgetIntent('hold', 'q1', tab)
    const second = intentKey('hold', 'q1', tab)
    expect(second).not.toBe(first)
    // Keys stay within the API's 8-128 character rule.
    expect(second.length).toBeGreaterThanOrEqual(8)
    expect(second.length).toBeLessThanOrEqual(128)
  })
})
