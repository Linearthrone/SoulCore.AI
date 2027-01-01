import assert from 'node:assert/strict'
import { test } from 'node:test'
import { GlassesDisplay } from '../src/glasses/display.ts'

test('failed body upgrade is retried on the next flush', async () => {
  const contents: string[] = []
  let shouldFail = true
  const bridge = {
    createStartUpPageContainer: async () => 0,
    textContainerUpgrade: async (upgrade: { content?: string; containerName?: string }) => {
      if (upgrade.containerName === 'body') {
        if (shouldFail) {
          shouldFail = false
          throw new Error('BLE busy')
        }
        contents.push(String(upgrade.content ?? ''))
      }
    },
  }

  const display = new GlassesDisplay(bridge as any)
  // Avoid the debounce timer racing this test.
  const hold = setTimeout(() => undefined, 60_000)
  ;(display as any).renderTimer = hold
  try {
    display.setBody('hello victoria')

    await (display as any).flush()
    assert.equal((display as any).lastBodyWritten, null)
    assert.deepEqual(contents, [])

    await (display as any).flush()
    assert.equal((display as any).lastBodyWritten, display.currentPage)
    assert.deepEqual(contents, [display.currentPage])
  } finally {
    clearTimeout(hold)
    ;(display as any).renderTimer = null
  }
})
