// The G2 mic delivers PCM s16le, 16 kHz, mono as `audioEvent.audioPcm`.
// SoulCore's `POST /api/stt` hands the upload straight to Soniox async file
// transcription, which wants a container, so the raw frames are wrapped in a
// RIFF/WAVE header here rather than on the Host.

export const GLASSES_SAMPLE_RATE = 16000
const BITS_PER_SAMPLE = 16
const CHANNELS = 1
const WAV_HEADER_BYTES = 44

export function concatPcm(chunks: readonly Uint8Array[]): Uint8Array {
  let total = 0
  for (const chunk of chunks) total += chunk.byteLength
  const out = new Uint8Array(total)
  let offset = 0
  for (const chunk of chunks) {
    out.set(chunk, offset)
    offset += chunk.byteLength
  }
  return out
}

export function pcmDurationSeconds(
  byteLength: number,
  sampleRate: number = GLASSES_SAMPLE_RATE,
): number {
  const bytesPerSecond = sampleRate * CHANNELS * (BITS_PER_SAMPLE / 8)
  return bytesPerSecond === 0 ? 0 : byteLength / bytesPerSecond
}

/** Wraps 16-bit little-endian mono PCM in a 44-byte canonical WAV header. */
export function encodeWav(
  pcm: Uint8Array,
  sampleRate: number = GLASSES_SAMPLE_RATE,
): Uint8Array {
  const byteRate = (sampleRate * CHANNELS * BITS_PER_SAMPLE) / 8
  const blockAlign = (CHANNELS * BITS_PER_SAMPLE) / 8
  const out = new Uint8Array(WAV_HEADER_BYTES + pcm.byteLength)
  const view = new DataView(out.buffer)

  writeAscii(out, 0, 'RIFF')
  view.setUint32(4, 36 + pcm.byteLength, true)
  writeAscii(out, 8, 'WAVE')

  writeAscii(out, 12, 'fmt ')
  view.setUint32(16, 16, true) // PCM fmt chunk size
  view.setUint16(20, 1, true) // audio format: PCM
  view.setUint16(22, CHANNELS, true)
  view.setUint32(24, sampleRate, true)
  view.setUint32(28, byteRate, true)
  view.setUint16(32, blockAlign, true)
  view.setUint16(34, BITS_PER_SAMPLE, true)

  writeAscii(out, 36, 'data')
  view.setUint32(40, pcm.byteLength, true)
  out.set(pcm, WAV_HEADER_BYTES)
  return out
}

function writeAscii(target: Uint8Array, offset: number, text: string): void {
  for (let i = 0; i < text.length; i += 1) target[offset + i] = text.charCodeAt(i)
}

/** Collects mic frames for one push-to-talk turn. */
export class PttRecorder {
  private chunks: Uint8Array[] = []
  private byteLength = 0

  push(chunk: Uint8Array): void {
    if (chunk.byteLength === 0) return
    // The host may hand back a view onto a buffer it reuses for the next frame.
    this.chunks.push(new Uint8Array(chunk))
    this.byteLength += chunk.byteLength
  }

  reset(): void {
    this.chunks = []
    this.byteLength = 0
  }

  get bytes(): number {
    return this.byteLength
  }

  get seconds(): number {
    return pcmDurationSeconds(this.byteLength)
  }

  takeWav(): Uint8Array {
    const wav = encodeWav(concatPcm(this.chunks))
    this.reset()
    return wav
  }
}
