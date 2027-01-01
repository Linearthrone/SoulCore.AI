import assert from 'node:assert/strict'
import { test } from 'node:test'
import { SETTINGS_STORAGE_KEY, parseSettings } from '../src/soulcore/settings.ts'
import { saveSettingsLocal } from '../src/soulcore/storage.ts'

test('saveSettingsLocal persists without an Even App bridge', () => {
  const memory = new Map<string, string>()
  const original = globalThis.window
  ;(globalThis as any).window = {
    localStorage: {
      setItem(key: string, value: string) {
        memory.set(key, value)
      },
      getItem(key: string) {
        return memory.get(key) ?? null
      },
    },
  }

  try {
    saveSettingsLocal({
      serverUrl: 'https://kaia.ts.net:8443',
      token: 'tok',
      sessionId: 'presence-local',
    })
    const stored = memory.get(SETTINGS_STORAGE_KEY)
    assert.ok(stored)
    assert.deepEqual(parseSettings(stored), {
      serverUrl: 'https://kaia.ts.net:8443',
      token: 'tok',
      sessionId: 'presence-local',
    })
  } finally {
    ;(globalThis as any).window = original
  }
})
