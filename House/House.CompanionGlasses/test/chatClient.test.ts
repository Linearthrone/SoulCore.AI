import assert from 'node:assert/strict'
import { test } from 'node:test'
import { VictoriaChatClient } from '../src/soulcore/chatClient.ts'

type Listener = ((event?: any) => void) | null

class FakeWebSocket {
  static OPEN = 1
  static CONNECTING = 0
  static CLOSING = 2
  static CLOSED = 3
  static instances: FakeWebSocket[] = []

  readyState = FakeWebSocket.CONNECTING
  onopen: Listener = null
  onmessage: Listener = null
  onerror: Listener = null
  onclose: Listener = null
  readonly url: string
  closeCalls = 0

  constructor(url: string) {
    this.url = url
    FakeWebSocket.instances.push(this)
  }

  send(_data: string): void {}

  close(): void {
    this.closeCalls += 1
    this.readyState = FakeWebSocket.CLOSED
    this.onclose?.({ code: 1000 })
  }

  open(): void {
    this.readyState = FakeWebSocket.OPEN
    this.onopen?.({})
  }

  drop(code = 1006): void {
    this.readyState = FakeWebSocket.CLOSED
    this.onclose?.({ code })
  }
}

test('updateSettings disposes the old socket and ignores its late close', async () => {
  const OriginalWebSocket = globalThis.WebSocket
  FakeWebSocket.instances = []
  ;(globalThis as any).WebSocket = FakeWebSocket

  try {
    const states: string[] = []
    const client = new VictoriaChatClient(
      { serverUrl: 'http://127.0.0.1:7710', token: '', sessionId: 'presence-local' },
      {
        onConnectionState: state => {
          states.push(state)
        },
      },
    )

    client.connect()
    assert.equal(FakeWebSocket.instances.length, 1)
    const first = FakeWebSocket.instances[0]!
    first.open()
    assert.equal(client.state, 'connected')

    client.updateSettings({
      serverUrl: 'http://127.0.0.1:7710',
      token: 'new-token',
      sessionId: 'presence-local',
    })
    assert.equal(FakeWebSocket.instances.length, 2)
    const second = FakeWebSocket.instances[1]!
    second.open()
    assert.equal(client.state, 'connected')
    assert.equal(client.connected, true)

    // Late close from the replaced socket must not schedule another connection.
    const before = FakeWebSocket.instances.length
    first.drop(1006)
    assert.equal(FakeWebSocket.instances.length, before)
    assert.equal(client.state, 'connected')
    assert.ok(first.closeCalls >= 1)
  } finally {
    ;(globalThis as any).WebSocket = OriginalWebSocket
  }
})

test('unexpected close reports disconnected and schedules a single reconnect', async () => {
  const OriginalWebSocket = globalThis.WebSocket
  const OriginalSetTimeout = globalThis.setTimeout
  const OriginalClearTimeout = globalThis.clearTimeout
  FakeWebSocket.instances = []
  ;(globalThis as any).WebSocket = FakeWebSocket

  const pending: Array<() => void> = []
  ;(globalThis as any).setTimeout = (fn: () => void) => {
    pending.push(fn)
    return pending.length as unknown as ReturnType<typeof setTimeout>
  }
  ;(globalThis as any).clearTimeout = () => undefined

  try {
    const client = new VictoriaChatClient({
      serverUrl: 'http://127.0.0.1:7710',
      token: '',
      sessionId: 'presence-local',
    })
    client.connect()
    FakeWebSocket.instances[0]!.open()
    FakeWebSocket.instances[0]!.drop(1006)
    assert.equal(client.state, 'disconnected')
    assert.equal(pending.length, 1)

    pending.shift()!()
    assert.equal(FakeWebSocket.instances.length, 2)
  } finally {
    ;(globalThis as any).WebSocket = OriginalWebSocket
    ;(globalThis as any).setTimeout = OriginalSetTimeout
    ;(globalThis as any).clearTimeout = OriginalClearTimeout
  }
})
