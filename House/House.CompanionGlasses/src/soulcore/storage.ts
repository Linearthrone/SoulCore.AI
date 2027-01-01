import type { EvenAppBridge } from '@evenrealities/even_hub_sdk'
import {
  DEFAULT_SETTINGS,
  SETTINGS_STORAGE_KEY,
  parseSettings,
  serializeSettings,
  type SoulCoreSettings,
} from './settings.ts'

// Settings live on the device, never in the bundle: the Even App's own key-value
// store is the primary home, and WebView localStorage is a fallback for hosts
// that do not implement it (the desktop simulator among them).

export async function loadSettings(bridge: EvenAppBridge): Promise<SoulCoreSettings> {
  try {
    const stored = await bridge.getLocalStorage(SETTINGS_STORAGE_KEY)
    if (stored) return parseSettings(stored)
  } catch (err) {
    console.warn('Even App storage read failed; falling back to localStorage.', err)
  }

  try {
    return parseSettings(window.localStorage.getItem(SETTINGS_STORAGE_KEY))
  } catch {
    return { ...DEFAULT_SETTINGS }
  }
}

/** Phone-side-only / simulator fallback when the Even App bridge is absent. */
export function saveSettingsLocal(settings: SoulCoreSettings): void {
  const payload = serializeSettings(settings)
  try {
    window.localStorage.setItem(SETTINGS_STORAGE_KEY, payload)
  } catch {
    // Private-mode browsers can refuse localStorage.
  }
}

export async function saveSettings(
  bridge: EvenAppBridge,
  settings: SoulCoreSettings,
): Promise<void> {
  saveSettingsLocal(settings)
  try {
    await bridge.setLocalStorage(SETTINGS_STORAGE_KEY, serializeSettings(settings))
  } catch (err) {
    console.warn('Even App storage write failed; settings kept in localStorage only.', err)
  }
}
