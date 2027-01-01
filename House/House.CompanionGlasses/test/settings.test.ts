import assert from 'node:assert/strict'
import { test } from 'node:test'
import {
  ONE_THREAD_SESSION_ID,
  authHeaders,
  httpUrl,
  isConfigured,
  normalizeServerUrl,
  parseSettings,
  redactUrl,
  serializeSettings,
  wsUrl,
} from '../src/soulcore/settings.ts'

test('normalizeServerUrl assumes http for a bare host:port', () => {
  assert.equal(normalizeServerUrl('100.71.223.95:7710'), 'http://100.71.223.95:7710')
  assert.equal(normalizeServerUrl('  127.0.0.1:7710/  '), 'http://127.0.0.1:7710')
})

test('normalizeServerUrl keeps an explicit scheme and drops a trailing slash', () => {
  assert.equal(
    normalizeServerUrl('https://kaia.tailnet.ts.net:8443/'),
    'https://kaia.tailnet.ts.net:8443',
  )
})

test('normalizeServerUrl treats blank input as unset', () => {
  assert.equal(normalizeServerUrl(''), '')
  assert.equal(normalizeServerUrl('   '), '')
  assert.equal(isConfigured({ serverUrl: '  ', token: '', sessionId: '' }), false)
})

test('wsUrl maps http to ws and https to wss', () => {
  const base = { token: '', sessionId: ONE_THREAD_SESSION_ID }
  assert.equal(wsUrl({ ...base, serverUrl: 'http://127.0.0.1:7710' }), 'ws://127.0.0.1:7710/ws')
  assert.equal(wsUrl({ ...base, serverUrl: 'https://kaia.ts.net:8443' }), 'wss://kaia.ts.net:8443/ws')
})

test('wsUrl carries the token as a query parameter', () => {
  // The browser WebSocket API cannot set an Authorization header on the upgrade.
  assert.equal(
    wsUrl({ serverUrl: 'http://127.0.0.1:7710', token: 'a b+c', sessionId: '' }),
    'ws://127.0.0.1:7710/ws?token=a%20b%2Bc',
  )
})

test('redactUrl hides the token for logs and the status strip', () => {
  assert.equal(
    redactUrl('ws://127.0.0.1:7710/ws?token=super-secret'),
    'ws://127.0.0.1:7710/ws?token=[redacted]',
  )
})

test('httpUrl joins paths without doubling the slash', () => {
  const settings = { serverUrl: 'http://127.0.0.1:7710/', token: '', sessionId: '' }
  assert.equal(httpUrl(settings, '/api/stt'), 'http://127.0.0.1:7710/api/stt')
  assert.equal(httpUrl(settings, 'health'), 'http://127.0.0.1:7710/health')
})

test('httpUrl and wsUrl refuse to guess a server', () => {
  const blank = { serverUrl: '', token: '', sessionId: '' }
  assert.throws(() => httpUrl(blank, '/health'), /server URL is not set/)
  assert.throws(() => wsUrl(blank), /server URL is not set/)
})

test('authHeaders prefers Bearer and is empty without a token', () => {
  assert.deepEqual(authHeaders({ serverUrl: '', token: 'tok', sessionId: '' }), {
    Authorization: 'Bearer tok',
  })
  assert.deepEqual(authHeaders({ serverUrl: '', token: '  ', sessionId: '' }), {})
})

test('parseSettings falls back to One Thread and survives junk', () => {
  assert.equal(parseSettings('not json').sessionId, ONE_THREAD_SESSION_ID)
  assert.equal(parseSettings(null).serverUrl, '')
  assert.equal(parseSettings('{"sessionId":"  "}').sessionId, ONE_THREAD_SESSION_ID)
})

test('settings round-trip through storage', () => {
  const settings = {
    serverUrl: 'kaia.ts.net:8443',
    token: ' tok ',
    sessionId: 'presence-local',
  }
  const restored = parseSettings(serializeSettings(settings))
  assert.deepEqual(restored, {
    serverUrl: 'http://kaia.ts.net:8443',
    token: 'tok',
    sessionId: 'presence-local',
  })
})
