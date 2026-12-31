import assert from 'node:assert/strict'
import { test } from 'node:test'
import {
  GLASSES_SAMPLE_RATE,
  PttRecorder,
  concatPcm,
  encodeWav,
  pcmDurationSeconds,
} from '../src/audio/wav.ts'

function ascii(bytes: Uint8Array, offset: number, length: number): string {
  return String.fromCharCode(...bytes.slice(offset, offset + length))
}

test('encodeWav writes a canonical 16 kHz mono s16le header', () => {
  const pcm = new Uint8Array(3200) // one 100 ms glasses frame
  const wav = encodeWav(pcm)
  const view = new DataView(wav.buffer)

  assert.equal(wav.byteLength, 44 + pcm.byteLength)
  assert.equal(ascii(wav, 0, 4), 'RIFF')
  assert.equal(view.getUint32(4, true), 36 + pcm.byteLength)
  assert.equal(ascii(wav, 8, 4), 'WAVE')
  assert.equal(ascii(wav, 12, 4), 'fmt ')
  assert.equal(view.getUint32(16, true), 16)
  assert.equal(view.getUint16(20, true), 1) // PCM
  assert.equal(view.getUint16(22, true), 1) // mono
  assert.equal(view.getUint32(24, true), GLASSES_SAMPLE_RATE)
  assert.equal(view.getUint32(28, true), GLASSES_SAMPLE_RATE * 2) // byte rate
  assert.equal(view.getUint16(32, true), 2) // block align
  assert.equal(view.getUint16(34, true), 16) // bits per sample
  assert.equal(ascii(wav, 36, 4), 'data')
  assert.equal(view.getUint32(40, true), pcm.byteLength)
})

test('encodeWav copies the samples after the header', () => {
  const pcm = Uint8Array.from([1, 2, 3, 4])
  const wav = encodeWav(pcm)
  assert.deepEqual(Array.from(wav.slice(44)), [1, 2, 3, 4])
})

test('pcmDurationSeconds matches the 16 kHz 16-bit mono rate', () => {
  assert.equal(pcmDurationSeconds(32000), 1)
  assert.equal(pcmDurationSeconds(3200), 0.1)
  assert.equal(pcmDurationSeconds(0), 0)
})

test('concatPcm joins frames in arrival order', () => {
  const joined = concatPcm([Uint8Array.from([1, 2]), new Uint8Array(0), Uint8Array.from([3])])
  assert.deepEqual(Array.from(joined), [1, 2, 3])
})

test('PttRecorder copies frames so a reused host buffer cannot corrupt them', () => {
  const recorder = new PttRecorder()
  const hostBuffer = Uint8Array.from([7, 7])
  recorder.push(hostBuffer)
  hostBuffer[0] = 0 // the host reuses its buffer for the next frame

  const wav = recorder.takeWav()
  assert.deepEqual(Array.from(wav.slice(44)), [7, 7])
})

test('PttRecorder tracks length and clears after a turn', () => {
  const recorder = new PttRecorder()
  recorder.push(new Uint8Array(3200))
  recorder.push(new Uint8Array(3200))
  assert.equal(recorder.bytes, 6400)
  assert.equal(recorder.seconds.toFixed(1), '0.2')

  recorder.takeWav()
  assert.equal(recorder.bytes, 0)
  assert.equal(encodeWav(new Uint8Array(0)).byteLength, 44)
})

test('PttRecorder ignores empty frames', () => {
  const recorder = new PttRecorder()
  recorder.push(new Uint8Array(0))
  assert.equal(recorder.bytes, 0)
})
