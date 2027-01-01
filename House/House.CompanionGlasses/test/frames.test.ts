import assert from 'node:assert/strict'
import { test } from 'node:test'
import {
  FrameType,
  PROTOCOL_VERSION,
  chatSendFrame,
  deltaText,
  errorMessage,
  parseFrame,
} from '../src/soulcore/frames.ts'

test('chatSendFrame matches the envelope SoulCore.Host expects', () => {
  const frame = chatSendFrame('hello Victoria', 'presence-local')
  assert.equal(frame.v, PROTOCOL_VERSION)
  assert.equal(frame.type, 'chat.send')
  assert.equal(frame.payload?.text, 'hello Victoria')
  assert.equal(frame.payload?.sessionId, 'presence-local')
  assert.match(frame.id, /^[0-9a-f]{32}$/)
  assert.ok(!Number.isNaN(Date.parse(frame.ts)))
})

test('chatSendFrame omits a blank sessionId so the Host picks its own', () => {
  assert.equal(chatSendFrame('hi', '   ').payload?.sessionId, undefined)
})

test('parseFrame reads a chat.done from the Host', () => {
  const frame = parseFrame(
    JSON.stringify({
      v: 1,
      type: 'chat.done',
      id: 'abc',
      ts: '2026-01-01T00:00:00Z',
      payload: { text: 'Hello, love.', provider: 'ollama', stub: false },
    }),
  )
  assert.equal(frame?.type, FrameType.ChatDone)
  assert.equal(frame?.payload?.text, 'Hello, love.')
})

test('parseFrame rejects junk and typeless frames', () => {
  assert.equal(parseFrame('}{'), null)
  assert.equal(parseFrame('{"payload":{}}'), null)
  assert.equal(parseFrame('{"type":"   "}'), null)
})

test('parseFrame tolerates a non-object payload', () => {
  const frame = parseFrame('{"type":"presence.status","payload":"nope"}')
  assert.equal(frame?.payload, undefined)
})

test('deltaText reads the cumulative reply, not a fragment', () => {
  // SoulCore sends growing prefixes, so the newest delta replaces the last one.
  const first = parseFrame('{"type":"chat.delta","payload":{"text":"Hel"}}')!
  const second = parseFrame('{"type":"chat.delta","payload":{"text":"Hello the"}}')!
  assert.equal(deltaText(first), 'Hel')
  assert.equal(deltaText(second), 'Hello the')
})

test('errorMessage joins code and message', () => {
  const frame = parseFrame(
    '{"type":"error","payload":{"code":"chat.model_down","message":"LLM unreachable"}}',
  )!
  assert.equal(errorMessage(frame), 'chat.model_down: LLM unreachable')
  assert.equal(errorMessage(parseFrame('{"type":"error","payload":{}}')!), 'unknown error')
})
